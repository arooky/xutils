package core

import (
	"bytes"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestLoadFileAndStdin(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	if err := os.WriteFile(p, []byte(sampleLog), 0o644); err != nil {
		t.Fatal(err)
	}
	text, display, errObj := Load(p, nil)
	if errObj != nil {
		t.Fatal(errObj)
	}
	if display != p {
		t.Fatalf("path=%q", display)
	}
	if Extract(text)[0].Message != "started" {
		t.Fatalf("%q", text)
	}

	text, display, errObj = Load("-", bytes.NewReader([]byte(sampleLog)))
	if errObj != nil || display != "-" {
		t.Fatalf("%s %v", display, errObj)
	}
	if len(Extract(text)) != 6 {
		t.Fatal(text)
	}
}

func TestLoadNotFound(t *testing.T) {
	_, _, errObj := Load(filepath.Join(t.TempDir(), "missing.log"), nil)
	if errObj == nil || errObj.Code != CodeNotFound {
		t.Fatalf("%v", errObj)
	}
	if exitFor(errObj) != ExitNotFound {
		t.Fatalf("exit=%d", exitFor(errObj))
	}
}

func TestLoadDirectory(t *testing.T) {
	_, _, errObj := Load(t.TempDir(), nil)
	if errObj == nil || errObj.Code != CodeNotAFile {
		t.Fatalf("%v", errObj)
	}
}

func TestLoadNULAndInvalidUTF8(t *testing.T) {
	dir := t.TempDir()
	bin := filepath.Join(dir, "a.bin")
	if err := os.WriteFile(bin, []byte("ok\x00no"), 0o644); err != nil {
		t.Fatal(err)
	}
	_, _, errObj := Load(bin, nil)
	if errObj == nil || errObj.Code != CodeBinaryFile {
		t.Fatalf("%v", errObj)
	}
	bad := filepath.Join(dir, "bad.txt")
	if err := os.WriteFile(bad, []byte("\xff\xfe"), 0o644); err != nil {
		t.Fatal(err)
	}
	_, _, errObj = Load(bad, nil)
	if errObj == nil || errObj.Code != CodeInvalidEncoding {
		t.Fatalf("%v", errObj)
	}
}

func TestLoadEmptyPath(t *testing.T) {
	_, _, errObj := Load("   ", nil)
	if errObj == nil || errObj.Code != CodeInvalidInput {
		t.Fatalf("%v", errObj)
	}
}

func TestLoadWindowsSlash(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows 验收 / 分隔符")
	}
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	if err := os.WriteFile(p, []byte("INFO hi\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	slash := strings.ReplaceAll(p, `\`, `/`)
	text, _, errObj := Load(slash, nil)
	if errObj != nil {
		t.Fatal(errObj)
	}
	if !strings.Contains(text, "INFO hi") {
		t.Fatalf("%q", text)
	}
}

func TestScanReportShape(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	if err := os.WriteFile(p, []byte(sampleLog), 0o644); err != nil {
		t.Fatal(err)
	}
	f, err := ParseFilter("error", "", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	out := Scan([]string{p}, nil, f)
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("%+v", out)
	}
	if out.Report.Scanned != 6 || out.Report.Matched != 2 {
		t.Fatalf("%+v", out.Report)
	}
	if out.Report.Level == nil || *out.Report.Level != LevelError {
		t.Fatalf("level=%v", out.Report.Level)
	}
	if out.Report.Events == nil {
		t.Fatal("events 不应为 nil")
	}
	if out.Report.Path != p || len(out.Report.Paths) != 1 || out.Report.Paths[0] != p {
		t.Fatalf("paths=%+v", out.Report)
	}
	if out.Report.Events[0].Path != p {
		t.Fatalf("event.path=%q", out.Report.Events[0].Path)
	}
}

func TestScanSingleFileKeepsOrder(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "out-of-order.log")
	body := "2026-07-27T18:00:00Z INFO later\n2026-07-27T17:00:00Z INFO earlier\n"
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	out := Scan([]string{p}, nil, Filter{})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Matched != 2 {
		t.Fatalf("%+v", out)
	}
	if out.Report.Events[0].Message != "later" || out.Report.Events[1].Message != "earlier" {
		t.Fatalf("单文件不得按时间重排：%+v", out.Report.Events)
	}
}

func TestScanMergeByTimestamp(t *testing.T) {
	dir := t.TempDir()
	app := filepath.Join(dir, "app.log")
	worker := filepath.Join(dir, "worker.log")
	if err := os.WriteFile(app, []byte("2026-07-27T17:10:00+08:00 INFO started\n2026-07-27T17:30:00+08:00 ERROR boom\nplain line\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(worker, []byte("2026-07-27T17:20:00+08:00 INFO worker up\n2026-07-27T17:20:00+08:00 INFO worker same\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := Scan([]string{app, worker}, nil, Filter{})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("%+v", out)
	}
	if out.Report.Scanned != 5 || out.Report.Matched != 5 {
		t.Fatalf("%+v", out.Report)
	}
	got := make([]string, 0, len(out.Report.Events))
	for _, ev := range out.Report.Events {
		got = append(got, ev.Message+"@"+filepath.Base(ev.Path))
	}
	want := []string{"started@app.log", "worker up@worker.log", "worker same@worker.log", "boom@app.log", "plain line@app.log"}
	if strings.Join(got, ",") != strings.Join(want, ",") {
		t.Fatalf("合并序 got=%v want=%v", got, want)
	}
}

func TestScanFailFastMissing(t *testing.T) {
	dir := t.TempDir()
	ok := filepath.Join(dir, "ok.log")
	if err := os.WriteFile(ok, []byte("INFO hi\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := Scan([]string{ok, filepath.Join(dir, "missing.log")}, nil, Filter{})
	if out.ExitCode != ExitNotFound || out.Report != nil || out.Err == nil || out.Err.Code != CodeNotFound {
		t.Fatalf("%+v", out)
	}
}
