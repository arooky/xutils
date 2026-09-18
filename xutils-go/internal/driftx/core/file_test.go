package core

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestWriteReadRoundTrip(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	doc := Capture(testProbe())
	if err := WriteDocument(p, doc); err != nil {
		t.Fatal(err)
	}
	got, err := ReadDocument(p)
	if err != nil {
		t.Fatal(err)
	}
	if got.Schema != SnapshotSchema || got.Hostname != "dev-pc" {
		t.Fatalf("%+v", got)
	}
	if len(got.Tools) != len(ToolCatalog) {
		t.Fatalf("tools=%d", len(got.Tools))
	}
}

func TestReadCRLFAndBOM(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "crlf.json")
	raw := "\uFEFF{\r\n  \"schema\": \"driftx.snapshot.v1\",\r\n  \"captured_at\": \"2026-01-01T00:00:00Z\",\r\n  \"os\": \"windows\",\r\n  \"arch\": \"amd64\",\r\n  \"hostname\": \"x\",\r\n  \"path_separator\": \";\",\r\n  \"path\": [],\r\n  \"tools\": [],\r\n  \"env\": []\r\n}\r\n"
	if err := os.WriteFile(p, []byte(raw), 0o644); err != nil {
		t.Fatal(err)
	}
	doc, e := ReadDocument(p)
	if e != nil {
		t.Fatal(e)
	}
	if doc.OS != "windows" {
		t.Fatalf("%+v", doc)
	}
}

func TestReadInvalidSchema(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "bad.json")
	if err := os.WriteFile(p, []byte(`{"schema":"nope","path":[],"tools":[],"env":[]}`), 0o644); err != nil {
		t.Fatal(err)
	}
	_, e := ReadDocument(p)
	if e == nil || e.Code != CodeInvalidSnapshot {
		t.Fatalf("%v", e)
	}
}

func TestWriteRejectsDashAndDir(t *testing.T) {
	if e := WriteDocument("-", &Document{Schema: SnapshotSchema}); e == nil || e.Code != CodeInvalidPath {
		t.Fatalf("dash: %v", e)
	}
	dir := t.TempDir()
	if e := WriteDocument(dir, &Document{Schema: SnapshotSchema, Path: []string{}, Tools: []ToolEntry{}, Env: []EnvEntry{}}); e == nil || e.Code != CodeNotAFile {
		t.Fatalf("dir: %v", e)
	}
}

func TestReadMissingFile(t *testing.T) {
	_, e := ReadDocument(filepath.Join(t.TempDir(), "nope.json"))
	if e == nil || e.Code != CodeNotFound {
		t.Fatalf("%v", e)
	}
}

func TestWriteMissingParent(t *testing.T) {
	p := filepath.Join(t.TempDir(), "no-such-dir", "env.json")
	e := WriteDocument(p, Capture(testProbe()))
	if e == nil || e.Code != CodeNotFound {
		t.Fatalf("%v", e)
	}
}

func TestEmptyValueVsUnsetRoundTrip(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	doc := Capture(testProbe())
	if err := WriteDocument(p, doc); err != nil {
		t.Fatal(err)
	}
	raw, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	s := string(raw)
	if !strings.Contains(s, `"name": "JAVA_HOME"`) || !strings.Contains(s, `"value": ""`) {
		t.Fatalf("空值应序列化为空串：%s", s)
	}
	if !strings.Contains(s, `"version": null`) {
		t.Fatalf("未探测应写出 version null：%s", s)
	}
}
