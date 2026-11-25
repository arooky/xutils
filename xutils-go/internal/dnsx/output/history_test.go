package output

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"github.com/xutils/xutils-go/internal/dnsx/core"
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"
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
