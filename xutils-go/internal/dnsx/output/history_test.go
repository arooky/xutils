package output

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/dnsx/core"
)

func historyReport(t *testing.T, n int, limit int, root string) *core.LookupReport {
	t.Helper()
	out := core.Lookup(context.Background(), core.Options{Name: "synthetic.test", Types: []string{"A"}, Timeout: time.Minute, Repeat: n, HistoryMemoryBytes: limit, TemporaryRoot: root, Lookup: func(context.Context, string, string) ([]net.IP, error) {
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}})
	if out.ExitCode != 0 {
		t.Fatalf("%+v", out)
	}
	t.Cleanup(func() { _ = out.Report.CloseHistory() })
	return out.Report
}

func TestCorruptHistoryPublishesNoBusinessJSON(t *testing.T) {
	root := t.TempDir()
	r := historyReport(t, 1000, 1, root)
	if e := r.EachAttempt(func(int, core.Attempt) error { return nil }); e != nil {
		t.Fatal(e)
	}
	files, e := filepath.Glob(filepath.Join(root, "dnsx-private-*", "records.bin"))
	if e != nil || len(files) != 1 {
		t.Fatal(files, e)
	}
	if e = os.Truncate(files[0], 1); e != nil {
		t.Fatal(e)
	}
	var out bytes.Buffer
	e = WriteJSON(&out, r, true, nil)
	var prepare *PreparationError
	if !errors.As(e, &prepare) || out.Len() != 0 {
		t.Fatalf("损坏历史发布了不完整JSON：%v %d", e, out.Len())
	}
	out.Reset()
	e = WriteResult(&out, r, true)
	if !errors.As(e, &prepare) || out.Len() != 0 {
		t.Fatalf("quiet忽略损坏历史并发布判断：%v %q", e, out.String())
	}
	if e = r.CloseHistory(); e != nil {
		t.Fatal(e)
	}
	entries, _ := os.ReadDir(root)
	if len(entries) != 0 {
		t.Fatal("准备失败后遗留私有暂存")
	}
}
func TestSpilledHistoryJSONAndHumanExactlyMatchInMemory(t *testing.T) {
	for _, n := range []int{2, 1000} {
		root := t.TempDir()
		r := historyReport(t, n, 1, root)
		if !r.HistorySpilled() {
			t.Fatal("未溢写")
		}
		copyReport := *r
		copyReport.Attempts = make([]core.Attempt, 0, n)
		if e := r.EachAttempt(func(_ int, a core.Attempt) error { copyReport.Attempts = append(copyReport.Attempts, a); return nil }); e != nil {
			t.Fatal(e)
		}
		var wantJSON bytes.Buffer
		encoder := json.NewEncoder(&wantJSON)
		encoder.SetEscapeHTML(false)
		encoder.SetIndent("", "  ")
		if e := encoder.Encode(Envelope{core.ToolName, core.Version, core.CommandName, true, &copyReport, nil}); e != nil {
			t.Fatal(e)
		}
		var got bytes.Buffer
		if e := WriteJSON(&got, r, true, nil); e != nil {
			t.Fatal(e)
		}
		if !bytes.Equal(got.Bytes(), wantJSON.Bytes()) {
			t.Fatalf("JSON不一致，实际长度%d期望%d", got.Len(), wantJSON.Len())
		}
		got.Reset()
		if e := WriteResult(&got, r, false); e != nil {
			t.Fatal(e)
		}
		if got.String() != FormatResult(&copyReport, false)+"\n" {
			t.Fatal("人读顺序/格式改变")
		}
		if e := r.CloseHistory(); e != nil {
			t.Fatal(e)
		}
		entries, _ := os.ReadDir(root)
		if len(entries) != 0 {
			t.Fatal("阶段发布后遗留暂存")
		}
	}
}

// 四次查询没有任何记录，但只有两轮真正完成。存储方式不得改变状态和计数。
func TestRepeatStatusAfterSpill(t *testing.T) {
	var beforeJSON, beforeText []byte
	for _, limit := range []int{0, 1} {
		root := t.TempDir()
		calls := 0
		fixed := time.Now()
		out := core.Lookup(context.Background(), core.Options{
			Name: "synthetic.test", Types: []string{"A"}, Repeat: 4,
			Timeout: time.Minute, TemporaryRoot: root, HistoryMemoryBytes: limit,
			Now: func() time.Time { return fixed },
			Lookup: func(context.Context, string, string) ([]net.IP, error) {
				calls++
				switch calls {
				case 1:
					return nil, &net.DNSError{IsTimeout: true}
				case 2:
					return nil, errors.New("server misbehaving")
				case 3:
					return nil, &net.DNSError{IsNotFound: true}
				default:
					return nil, nil
				}
			},
		})
		if out.ExitCode != core.ExitTimeout || out.Report == nil || out.Report.HistorySpilled() != (limit == 1) {
			t.Fatalf("超时优先于查找失败：%+v", out)
		}
		r := out.Report
		var raw, text bytes.Buffer
		if err := WriteJSON(&raw, r, false, out.Err); err != nil {
			t.Fatal(err)
		}
		if err := WriteResult(&text, r, false); err != nil {
			t.Fatal(err)
		}
		var decoded Envelope
		if err := json.Unmarshal(raw.Bytes(), &decoded); err != nil {
			t.Fatal(err)
		}
		got := decoded.Result
		if got == nil || got.RepeatSummary == nil || got.Requested != 4 || got.Completed != 2 || len(got.Attempts) != 4 || got.Match == nil || *got.Match {
			t.Fatalf("轮次汇总错误：%s", raw.String())
		}
		for i, want := range []string{"timeout", "failed", "completed", "completed"} {
			a := got.Attempts[i]
			if a.Status != want || a.Records == nil || len(a.Records) != 0 {
				t.Fatal(a)
			}
		}
		const expected = "已完成 2/4 轮，其中 0 轮有所求记录。无法判断整组是否一致。\n" +
			"attempt 1: timeout\nattempt 2: failed\nattempt 3: completed\n  无所求记录\nattempt 4: completed\n  无所求记录\ncompleted: 2/4\nmatch: false\nelapsed: 0s\n"
		if text.String() != expected {
			t.Fatalf("逐轮结果：%q", text.String())
		}
		if limit == 0 {
			beforeJSON, beforeText = raw.Bytes(), text.Bytes()
		} else if !bytes.Equal(beforeJSON, raw.Bytes()) || !bytes.Equal(beforeText, text.Bytes()) {
			t.Fatal("暂存与内存输出不一致")
		}
		reader, writer := io.Pipe()
		_ = reader.Close()
		if err := WriteJSON(writer, r, false, out.Err); !errors.Is(err, io.ErrClosedPipe) {
			t.Fatal(err)
		}
		_ = writer.Close()
		if err := r.CloseHistory(); err != nil {
			t.Fatal(err)
		}
		if entries, err := os.ReadDir(root); err != nil || len(entries) != 0 {
			t.Fatal(entries, err)
		}
	}
}
