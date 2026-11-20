//go:build !windows

package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestTopFiles_UnixNULControlPathsPreserveModel(t *testing.T) {
	root := t.TempDir()
	file := filepath.Join(root, "中文 空格\nTAB\tESC\x1b.txt")
	writeFileAbs(t, file, 41)
	// NUL 输入不得把记录内换行、TAB 等路径字符切开；顶层为文件同样提供榜单。
	env, stderr, code := runTopJSON(t, file+"\x00", "--top-files", "1", "--read0", "-")
	if code != 0 || stderr != "" || len(env.Result.Paths) != 1 || env.Result.Paths[0].Path != file || env.Result.Paths[0].TopFiles.Entries[0].Path != file {
		t.Fatalf("控制字符模型路径被修改：%+v stderr=%s code=%d", env, stderr, code)
	}
	var out, errb bytes.Buffer
	code = runWith([]string{"--top-files", "1", "--bytes", root}, &out, &errb, strings.NewReader(""), false, false)
	if code != 0 || strings.Count(out.String(), "\n") != 4 || strings.Contains(out.String(), "\x1b") || !strings.Contains(out.String(), "\\n") || !strings.Contains(out.String(), "\\t") {
		t.Fatalf("新增榜单路径破坏行结构：%q", out.String())
	}
}

func TestTopFiles_UnixPermissionEnvelope(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Fatal("本包权限验收必须普通用户")
	}
	root := t.TempDir()
	writeFileAbs(t, filepath.Join(root, "good"), 7)
	locked := filepath.Join(root, "locked")
	writeFileAbs(t, filepath.Join(locked, "big"), 700)
	if err := os.Chmod(locked, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(locked, 0o755) })
	env, stderr, code := runTopJSON(t, "", "--top-files", "2", "--jobs", "4", root)
	if code != 1 || env.OK || env.Error == nil || env.Error.Code != "partial_failure" || !strings.Contains(stderr, "警告") || env.Result == nil {
		t.Fatalf("权限部分失败契约错误：%+v code=%d stderr=%s", env, code, stderr)
	}
	r := env.Result.Paths[0]
	if r.Bytes != 7 || len(r.TopFiles.Entries) != 1 || r.TopFiles.Entries[0].Bytes != 7 || len(r.Errors) != 1 || r.Errors[0].Code != "permission_denied" {
		t.Fatalf("权限失败项入榜：%+v", r)
	}
	env, _, code = runTopJSON(t, "", "--top-files", "2", locked)
	if code != 5 || env.Result != nil || env.Error == nil || env.Error.Code != "permission_denied" {
		t.Fatalf("顶层无权限 fail-fast 变化：%+v %d", env, code)
	}
}
