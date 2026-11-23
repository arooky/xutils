package cli

import (
	"os/exec"
	"path/filepath"
	"runtime"
	"testing"
)

func buildTaskHelper(t *testing.T) string {
	t.Helper()
	name := "taskhelper"
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	path := filepath.Join(t.TempDir(), name)
	cmd := exec.Command("go", "build", "-o", path, "./testdata/taskhelper")
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("构建任务自建helper：%v\n%s", err, out)
	}
	return path
}
