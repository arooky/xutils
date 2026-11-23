package output

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/core"
)

func historyReport(t *testing.T, limit int, root string) *core.RetryReport {
	t.Helper()
	report := core.NewRetryReport(8, "constant", limit, root)
	for i := 1; i <= 8; i++ {
		if err := report.AppendAttempt(core.AttemptRecord{Attempt: i, ExitCode: i % 2, DurationMs: 1.25, DelayBeforeMs: .5, TimedOut: i == 3}); err != nil {
			t.Fatal(err)
		}
	}
	t.Cleanup(func() {
		if err := report.Close(); err != nil {
			t.Error(err)
		}
	})
	return report
}

func TestLargeHistoryPublishesCompleteJSONWithStreamingDecoder(t *testing.T) {
	report := core.NewRetryReport(50000, "constant", 1024, t.TempDir())
	defer report.Close()
	for i := 1; i <= 50000; i++ {
		if err := report.AppendAttempt(core.AttemptRecord{Attempt: i, ExitCode: 7, DurationMs: .25, TimedOut: i%3 == 0}); err != nil {
			t.Fatal(err)
		}
	}
	runtime.GC()
	var before runtime.MemStats
	runtime.ReadMemStats(&before)
	reader, writer := io.Pipe()
	done := make(chan error, 1)
	go func() {
		decoder := json.NewDecoder(reader)
		count := 0
		found := false
		finish := func(err error) { _ = reader.CloseWithError(err); done <- err }
		for {
			token, err := decoder.Token()
			if err == io.EOF {
				break
			}
			if err != nil {
				finish(err)
				return
			}
			if token != "history" {
				continue
			}
			found = true
			if _, err := decoder.Token(); err != nil {
				finish(err)
				return
			}
			for decoder.More() {
				var record core.AttemptRecord
				if err := decoder.Decode(&record); err != nil {
					finish(err)
					return
				}
				count++
				if record.Attempt != count || record.ExitCode != 7 || record.DurationMs != .25 || record.TimedOut != (count%3 == 0) {
					finish(fmt.Errorf("记录顺序或字段丢失：%+v", record))
					return
				}
			}
			if _, err := decoder.Token(); err != nil {
				finish(err)
				return
			}
		}
		if !found || count != 50000 {
			finish(fmt.Errorf("JSON历史不完整：%d", count))
			return
		}
		finish(nil)
	}()
	started := time.Now()
	err := WriteJSON(writer, report, false, nil)
	_ = writer.CloseWithError(err)
	if err != nil {
		t.Fatal(err)
	}
	if err := <-done; err != nil {
		t.Fatal(err)
	}
	runtime.GC()
	var after runtime.MemStats
	runtime.ReadMemStats(&after)
	retained := int64(after.HeapAlloc) - int64(before.HeapAlloc)
	if retained > 2*1024*1024 {
		t.Fatalf("JSON输出完成后仍保留大量内存：retained=%d", retained)
	}
	t.Logf("records=50000 JSON逐条独立解码完整，GC后保留内存增量=%d（不是峰值证据），elapsed=%s；私有存储峰值2文件/2句柄（历史+结果暂存）", retained, time.Since(started))
}

func TestSpilledJSONMatchesMemoryReportByteForByte(t *testing.T) {
	memory := historyReport(t, 1024, t.TempDir())
	disk := historyReport(t, 1, t.TempDir())
	var expected, actual bytes.Buffer
	errObject := &core.Error{Code: core.CodeRetriesExhausted, Message: "<合成错误>&"}
	if err := WriteJSON(&expected, memory, false, errObject); err != nil {
		t.Fatal(err)
	}
	if err := WriteJSON(&actual, disk, false, errObject); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(expected.Bytes(), actual.Bytes()) {
		t.Fatalf("溢写改变JSON：\nwant=%s\ngot=%s", expected.Bytes(), actual.Bytes())
	}
}

func TestHistoryReadFailurePublishesNoBusinessJSON(t *testing.T) {
	root := t.TempDir()
	report := historyReport(t, 1, root)
	directories, err := os.ReadDir(root)
	if err != nil || len(directories) != 1 {
		t.Fatal(err)
	}
	path := filepath.Join(root, directories[0].Name(), "history.bin")
	if err := os.Truncate(path, 1); err != nil {
		t.Fatal(err)
	}
	var output bytes.Buffer
	err = WriteJSON(&output, report, false, nil)
	var preparation *PreparationError
	if !errors.As(err, &preparation) || output.Len() != 0 {
		t.Fatalf("损坏历史仍发布部分业务JSON：err=%v output=%s", err, output.Bytes())
	}
}

type closedOutput struct{ writes int }

func (w *closedOutput) Write([]byte) (int, error) { w.writes++; return 0, io.ErrClosedPipe }
func TestStdoutFailureIsNotPreparationFailure(t *testing.T) {
	report := historyReport(t, 1, t.TempDir())
	writer := &closedOutput{}
	err := WriteJSON(writer, report, true, nil)
	var preparation *PreparationError
	if !errors.Is(err, io.ErrClosedPipe) || errors.As(err, &preparation) || writer.writes != 1 {
		t.Fatalf("stdout错误被错误重发：err=%v writes=%d", err, writer.writes)
	}
}
