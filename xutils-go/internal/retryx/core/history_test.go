package core

import (
	"context"
	"errors"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"syscall"
	"testing"
	"time"
	"unsafe"
)

type countRunner struct {
	runs int
	exit int
}

func (*countRunner) LookPath(file string) (string, error) { return file, nil }
func (r *countRunner) Run(context.Context, RunRequest) RunResult {
	r.runs++
	return RunResult{ExitCode: r.exit}
}

func TestHugeAttemptCountDoesNotPreallocateRequestedHistory(t *testing.T) {
	runner := &countRunner{}
	out := Retry(context.Background(), Options{MaxAttempts: int(^uint(0) >> 1), Argv: []string{"synthetic"}, Runner: runner, Sleep: noSleep})
	defer out.Report.Close()
	if out.ExitCode != 0 || runner.runs != 1 || len(out.Report.History) != 1 || cap(out.Report.History) > 64 {
		t.Fatalf("巨大参数异常：out=%+v runs=%d", out, runner.runs)
	}
}

func TestHistorySpillsCompleteOrderedRecordsWithBoundedMemory(t *testing.T) {
	runtime.GC()
	var before runtime.MemStats
	runtime.ReadMemStats(&before)
	runner := &countRunner{exit: 7}
	root := t.TempDir()
	started := time.Now()
	out := Retry(context.Background(), Options{MaxAttempts: 50000, Argv: []string{"synthetic"}, Runner: runner, Sleep: noSleep, TempRoot: root})
	if out.Report == nil {
		t.Fatal(out.Err)
	}
	defer out.Report.Close()
	if !out.Report.HistorySpilled() || len(out.Report.History) != 0 || out.Report.AttemptsUsed != 50000 || out.Report.FinalExitCode != 7 {
		t.Fatalf("历史不完整：%+v", out.Report)
	}
	count := 0
	if err := out.Report.EachAttempt(func(record AttemptRecord) error {
		count++
		if record.Attempt != count || record.ExitCode != 7 {
			t.Fatalf("顺序/字段变化：%+v", record)
		}
		return nil
	}); err != nil {
		t.Fatal(err)
	}
	if count != 50000 {
		t.Fatal(count)
	}
	runtime.GC()
	var after runtime.MemStats
	runtime.ReadMemStats(&after)
	retained := int64(after.HeapAlloc) - int64(before.HeapAlloc)
	if retained > 2*1024*1024 {
		t.Fatalf("50000条历史保留内存过大：%d", retained)
	}
	info, err := out.Report.history.file.Stat()
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("records=%d memory_records=%d fixed_record=%d Go_record_size=%d retained_heap_delta=%d spool_bytes=%d files=1 handles=1 elapsed=%s", count, len(out.Report.History), historyRecordBytes, unsafe.Sizeof(AttemptRecord{}), retained, info.Size(), time.Since(started))
	if err := out.Report.Close(); err != nil {
		t.Fatal(err)
	}
	if entries, err := os.ReadDir(root); err != nil || len(entries) != 0 {
		t.Fatalf("未清理：%v %v", entries, err)
	}
}

type diskFullWriter struct{}

func (diskFullWriter) Write([]byte) (int, error) { return 0, syscall.ENOSPC }

func TestHistoryFaultsStopAndCleanUp(t *testing.T) {
	root := t.TempDir()
	bad := filepath.Join(root, "not-a-directory")
	if err := os.WriteFile(bad, []byte("x"), 0600); err != nil {
		t.Fatal(err)
	}
	runner := &countRunner{exit: 1}
	out := Retry(context.Background(), Options{MaxAttempts: 10, Argv: []string{"synthetic"}, Runner: runner, Sleep: noSleep, HistoryMemoryLimit: 1, TempRoot: bad})
	if out.ExitCode != 1 || out.Err == nil || out.Err.Code != CodeResourceError || out.Report != nil || runner.runs != 2 {
		t.Fatalf("资源失败仍重试或伪报告：%+v runs=%d", out, runner.runs)
	}
	report := NewRetryReport(10, "constant", 1, root)
	defer report.Close()
	for i := 1; i <= 2; i++ {
		if err := report.AppendAttempt(AttemptRecord{Attempt: i, ExitCode: 1}); err != nil {
			t.Fatal(err)
		}
	}
	report.history.writer = diskFullWriter{}
	if err := report.AppendAttempt(AttemptRecord{Attempt: 3}); !errors.Is(err, syscall.ENOSPC) {
		t.Fatalf("磁盘满未传播：%v", err)
	}
	if report.AttemptsUsed != 2 {
		t.Fatal("失败记录被计为成功保存")
	}
	if err := report.history.file.Truncate(1); err != nil {
		t.Fatal(err)
	}
	if err := report.EachAttempt(func(AttemptRecord) error { return nil }); err == nil {
		t.Fatal("损坏文件被视为完整历史")
	}
	if err := report.Close(); err != nil {
		t.Fatal(err)
	}
	if err := report.AppendAttempt(AttemptRecord{}); !errors.Is(err, os.ErrClosed) {
		t.Fatalf("关闭后仍追加：%v", err)
	}
	if err := writeHistoryRecord(shortRecordWriter{}, AttemptRecord{}); !errors.Is(err, io.ErrShortWrite) {
		t.Fatalf("短写未拒绝：%v", err)
	}
}

type shortRecordWriter struct{}

func (shortRecordWriter) Write(data []byte) (int, error) { return len(data) - 1, nil }

func TestHistoryThresholdBoundary(t *testing.T) {
	report := NewRetryReport(1025, "constant", 1024, t.TempDir())
	defer report.Close()
	for i := 1; i <= 1024; i++ {
		if err := report.AppendAttempt(AttemptRecord{Attempt: i}); err != nil {
			t.Fatal(err)
		}
	}
	if report.HistorySpilled() || len(report.History) != 1024 {
		t.Fatal("边界前发生非预期溢写")
	}
	if err := report.AppendAttempt(AttemptRecord{Attempt: 1025}); err != nil {
		t.Fatal(err)
	}
	if !report.HistorySpilled() || len(report.History) != 0 || report.AttemptsUsed != 1025 {
		t.Fatal("越界未释放内存历史")
	}
}
