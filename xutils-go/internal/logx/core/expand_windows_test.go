//go:build windows

package core

import (
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

func TestExpandSkipsJunction(t *testing.T) {
	root := t.TempDir()
	realDir := filepath.Join(root, "real")
	if err := os.Mkdir(realDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(realDir, "hid.log"), []byte("INFO hid\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "top.log"), []byte("INFO top\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "jdir")
	cmd := exec.Command("cmd", "/c", "mklink", "/J", link, realDir)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Skipf("本机无法创建 junction：%v %s", err, out)
	}
	files, errObj := Expand([]string{root}, nil)
	if errObj != nil {
		t.Fatal(errObj)
	}
	for _, f := range files {
		if strings.Contains(slashSep(f), "/jdir/") {
			t.Fatalf("不应进入 junction：%v", files)
		}
	}
	sawTop := false
	for _, f := range files {
		if filepath.Base(f) == "top.log" {
			sawTop = true
		}
	}
	if !sawTop {
		t.Fatalf("应含 top.log：%v", files)
	}
}
