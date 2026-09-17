package core

import (
	"bytes"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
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
	f, err := ParseFilter("error", "", "")
	if err != nil {
		t.Fatal(err)
	}
	out := Scan(p, nil, f)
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
}
