package core

import (
	"bytes"
	"context"
	"errors"
	"os"
	"path/filepath"
	"strconv"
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

func TestSnapshotCancelDuringSyncKeepsTarget(t *testing.T) {
	dir := t.TempDir()
	target := filepath.Join(dir, "snapshot.json")
	if err := os.WriteFile(target, []byte("old"), 0o600); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(t.Context())
	defer cancel()
	original := syncSnapshot
	t.Cleanup(func() { syncSnapshot = original })
	syncSnapshot = func(f *os.File) error {
		cancel()
		return original(f)
	}
	if err := writeSnapshotBytesContext(ctx, target, []byte("new")); !errors.Is(err, context.Canceled) {
		t.Fatalf("期望取消，得到 %v", err)
	}
	if got, err := os.ReadFile(target); err != nil || string(got) != "old" {
		t.Fatalf("旧快照被修改：%q %v", got, err)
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

func assertSymlink(t *testing.T, link, want string) {
	t.Helper()
	fi, err := os.Lstat(link)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode()&os.ModeSymlink == 0 {
		t.Fatalf("%s 不再是符号链接：mode=%v", link, fi.Mode())
	}
	got, err := os.Readlink(link)
	if err != nil {
		t.Fatal(err)
	}
	if got != want {
		t.Fatalf("链接目标 %q，want %q", got, want)
	}
}

func TestWriteFollowsRelativeFileSymlink(t *testing.T) {
	root := t.TempDir()
	linkDir := filepath.Join(root, "links")
	dataDir := filepath.Join(root, "data")
	if err := os.Mkdir(linkDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(dataDir, 0o755); err != nil {
		t.Fatal(err)
	}
	target := filepath.Join(dataDir, "snap.json")
	old := []byte("OLD-SNAPSHOT\n")
	if err := os.WriteFile(target, old, 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(linkDir, "snap.json")
	rel := filepath.Join("..", "data", "snap.json")
	symlinkOrSkip(t, rel, link)
	if err := writeSnapshotBytes(link, []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	assertSymlink(t, link, rel)
	got, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, []byte("NEW-SNAPSHOT\n")) {
		t.Fatalf("目标未更新：%q", got)
	}
	via, err := os.ReadFile(link)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(via, got) {
		t.Fatalf("经链接读到 %q", via)
	}
	assertNoDriftxTemp(t, linkDir)
	assertNoDriftxTemp(t, dataDir)
}

func TestWriteFollowsSameDirRelativeSymlink(t *testing.T) {
	dir := t.TempDir()
	target := filepath.Join(dir, "target.json")
	if err := os.WriteFile(target, []byte("OLD-SNAPSHOT\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(dir, "link.json")
	symlinkOrSkip(t, "target.json", link)
	if err := writeSnapshotBytes(link, []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	assertSymlink(t, link, "target.json")
	got, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, []byte("NEW-SNAPSHOT\n")) {
		t.Fatalf("目标未更新：%q", got)
	}
	assertNoDriftxTemp(t, dir)
}

func TestWriteFollowsSymlinkChain(t *testing.T) {
	root := t.TempDir()
	dataDir := filepath.Join(root, "data")
	if err := os.Mkdir(dataDir, 0o755); err != nil {
		t.Fatal(err)
	}
	target := filepath.Join(dataDir, "snap.json")
	if err := os.WriteFile(target, []byte("OLD-SNAPSHOT\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	mid := filepath.Join(root, "mid.json")
	link := filepath.Join(root, "link.json")
	midRel := filepath.Join("data", "snap.json")
	symlinkOrSkip(t, midRel, mid)
	symlinkOrSkip(t, "mid.json", link)
	if err := writeSnapshotBytes(link, []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	assertSymlink(t, link, "mid.json")
	assertSymlink(t, mid, midRel)
	got, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, []byte("NEW-SNAPSHOT\n")) {
		t.Fatalf("链末端未更新：%q", got)
	}
	assertNoDriftxTemp(t, root)
	assertNoDriftxTemp(t, dataDir)
}

func TestWriteSymlinkDepthBoundary(t *testing.T) {
	dir := t.TempDir()
	target := filepath.Join(dir, "final.json")
	old := []byte("OLD-SNAPSHOT\n")
	if err := os.WriteFile(target, old, 0o644); err != nil {
		t.Fatal(err)
	}
	const extra = 1
	names := make([]string, maxSnapshotSymlinks+extra)
	for i := range names {
		names[i] = filepath.Join(dir, "l"+strconv.Itoa(i))
	}
	symlinkOrSkip(t, "final.json", names[len(names)-1])
	for i := len(names) - 2; i >= 0; i-- {
		symlinkOrSkip(t, filepath.Base(names[i+1]), names[i])
	}
	if err := writeSnapshotBytes(names[1], []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	got, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, []byte("NEW-SNAPSHOT\n")) {
		t.Fatalf("40 跳链应更新目标：%q", got)
	}
	if err := os.WriteFile(target, old, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := writeSnapshotBytes(names[0], []byte("TOO-DEEP\n")); err == nil || !strings.Contains(err.Error(), "符号链接层级过多") {
		t.Fatalf("41 跳应失败：%v", err)
	}
	got, err = os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, old) {
		t.Fatalf("超限后目标被改：%q", got)
	}
	assertSymlink(t, names[0], filepath.Base(names[1]))
	assertNoDriftxTemp(t, dir)
}

func TestWriteBrokenSymlinkKeepsLink(t *testing.T) {
	dir := t.TempDir()
	link := filepath.Join(dir, "link.json")
	symlinkOrSkip(t, "missing.json", link)
	e := WriteDocument(link, Capture(testProbe()))
	if e == nil || e.Code != CodeNotFound {
		t.Fatalf("%v", e)
	}
	assertSymlink(t, link, "missing.json")
	if _, err := os.Lstat(filepath.Join(dir, "missing.json")); !errors.Is(err, os.ErrNotExist) {
		t.Fatalf("断链不应创建目标：%v", err)
	}
	assertNoDriftxTemp(t, dir)
}

func TestWriteSymlinkLoopKeepsLinks(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.json")
	b := filepath.Join(dir, "b.json")
	symlinkOrSkip(t, "b.json", a)
	symlinkOrSkip(t, "a.json", b)
	e := WriteDocument(a, Capture(testProbe()))
	if e == nil || e.Code != CodeInvalidPath || !strings.Contains(e.Message, "符号链接环") {
		t.Fatalf("%v", e)
	}
	assertSymlink(t, a, "b.json")
	assertSymlink(t, b, "a.json")
	assertNoDriftxTemp(t, dir)
}

func TestWriteSymlinkToDirectoryRejected(t *testing.T) {
	root := t.TempDir()
	sub := filepath.Join(root, "sub")
	if err := os.Mkdir(sub, 0o755); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "dirlink")
	symlinkOrSkip(t, "sub", link)
	e := WriteDocument(link, Capture(testProbe()))
	if e == nil || e.Code != CodeNotAFile {
		t.Fatalf("%v", e)
	}
	if err := writeSnapshotBytes(link, []byte("must-not-land")); err == nil {
		t.Fatal("指向目录的链接应失败")
	}
	assertSymlink(t, link, "sub")
	fi, err := os.Stat(sub)
	if err != nil || !fi.IsDir() {
		t.Fatalf("目录应保留：%v", err)
	}
	entries, err := os.ReadDir(sub)
	if err != nil || len(entries) != 0 {
		t.Fatalf("目录应仍为空：%v %v", err, entries)
	}
	assertNoDriftxTemp(t, root)
}

func TestWriteFailureKeepsRelativeLinkAndTarget(t *testing.T) {
	root := t.TempDir()
	linkDir := filepath.Join(root, "links")
	dataDir := filepath.Join(root, "data")
	if err := os.Mkdir(linkDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(dataDir, 0o755); err != nil {
		t.Fatal(err)
	}
	target := filepath.Join(dataDir, "snap.json")
	old := []byte("KEEP-OLD-BYTES\n")
	if err := os.WriteFile(target, old, 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(linkDir, "snap.json")
	rel := filepath.Join("..", "data", "snap.json")
	symlinkOrSkip(t, rel, link)

	origReplace := replaceSnapshot
	replaceSnapshot = func(tmp, dest string) error {
		df, err := os.Lstat(dest)
		if err != nil {
			t.Errorf("替换目标：%v", err)
		} else if df.Mode()&os.ModeSymlink != 0 {
			t.Errorf("替换落在链接上：%s", dest)
		}
		tf, err := os.Lstat(target)
		if err != nil {
			t.Errorf("旧目标：%v", err)
		} else if df != nil && !os.SameFile(df, tf) {
			t.Errorf("替换目标 %s 不是旧文件 %s", dest, target)
		}
		if filepath.Clean(filepath.Dir(tmp)) != filepath.Clean(filepath.Dir(dest)) {
			t.Errorf("临时文件目录 %s，目标目录 %s", filepath.Dir(tmp), filepath.Dir(dest))
		}
		return errors.New("replace failed")
	}
	t.Cleanup(func() { replaceSnapshot = origReplace })

	e := WriteDocument(link, Capture(testProbe()))
	if e == nil {
		t.Fatal("替换失败应返回错误")
	}
	assertSymlink(t, link, rel)
	got, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, old) {
		t.Fatalf("旧目标被改：%q", got)
	}
	assertNoDriftxTemp(t, linkDir)
	assertNoDriftxTemp(t, dataDir)

	replaceSnapshot = origReplace
	origSync := syncSnapshot
	syncSnapshot = func(*os.File) error { return errors.New("sync failed") }
	t.Cleanup(func() { syncSnapshot = origSync })
	e = WriteDocument(link, Capture(testProbe()))
	if e == nil {
		t.Fatal("Sync 失败应返回错误")
	}
	assertSymlink(t, link, rel)
	got, err = os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, old) {
		t.Fatalf("Sync 失败后旧目标被改：%q", got)
	}
	assertNoDriftxTemp(t, linkDir)
	assertNoDriftxTemp(t, dataDir)
}

func symlinkOrSkip(t *testing.T, oldname, newname string) {
	t.Helper()
	err := os.Symlink(oldname, newname)
	if err == nil {
		return
	}
	if errors.Is(err, os.ErrPermission) || symlinkCreateDenied(err) {
		t.Skipf("无创建符号链接权限：%v", err)
	}
	t.Fatal(err)
}

func symlinkCreateDenied(err error) bool {
	msg := strings.ToLower(err.Error())
	return strings.Contains(msg, "privilege") ||
		strings.Contains(msg, "operation not permitted") ||
		strings.Contains(msg, "permission")
}

// TestWriteDotDotThroughIntermediateSymlink 锁住 s/../t.json：
// 先展开 s 再处理 ..，新内容在 real/t.json，字面 ./t.json 不得出现。
// Windows 的 Win32 打开会先按字面消掉链接目标里的 ..，因此 os.ReadFile(link)
// 在本平台可能找不到文件；读成功时内容必须是新快照。POSIX 的强制断言在 file_unix_test.go。
func TestWriteDotDotThroughIntermediateSymlink(t *testing.T) {
	root, link, realTarget, wrong, before := setupDotDotLink(t)
	newBytes := []byte("NEW-SNAPSHOT\n")
	if err := writeSnapshotBytes(link, newBytes); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Lstat(wrong); !errors.Is(err, os.ErrNotExist) {
		t.Fatalf("错误位置 ./t.json 被创建或覆盖：%v", err)
	}
	got, err := os.ReadFile(realTarget)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, newBytes) {
		t.Fatalf("real/t.json = %q", got)
	}
	via, err := os.ReadFile(link)
	if err == nil && !bytes.Equal(via, newBytes) {
		t.Fatalf("经链接读到 %q，want 新快照", via)
	}
	if err != nil && !errors.Is(err, os.ErrNotExist) {
		t.Fatal(err)
	}
	after, err := os.Readlink(link)
	if err != nil {
		t.Fatal(err)
	}
	if after != before {
		t.Fatalf("链接文本 %q，原来 %q", after, before)
	}
	assertNoDriftxTemp(t, root)
	assertNoDriftxTemp(t, filepath.Join(root, "real"))
}

func setupDotDotLink(t *testing.T) (root, link, realTarget, wrong, linkText string) {
	t.Helper()
	root = t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "real", "sub"), 0o755); err != nil {
		t.Fatal(err)
	}
	realTarget = filepath.Join(root, "real", "t.json")
	if err := os.WriteFile(realTarget, []byte("OLD-SNAPSHOT\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	wrong = filepath.Join(root, "t.json")
	symlinkOrSkip(t, "real/sub", filepath.Join(root, "s"))
	link = filepath.Join(root, "link.json")
	symlinkOrSkip(t, "s/../t.json", link)
	var err error
	linkText, err = os.Readlink(link)
	if err != nil {
		t.Fatal(err)
	}
	return root, link, realTarget, wrong, linkText
}
