package core

import (
	"bufio"
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"hash/crc32"
	"io"
	"os"
	"path/filepath"
)

const storeMemoryBytes = 64 << 10

type storedRecord struct {
	data   []byte
	copies int
}

// recordStore是一条顺序记录流；计数段可压缩超时后的空attempt，不累计段索引。
// 小块预算不包含调用方首次/当前查询记录及单条编解码工作区。
type recordStore struct {
	ctx                                     context.Context
	limit, used, count, physical, maxRecord int
	memory                                  []storedRecord
	root, dir                               string
	file                                    *os.File
	buffer                                  *bufio.Writer
	writer                                  io.Writer
	closed                                  bool
}

func newRecordStore(ctx context.Context, limit int, root string) *recordStore {
	if ctx == nil {
		ctx = context.Background()
	}
	if limit <= 0 || limit > storeMemoryBytes {
		limit = storeMemoryBytes
	}
	return &recordStore{ctx: ctx, limit: limit, root: root, memory: make([]storedRecord, 0, 16)}
}
func (s *recordStore) check() error {
	if s.closed {
		return os.ErrClosed
	}
	return s.ctx.Err()
}
func (s *recordStore) ensureDirectory() error {
	if err := s.check(); err != nil {
		return err
	}
	if s.dir != "" {
		return nil
	}
	dir, err := os.MkdirTemp(s.root, "dnsx-private-")
	if err != nil {
		return err
	}
	if err = protectPrivateDirectory(dir); err != nil {
		return errors.Join(err, os.Remove(dir))
	}
	s.dir = dir
	return nil
}
func (s *recordStore) append(data []byte, copies int) error {
	return s.appendSized(data, copies, 0)
}
func (s *recordStore) appendSized(data []byte, copies, extra int) error {
	if err := s.check(); err != nil {
		return err
	}
	if copies < 1 || copies > int(^uint(0)>>1)-s.count {
		return fmt.Errorf("暂存计数无效")
	}
	if s.file == nil && s.used+len(data)+128+extra <= s.limit {
		s.memory = append(s.memory, storedRecord{append([]byte(nil), data...), copies})
		s.used += len(data) + 128 + extra
	} else {
		if s.file == nil {
			if err := s.ensureDirectory(); err != nil {
				return err
			}
			f, err := os.OpenFile(filepath.Join(s.dir, "records.bin"), os.O_CREATE|os.O_EXCL|os.O_RDWR, 0600)
			if err != nil {
				return err
			}
			s.file = f
			s.buffer = bufio.NewWriterSize(f, 32<<10)
			s.writer = s.buffer
			for _, r := range s.memory {
				if err = s.writeRecord(r.data, r.copies); err != nil {
					return err
				}
			}
			s.memory = nil
			s.used = 0
		}
		if err := s.writeRecord(data, copies); err != nil {
			return err
		}
	}
	s.count += copies
	s.physical++
	s.maxRecord = max(s.maxRecord, len(data))
	return nil
}
func (s *recordStore) writeRecord(data []byte, copies int) error {
	var h [20]byte
	binary.LittleEndian.PutUint64(h[:8], uint64(copies))
	binary.LittleEndian.PutUint64(h[8:16], uint64(len(data)))
	binary.LittleEndian.PutUint32(h[16:], crc32.ChecksumIEEE(data))
	if err := writeStoreBytes(s.writer, h[:]); err != nil {
		return err
	}
	return writeStoreBytes(s.writer, data)
}

func writeStoreBytes(w io.Writer, p []byte) error {
	n, e := w.Write(p)
	if e == nil && n != len(p) {
		e = io.ErrShortWrite
	}
	return e
}
func (s *recordStore) each(fn func([]byte, int) error) error {
	if err := s.check(); err != nil {
		return err
	}
	if s.file == nil {
		for _, r := range s.memory {
			if err := s.check(); err != nil {
				return err
			}
			if err := fn(r.data, r.copies); err != nil {
				return err
			}
		}
		return nil
	}
	if err := s.buffer.Flush(); err != nil {
		return err
	}
	if err := s.file.Sync(); err != nil {
		return err
	}
	if _, err := s.file.Seek(0, io.SeekStart); err != nil {
		return err
	}
	input := bufio.NewReaderSize(s.file, 32<<10)
	data := make([]byte, s.maxRecord)
	count := 0
	for i := 0; i < s.physical; i++ {
		if err := s.check(); err != nil {
			return err
		}
		var h [20]byte
		if _, err := io.ReadFull(input, h[:]); err != nil {
			return err
		}
		copies, size := binary.LittleEndian.Uint64(h[:8]), binary.LittleEndian.Uint64(h[8:16])
		if copies == 0 || copies > uint64(s.count-count) || size > uint64(s.maxRecord) {
			return fmt.Errorf("暂存记录头损坏")
		}
		record := data[:int(size)]
		if _, err := io.ReadFull(input, record); err != nil {
			return err
		}
		if crc32.ChecksumIEEE(record) != binary.LittleEndian.Uint32(h[16:]) {
			return fmt.Errorf("暂存记录校验失败")
		}
		if err := fn(record, int(copies)); err != nil {
			return err
		}
		count += int(copies)
	}
	if count != s.count {
		return fmt.Errorf("暂存记录数量不完整")
	}
	if _, err := input.ReadByte(); !errors.Is(err, io.EOF) {
		return fmt.Errorf("暂存记录存在尾随内容：%v", err)
	}
	return nil
}
func (s *recordStore) newStage() (*os.File, error) {
	if err := s.ensureDirectory(); err != nil {
		return nil, err
	}
	return os.CreateTemp(s.dir, "result-")
}
func (s *recordStore) close() error {
	if s.closed {
		return nil
	}
	s.closed = true
	var err error
	if s.file != nil {
		err = s.file.Close()
		err = errors.Join(err, os.Remove(s.file.Name()))
	}
	if s.dir != "" {
		err = errors.Join(err, os.Remove(s.dir))
	}
	s.memory = nil
	return err
}
