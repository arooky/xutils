package core

import (
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"math"
	"os"
	"path/filepath"
)

const historyMemoryLimit = 1024
const historyRecordBytes = 33

type historyStore struct {
	limit   int
	root    string
	dir     string
	file    *os.File
	writer  io.Writer
	spilled bool
	closed  bool
}

// NewRetryReport 只预留小容量；阈值/临时根供本工具I/O测试注入，不是CLI选项。
func NewRetryReport(maxAttempts int, backoff string, memoryLimit int, tempRoot string) *RetryReport {
	if memoryLimit <= 0 || memoryLimit > historyMemoryLimit {
		memoryLimit = historyMemoryLimit
	}
	return &RetryReport{AttemptsMax: maxAttempts, Backoff: backoff,
		History: make([]AttemptRecord, 0, min(max(0, maxAttempts), 64, memoryLimit)),
		history: &historyStore{limit: memoryLimit, root: tempRoot}}
}

func (r *RetryReport) ensurePrivateDirectory() error {
	if r.history == nil {
		r.history = &historyStore{limit: historyMemoryLimit}
	}
	if r.history.closed {
		return os.ErrClosed
	}
	if r.history.dir != "" {
		return nil
	}
	root := r.history.root
	if root == "" {
		root = os.TempDir()
	}
	root, err := filepath.Abs(root)
	if err != nil {
		return err
	}
	dir, err := os.MkdirTemp(root, "retryx-private-")
	if err != nil {
		return err
	}
	if err := protectPrivateDirectory(dir); err != nil {
		_ = os.Remove(dir)
		return err
	}
	r.history.dir = dir
	return nil
}

// AppendAttempt 完整保留每条历史；超过阈值后单一顺序文件，不累计段索引。
func (r *RetryReport) AppendAttempt(record AttemptRecord) error {
	if r.history == nil {
		r.history = &historyStore{limit: historyMemoryLimit}
	}
	h := r.history
	if h.closed {
		return os.ErrClosed
	}
	if h.file == nil && len(r.History) < h.limit {
		r.History = append(r.History, record)
	} else {
		if h.file == nil {
			if err := r.ensurePrivateDirectory(); err != nil {
				return err
			}
			file, err := os.OpenFile(filepath.Join(h.dir, "history.bin"), os.O_CREATE|os.O_EXCL|os.O_RDWR, 0600)
			if err != nil {
				return err
			}
			h.file = file
			h.writer = file
			h.spilled = true
			for _, previous := range r.History {
				if err := writeHistoryRecord(file, previous); err != nil {
					return err
				}
			}
			r.History = nil
		}
		if err := writeHistoryRecord(h.writer, record); err != nil {
			return err
		}
	}
	r.AttemptsUsed++
	r.FinalExitCode = record.ExitCode
	return nil
}

func writeHistoryRecord(w io.Writer, record AttemptRecord) error {
	var raw [historyRecordBytes]byte
	binary.LittleEndian.PutUint64(raw[0:8], uint64(record.Attempt))
	binary.LittleEndian.PutUint64(raw[8:16], uint64(int64(record.ExitCode)))
	binary.LittleEndian.PutUint64(raw[16:24], math.Float64bits(record.DurationMs))
	binary.LittleEndian.PutUint64(raw[24:32], math.Float64bits(record.DelayBeforeMs))
	if record.TimedOut {
		raw[32] = 1
	}
	n, err := w.Write(raw[:])
	if err == nil && n != len(raw) {
		err = io.ErrShortWrite
	}
	return err
}

// EachAttempt 同序读取，内存路径和文件路径使用同一记录模型。
func (r *RetryReport) EachAttempt(visit func(AttemptRecord) error) error {
	if r.history != nil && r.history.closed {
		return os.ErrClosed
	}
	if r.history == nil || r.history.file == nil {
		for _, record := range r.History {
			if err := visit(record); err != nil {
				return err
			}
		}
		return nil
	}
	if int64(r.AttemptsUsed) > math.MaxInt64/historyRecordBytes {
		return fmt.Errorf("历史记录长度溢出")
	}
	file := r.history.file
	info, err := file.Stat()
	if err != nil {
		return err
	}
	if info.Size() != int64(r.AttemptsUsed)*historyRecordBytes {
		return fmt.Errorf("历史文件长度不完整")
	}
	var raw [historyRecordBytes]byte
	for i := 0; i < r.AttemptsUsed; i++ {
		if _, err := file.ReadAt(raw[:], int64(i)*historyRecordBytes); err != nil {
			return err
		}
		if raw[32] > 1 {
			return fmt.Errorf("历史记录布尔值损坏")
		}
		record := AttemptRecord{Attempt: int(binary.LittleEndian.Uint64(raw[0:8])), ExitCode: int(int64(binary.LittleEndian.Uint64(raw[8:16]))), DurationMs: math.Float64frombits(binary.LittleEndian.Uint64(raw[16:24])), DelayBeforeMs: math.Float64frombits(binary.LittleEndian.Uint64(raw[24:32])), TimedOut: raw[32] != 0}
		if err := visit(record); err != nil {
			return err
		}
	}
	return nil
}

// HistorySpilled 不暴露私有文件路径；输出层据此选择有界的暂存发布。
func (r *RetryReport) HistorySpilled() bool {
	return r != nil && r.history != nil && r.history.spilled
}

// NewOutputStage 在同一受保护目录中创建独占结果暂存文件。
func (r *RetryReport) NewOutputStage() (*os.File, error) {
	if err := r.ensurePrivateDirectory(); err != nil {
		return nil, err
	}
	return os.CreateTemp(r.history.dir, "result-")
}

// Close 关闭并删除本报告创建的文件与空目录；不递归删除未知内容。
func (r *RetryReport) Close() error {
	if r == nil || r.history == nil {
		return nil
	}
	h := r.history
	if h.closed {
		return nil
	}
	h.closed = true
	var errs []error
	if h.file != nil {
		name := h.file.Name()
		errs = append(errs, h.file.Close())
		h.file = nil
		if err := os.Remove(name); err != nil && !os.IsNotExist(err) {
			errs = append(errs, err)
		}
	}
	if h.dir != "" {
		if err := os.Remove(h.dir); err != nil && !os.IsNotExist(err) {
			errs = append(errs, err)
		}
		h.dir = ""
	}
	return errors.Join(errs...)
}
