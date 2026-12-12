package cli

import (
	"bufio"
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"slices"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

const (
	blockRows  = 4096
	indexBytes = 32
)

// row 只索引某一条结果的已编码字节。警告紧跟结果，归并期间不加载或复制正文。
type row struct{ size, start, end, next int64 }

func (r row) write(w io.Writer, b *[indexBytes]byte) error {
	binary.LittleEndian.PutUint64(b[:8], uint64(r.size))
	binary.LittleEndian.PutUint64(b[8:16], uint64(r.start))
	binary.LittleEndian.PutUint64(b[16:24], uint64(r.end))
	binary.LittleEndian.PutUint64(b[24:], uint64(r.next))
	_, err := w.Write(b[:])
	return err
}

func readRow(reader io.Reader, b *[indexBytes]byte) (row, error) {
	if _, err := io.ReadFull(reader, b[:]); err != nil {
		return row{}, err
	}
	return row{
		int64(binary.LittleEndian.Uint64(b[:8])),
		int64(binary.LittleEndian.Uint64(b[8:16])),
		int64(binary.LittleEndian.Uint64(b[16:24])),
		int64(binary.LittleEndian.Uint64(b[24:])),
	}, nil
}

// 只比较逻辑体积，左右段相等时先取左段，保持输入序。
func mergePair(ctx context.Context, dst, src *spool, start, mid, end int64) error {
	left := src.reader(start, mid-start)
	right := src.reader(mid, end-mid)
	i, j := start, mid
	var a, b row
	var haveA, haveB bool
	var record [indexBytes]byte
	for i < mid || j < end {
		if err := ctx.Err(); err != nil {
			return err
		}
		var err error
		if !haveA && i < mid {
			a, err = readRow(left, &record)
			if err != nil {
				return err
			}
			haveA = true
		}
		if !haveB && j < end {
			b, err = readRow(right, &record)
			if err != nil {
				return err
			}
			haveB = true
		}
		if !haveB || (haveA && a.size >= b.size) {
			if err = a.write(dst, &record); err != nil {
				return err
			}
			i += indexBytes
			haveA = false
		} else {
			if err = b.write(dst, &record); err != nil {
				return err
			}
			j += indexBytes
			haveB = false
		}
	}
	return nil
}

type batch struct {
	body, index         spool
	block               []row
	sort, json, partial bool
	human               output.HumanOptions
	encoded             bytes.Buffer
}

func newBatch(s *scratch, opts Options, human output.HumanOptions) *batch {
	return &batch{body: spool{owner: s, budget: resultBudget}, index: spool{owner: s, budget: indexBytes * blockRows},
		sort: opts.Sort, json: opts.JSON, human: human}
}

func (b *batch) add(rep *core.SizeReport) error {
	r := row{size: rep.Bytes, start: b.body.size}
	if b.json {
		b.encoded.Reset()
		if err := output.EncodePath(&b.encoded, rep); err != nil {
			return err
		}
		if _, err := b.body.Write(b.encoded.Bytes()); err != nil {
			return err
		}
	} else if err := output.WriteHuman(&b.body, []*core.SizeReport{rep}, b.human); err != nil {
		return err
	}
	r.end = b.body.size
	for _, we := range rep.Errors {
		b.partial = true
		if _, err := fmt.Fprintf(&b.body, "sizex: 警告：跳过 %s（%s）\n", we.Path, we.Message); err != nil {
			return err
		}
	}
	r.next = b.body.size
	b.block = append(b.block, r)
	if len(b.block) == blockRows {
		return b.flush()
	}
	return nil
}

func (b *batch) flush() error {
	if b.sort {
		slices.SortStableFunc(b.block, func(a, c row) int {
			if a.size > c.size {
				return -1
			}
			if a.size < c.size {
				return 1
			}
			return 0
		})
	}
	var record [indexBytes]byte
	for _, r := range b.block {
		if err := r.write(&b.index, &record); err != nil {
			return err
		}
	}
	b.block = b.block[:0]
	return nil
}

func (b *batch) prepare(ctx context.Context) error {
	if err := b.body.seal(); err != nil {
		return err
	}
	if err := b.flush(); err != nil {
		return err
	}
	if err := b.index.seal(); err != nil {
		return err
	}
	if b.sort {
		next := spool{owner: b.index.owner}
		for width := int64(blockRows * indexBytes); width < b.index.size; width *= 2 {
			if err := next.reset(); err != nil {
				return err
			}
			for start := int64(0); start < b.index.size; start += 2 * width {
				if err := mergePair(ctx, &next, &b.index, start, min(start+width, b.index.size), min(start+2*width, b.index.size)); err != nil {
					return err
				}
			}
			if err := next.seal(); err != nil {
				return err
			}
			b.index, next = next, b.index
		}
	}
	return ctx.Err()
}

// 顺序时复用缓冲并连续读取。排序需要跳转时定位对应范围，不按报告大小分配内存。
func (b *batch) replay(ctx context.Context, w io.Writer, warnings bool) error {
	index := b.index.reader(0, b.index.size)
	var source io.ReaderAt = b.body.file
	if b.body.file == nil {
		source = bytes.NewReader(b.body.mem.Bytes())
	}
	section := io.NewSectionReader(source, 0, b.body.size)
	reader := bufio.NewReaderSize(section, bufferSize)
	position := int64(0)
	lastEnd := int64(-1)
	var record [indexBytes]byte
	buffer := make([]byte, bufferSize)
	for i := int64(0); i < b.index.size; i += indexBytes {
		if err := ctx.Err(); err != nil {
			return err
		}
		r, err := readRow(index, &record)
		if err != nil {
			return err
		}
		if r.start < 0 || r.start > r.end || r.next < r.end || r.next > b.body.size {
			return fmt.Errorf("结果索引损坏")
		}
		start, end := r.start, r.end
		if warnings {
			start, end = r.end, r.next
		}
		if start == end {
			continue
		}
		if b.json && !warnings {
			if i > 0 {
				if _, err := io.WriteString(w, ","); err != nil {
					return err
				}
			}
			if _, err := io.WriteString(w, "\n      "); err != nil {
				return err
			}
		}
		// 排序后短报告常常分散，随机访问只取所需字节，避免每项都预读 64 KiB。
		// 未排序时可以直接跨过缓冲中的警告，避免中途切换成逐条随机读取。
		gap := start - position
		if !b.sort && gap > 0 && gap <= int64(reader.Buffered()) {
			if _, err := reader.Discard(int(gap)); err != nil {
				return err
			}
			position = start
		}
		// 单次跳转只读取需要的范围。再次遇到连续段才恢复预读。
		if start != position && start == lastEnd {
			if _, err := section.Seek(start, io.SeekStart); err != nil {
				return err
			}
			reader.Reset(section)
			position = start
		}
		lastEnd = end
		sequential := start == position
		for start < end {
			n := min(end-start, int64(len(buffer)))
			if sequential {
				_, err = io.ReadFull(reader, buffer[:n])
			} else {
				_, err = source.ReadAt(buffer[:n], start)
			}
			if err != nil {
				return err
			}
			if _, err := w.Write(buffer[:n]); err != nil {
				return err
			}
			start += n
		}
		if sequential {
			position = end
		}
	}
	return nil
}

func (b *batch) write(ctx context.Context, stdout io.Writer, errObj *output.ErrorObject) error {
	out := bufio.NewWriterSize(stdout, bufferSize)
	write := func() error { return b.replay(ctx, out, false) }
	if b.json {
		if err := output.WriteJSONBatch(out, b.index.size != 0, errObj, write); err != nil {
			return err
		}
	} else if err := write(); err != nil {
		return err
	}
	return out.Flush()
}
