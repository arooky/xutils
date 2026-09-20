package core

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

func TestParseToolsFileSkipsBlankAndHash(t *testing.T) {
	raw := []byte("\uFEFF# comment\r\n\r\n  git  \n\n# another\nrustc\r\n  \ncmake\n")
	got, e := ParseToolsFile(raw)
	if e != nil {
		t.Fatal(e)
	}
	want := []string{"git", "rustc", "cmake"}
	if len(got) != len(want) {
		t.Fatalf("got=%v want=%v", got, want)
	}
	for i := range want {
		if got[i] != want[i] {
			t.Fatalf("got=%v want=%v", got, want)
		}
	}
}

func TestParseToolsFileKeepsInlineHash(t *testing.T) {
	got, e := ParseToolsFile([]byte("git # not a comment\n"))
	if e != nil {
		t.Fatal(e)
	}
	if len(got) != 1 || got[0] != "git # not a comment" {
		t.Fatalf("%v", got)
	}
}

func TestParseToolsFileInvalidUTF8(t *testing.T) {
	_, e := ParseToolsFile([]byte{0xff, 0xfe, 'g', 'i', 't'})
	if e == nil || e.Code != CodeInvalidPath {
		t.Fatalf("%v", e)
	}
}

func TestParseToolsFileCROnly(t *testing.T) {
	got, e := ParseToolsFile([]byte("git\rrustc\r"))
	if e != nil {
		t.Fatal(e)
	}
	if len(got) != 2 || got[0] != "git" || got[1] != "rustc" {
		t.Fatalf("%v", got)
	}
}

func TestMergeToolNamesFrozenFirstDedup(t *testing.T) {
	got := MergeToolNames(ToolCatalog, []string{"git", "rustc", "git", "rustc", ""})
	if len(got) != len(ToolCatalog)+1 {
		t.Fatalf("len=%d", len(got))
	}
	if got[0] != "git" || got[len(ToolCatalog)] != "rustc" {
		t.Fatalf("%v", got)
	}
	onlyFrozen := MergeToolNames(ToolCatalog, nil)
	if len(onlyFrozen) != len(ToolCatalog) {
		t.Fatalf("nil extra=%d", len(onlyFrozen))
	}
}

func TestReadToolsFileIO(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "extra.txt")
	body := bytes.Join([][]byte{[]byte("# smoke\n"), []byte("git\n"), []byte("\n"), []byte("rustc\n")}, nil)
	if err := os.WriteFile(p, body, 0o644); err != nil {
		t.Fatal(err)
	}
	got, e := ReadToolsFile(p)
	if e != nil {
		t.Fatal(e)
	}
	if len(got) != 2 || got[0] != "git" || got[1] != "rustc" {
		t.Fatalf("%v", got)
	}

	_, e = ReadToolsFile(filepath.Join(dir, "missing.txt"))
	if e == nil || e.Code != CodeNotFound {
		t.Fatalf("missing: %v", e)
	}
	_, e = ReadToolsFile(dir)
	if e == nil || e.Code != CodeNotAFile {
		t.Fatalf("dir: %v", e)
	}
	_, e = ReadToolsFile("-")
	if e == nil || e.Code != CodeInvalidPath {
		t.Fatalf("dash: %v", e)
	}
}
