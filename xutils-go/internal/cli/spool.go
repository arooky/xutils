package cli

import (
	"bufio"
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"unicode/utf8"

	"github.com/xutils/xutils-go/internal/core"
)

const (
	manifestBudget = 1 << 20
	resultBudget   = 4 << 20
	bufferSize     = 64 << 10
)

// 所有段共享本次新建的私有目录。只在溢出时分配磁盘，不改变小清单的环境要求。
type scratch struct {
	dir   string
	info  os.FileInfo
	files []*os.File
}

func (s *scratch) create() (*os.File, error) {
	if s.dir == "" {
		dir, err := os.MkdirTemp("", "sizex-")
		if err != nil {
			return nil, err
		}
		s.dir = dir
		s.info, err = os.Stat(dir)
		if err != nil {
			return nil, err
		}
	}
	f, err := os.CreateTemp(s.dir, "block-")
	if err == nil {
		s.files = append(s.files, f)
	}
	return f, err
}

func (s *scratch) private(info os.FileInfo) bool {
	return s.info != nil && info.Name() == filepath.Base(s.dir) && os.SameFile(s.info, info)
}

func (s *scratch) close() error {
	var first error
	for _, f := range s.files {
		if err := f.Close(); err != nil && first == nil {
			first = err
		}
		if err := os.Remove(f.Name()); err != nil && first == nil {
			first = err
		}
	}
	if s.dir != "" {
		if err := os.Remove(s.dir); err != nil && first == nil {
			first = err
		}
	}
	return first
}

// spool 先顺序写，再从固定句柄按范围回放。Seal 后才允许读取。
type spool struct {
	owner  *scratch
	budget int
	mem    bytes.Buffer
	file   *os.File
	writer *bufio.Writer
	size   int64
}

func (s *spool) Write(data []byte) (int, error) {
	if s.file == nil && len(data) > s.budget-s.mem.Len() {
		f, err := s.owner.create()
		if err != nil {
			return 0, err
		}
		s.file = f
		s.writer = bufio.NewWriterSize(f, bufferSize)
		if _, err = s.mem.WriteTo(s.writer); err != nil {
			return 0, err
		}
		s.mem = bytes.Buffer{}
	}
	var n int
	var err error
	if s.file != nil {
		n, err = s.writer.Write(data)
	} else {
		n, err = s.mem.Write(data)
	}
	s.size += int64(n)
	return n, err
}

func (s *spool) seal() error {
	if s.writer == nil {
		return nil
	}
	if err := s.writer.Flush(); err != nil {
		return err
	}
	info, err := s.file.Stat()
	if err != nil {
		return err
	}
	if info.Size() != s.size {
		return io.ErrShortWrite
	}
	return nil
}

func (s *spool) reader(offset, length int64) io.Reader {
	if s.file == nil {
		return bytes.NewReader(s.mem.Bytes()[offset : offset+length])
	}
	return bufio.NewReaderSize(io.NewSectionReader(s.file, offset, length), bufferSize)
}

func (s *spool) reset() error {
	s.size = 0
	s.mem.Reset()
	if s.file == nil {
		return nil
	}
	if err := s.file.Truncate(0); err != nil {
		return err
	}
	if _, err := s.file.Seek(0, io.SeekStart); err != nil {
		return err
	}
	s.writer.Reset(s.file)
	return nil
}

type manifest struct {
	data  spool
	count int
}

func readManifest(ctx context.Context, s *scratch, r io.Reader, read0 bool) (*manifest, *core.Error) {
	m := &manifest{data: spool{owner: s, budget: manifestBudget}}
	var invalid *core.Error
	var header [4]byte
	err := scanStdinPaths(r, read0, func(path string) error {
		if err := ctx.Err(); err != nil {
			return err
		}
		// 保留首个无效记录，继续扫描以维持读入错误的优先级。
		if invalid != nil {
			return nil
		}
		switch {
		case path == "":
			invalid = &core.Error{Code: core.CodeInvalidInput, Message: "路径参数为空字符串"}
			return nil
		case runtime.GOOS == "windows" && !utf8.ValidString(path):
			// 转为 Windows 宽字符路径后，坏字节可能指向真实的 U+FFFD 文件。
			invalid = &core.Error{Code: core.CodeInvalidInput, Message: fmt.Sprintf("Windows 路径清单第 %d 项不是有效的 UTF-8", m.count+1)}
			return nil
		}
		binary.LittleEndian.PutUint32(header[:], uint32(len(path)))
		if _, err := m.data.Write(header[:]); err != nil {
			return err
		}
		if _, err := m.data.Write([]byte(path)); err != nil {
			return err
		}
		m.count++
		return nil
	})
	if err == nil {
		err = ctx.Err()
	}
	if err == nil {
		err = m.data.seal()
	}
	if err != nil {
		return nil, &core.Error{Code: core.CodeIOError, Message: fmt.Sprintf("读取或暂存 stdin 失败：%v", err)}
	}
	if invalid != nil {
		return nil, invalid
	}
	return m, nil
}

func batchError(err error) *core.Error {
	return &core.Error{Code: core.CodeIOError, Message: fmt.Sprintf("路径清单或结果暂存失败：%v", err)}
}

func (m *manifest) each(ctx context.Context, visit func(string) *core.Error) *core.Error {
	r := m.data.reader(0, m.data.size)
	var header [4]byte
	var buf []byte
	for range m.count {
		if err := ctx.Err(); err != nil {
			return batchError(err)
		}
		if _, err := io.ReadFull(r, header[:]); err != nil {
			return batchError(err)
		}
		n := binary.LittleEndian.Uint32(header[:])
		if n == 0 || n > maxStdinRecord {
			return batchError(fmt.Errorf("路径清单损坏"))
		}
		if int(n) > cap(buf) {
			buf = make([]byte, n)
		}
		if _, err := io.ReadFull(r, buf[:n]); err != nil {
			return batchError(err)
		}
		if err := visit(string(buf[:n])); err != nil {
			return err
		}
	}
	return nil
}
