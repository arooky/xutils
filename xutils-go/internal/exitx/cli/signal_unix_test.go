//go:build unix

package cli

import (
	"bytes"
	"os/exec"
	"path/filepath"
	"runtime"
	"testing"
)

// TestRealRunnerUnixSignalExitCode 只记录 RealRunner 的原始返回值。
// 不调用 ExplainRun，不断言退出码 0 或位模式 0xFFFFFFFF，也不断言 128+signal。
func TestRealRunnerUnixSignalExitCode(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Windows 没有 Unix 信号终止")
	}
	dir := t.TempDir()
	bin := filepath.Join(dir, "signal-helper")
	cmd := exec.Command("go", "build", "-o", bin, "./internal/exitx/cli/testdata/signalhelper")
	cmd.Dir = moduleRoot(t)
	out, err := cmd.CombinedOutput()
	if err != nil {
		t.Fatalf("构建 signalhelper：%v\n%s", err, out)
	}
	var stdout, stderr bytes.Buffer
	code, startErr := (RealRunner{}).Run(bin, nil, nil, &stdout, &stderr)
	if startErr != nil {
		t.Fatalf("信号终止应是已启动后的 ExitError，而不是启动失败：%v stderr=%s", startErr, stderr.String())
	}
	if code != -1 {
		t.Fatalf("ExitCode()=%d，Go 在信号终止时的记录值是 -1；stdout=%q stderr=%q", code, stdout.String(), stderr.String())
	}
}
