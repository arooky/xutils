package core

import (
	"bytes"
	"errors"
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
	if strings.Contains(s, `"command"`) || strings.Contains(s, `"ok"`) {
		t.Fatalf("磁盘文档不得是 CLI envelope：%s", s)
	}
}

func writeSnap(t *testing.T, body string) string {
	t.Helper()
	p := filepath.Join(t.TempDir(), "snap.json")
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

func TestReadDistinguishesMissingNullTypeAndEmpty(t *testing.T) {
	const base = `{"schema":"driftx.snapshot.v1","captured_at":"2026-01-01T00:00:00Z","os":"windows","arch":"amd64","hostname":"","path_separator":";","path":[],"tools":[{"name":"git","found":false,"path":null}],"env":[]}`
	p := writeSnap(t, base)
	doc, e := ReadDocument(p)
	if e != nil {
		t.Fatal(e)
	}
	if doc.Path == nil || doc.Tools == nil || doc.Env == nil {
		t.Fatalf("合法空集合不得变成 nil：%+v", doc)
	}
	if len(doc.Tools) != 1 || doc.Tools[0].Version != nil {
		t.Fatalf("缺 version 键应视为 null：%+v", doc.Tools)
	}

	cases := []struct {
		name string
		body string
		want string
	}{
		{"missing path", `{"schema":"driftx.snapshot.v1","tools":[],"env":[]}`, "缺少 path"},
		{"null path", `{"schema":"driftx.snapshot.v1","path":null,"tools":[],"env":[]}`, "path 为 null"},
		{"path type", `{"schema":"driftx.snapshot.v1","path":{},"tools":[],"env":[]}`, "path 类型错误"},
		{"missing tools", `{"schema":"driftx.snapshot.v1","path":[],"env":[]}`, "缺少 tools"},
		{"null tools", `{"schema":"driftx.snapshot.v1","path":[],"tools":null,"env":[]}`, "tools 为 null"},
		{"missing env", `{"schema":"driftx.snapshot.v1","path":[],"tools":[]}`, "缺少 env"},
		{"null env", `{"schema":"driftx.snapshot.v1","path":[],"tools":[],"env":null}`, "env 为 null"},
		{"env type", `{"schema":"driftx.snapshot.v1","path":[],"tools":[],"env":"x"}`, "env 类型错误"},
		{"tool found type", `{"schema":"driftx.snapshot.v1","path":[],"tools":[{"name":"git","found":"yes","path":null,"version":null}],"env":[]}`, "类型错误"},
		{"trailing", base + "\n{}", "不是合法 JSON"},
		{"envelope", `{"tool":"driftx","version":"0.4.0","command":"snapshot","ok":true,"result":{"snapshot":` + base + `},"error":null}`, "schema"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			_, e := ReadDocument(writeSnap(t, c.body))
			if e == nil || e.Code != CodeInvalidSnapshot || !strings.Contains(e.Message, c.want) {
				t.Fatalf("got=%v want substring %q", e, c.want)
			}
		})
	}
}

func TestReadInvalidUTF8Snapshot(t *testing.T) {
	p := filepath.Join(t.TempDir(), "bad.json")
	if err := os.WriteFile(p, []byte{0xff, 0xfe, '{', '}'}, 0o644); err != nil {
		t.Fatal(err)
	}
	_, e := ReadDocument(p)
	if e == nil || e.Code != CodeInvalidSnapshot {
		t.Fatalf("%v", e)
	}
}

func TestReadDirectoryAndWritePermission(t *testing.T) {
	dir := t.TempDir()
	_, e := ReadDocument(dir)
	if e == nil || e.Code != CodeNotAFile {
		t.Fatalf("dir read: %v", e)
	}
	p := filepath.Join(dir, "ro.json")
	old := []byte("{}\n")
	if err := os.WriteFile(p, old, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(p, 0o444); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(p, 0o644) })
	e = WriteDocument(p, Capture(testProbe()))
	if e == nil || e.Code != CodePermissionDenied {
		t.Fatalf("readonly write: %v", e)
	}
	got, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, old) {
		t.Fatalf("只读文件被改写：%q", got)
	}
	assertNoDriftxTemp(t, dir)
}

func TestWriteOverwriteReplacesBytes(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	if err := os.WriteFile(p, []byte("OLD-SNAPSHOT"), 0o644); err != nil {
		t.Fatal(err)
	}
	if e := WriteDocument(p, Capture(testProbe())); e != nil {
		t.Fatal(e)
	}
	raw, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if bytes.Contains(raw, []byte("OLD-SNAPSHOT")) {
		t.Fatalf("旧字节仍在：%s", raw)
	}
	got, e := ReadDocument(p)
	if e != nil || got.Hostname != "dev-pc" {
		t.Fatalf("read=%v doc=%+v", e, got)
	}
	assertNoDriftxTemp(t, dir)
}

func TestWriteSyncFailureKeepsOldBytes(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	old := []byte("KEEP-OLD-BYTES\n")
	if err := os.WriteFile(p, old, 0o644); err != nil {
		t.Fatal(err)
	}
	orig := syncSnapshot
	syncSnapshot = func(*os.File) error { return errors.New("sync failed") }
	t.Cleanup(func() { syncSnapshot = orig })

	e := WriteDocument(p, Capture(testProbe()))
	if e == nil {
		t.Fatal("Sync 失败应返回错误")
	}
	got, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, old) {
		t.Fatalf("旧字节被改：%q", got)
	}
	assertNoDriftxTemp(t, dir)
}

func TestWriteReplaceFailureKeepsOldBytes(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	old := []byte("KEEP-OLD-BYTES\n")
	if err := os.WriteFile(p, old, 0o644); err != nil {
		t.Fatal(err)
	}
	orig := replaceSnapshot
	replaceSnapshot = func(string, string) error { return errors.New("replace failed") }
	t.Cleanup(func() { replaceSnapshot = orig })

	e := WriteDocument(p, Capture(testProbe()))
	if e == nil {
		t.Fatal("替换失败应返回错误")
	}
	got, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, old) {
		t.Fatalf("旧字节被改：%q", got)
	}
	assertNoDriftxTemp(t, dir)
}

func TestWriteReplaceDirectoryKeepsDir(t *testing.T) {
	dir := t.TempDir()
	dest := filepath.Join(dir, "target-dir")
	if err := os.Mkdir(dest, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := writeSnapshotBytes(dest, []byte("must-not-land")); err == nil {
		t.Fatal("替换目录应失败")
	}
	fi, err := os.Stat(dest)
	if err != nil || !fi.IsDir() {
		t.Fatalf("目录应保留：%v", err)
	}
	entries, err := os.ReadDir(dest)
	if err != nil || len(entries) != 0 {
		t.Fatalf("目录应仍为空：%v %v", err, entries)
	}
	if _, err := os.Stat(filepath.Join(dir, "must-not-land")); err == nil {
		t.Fatal("失败路径不得留下新文件")
	}
	assertNoDriftxTemp(t, dir)
}

func assertNoDriftxTemp(t *testing.T, dir string) {
	t.Helper()
	entries, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	for _, ent := range entries {
		name := ent.Name()
		if strings.Contains(name, ".driftx-") && strings.HasSuffix(name, ".tmp") {
			t.Fatalf("临时文件残留：%s", name)
		}
	}
}
