//go:build unix

package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"testing"

	"github.com/xutils/xutils-go/internal/output"
)

// TestRun_Read0_NewlineInName 验证 NUL 记录里的换行与回车属于路径本身。
// Windows 文件名不能包含这些字符，故只用 unix 构建标签。
func TestRun_Read0_NewlineInName(t *testing.T) {
	dir := t.TempDir()
	nl := filepath.Join(dir, "a\nb")
	cr := filepath.Join(dir, "c\r")
	if err := os.WriteFile(nl, []byte("hi"), 0o644); err != nil {
		t.Fatalf("WriteFile newline: %v", err)
	}
	if err := os.WriteFile(cr, []byte("Z"), 0o644); err != nil {
		t.Fatalf("WriteFile cr: %v", err)
	}
	payload := nl + "\x00" + cr
	var env output.Envelope
	stdout, stderr, exit := runStdinRaw(t, payload, "--json", "--read0", "-")
	if exit != 0 {
		t.Fatalf("退出码 %d stderr %q stdout %s", exit, stderr, stdout)
	}
	if err := json.Unmarshal([]byte(stdout), &env); err != nil {
		t.Fatalf("JSON：%v\n%s", err, stdout)
	}
	if env.Result == nil || len(env.Result.Paths) != 2 {
		t.Fatalf("应是两条路径：%+v", env.Result)
	}
	if env.Result.Paths[0].Path != nl || env.Result.Paths[0].Bytes != 2 {
		t.Errorf("含换行的路径：path=%q bytes=%d", env.Result.Paths[0].Path, env.Result.Paths[0].Bytes)
	}
	if env.Result.Paths[1].Path != cr || env.Result.Paths[1].Bytes != 1 {
		t.Errorf("含回车的路径：path=%q bytes=%d", env.Result.Paths[1].Path, env.Result.Paths[1].Bytes)
	}
}
