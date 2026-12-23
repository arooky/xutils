package cli

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"strconv"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/output"
)

// 只改本测试进程的主线程名。真实 procfs 在原名后再加一个 LF。
func TestNameExactLinux(t *testing.T) {
	const comm = "/proc/self/comm"
	original, err := os.ReadFile(comm)
	if err != nil || !bytes.HasSuffix(original, []byte("\n")) {
		t.Fatalf("无法读取原名 %q %v", original, err)
	}
	t.Cleanup(func() {
		if err := os.WriteFile(comm, original[:len(original)-1], 0600); err != nil {
			t.Errorf("还原进程名 %v", err)
		}
	})
	base := fmt.Sprintf("wx%d", os.Getpid())
	for _, suffix := range []string{"\r", "\n", "\r\n", " ", "\t"} {
		target := base + suffix
		if err := os.WriteFile(comm, []byte(target), 0600); err != nil {
			t.Fatal(err)
		}
		machine, diag, rc := runCLI("--json", "--once", "name", target)
		var env output.Envelope
		if rc != 0 || diag != "" || json.Unmarshal([]byte(machine), &env) != nil ||
			!env.OK || env.Result == nil || env.Result.Target != target || !env.Result.Satisfied {
			t.Fatalf("精确匹配 %q 退出=%d stdout=%q stderr=%q", target, rc, machine, diag)
		}
		text, diag, rc := runCLI("--once", "name", target)
		if rc != 0 || strings.TrimSpace(diag) != "waitx: probe 1: alive" ||
			strings.Count(text, "\n") != 1 || !strings.Contains(text, strconv.Quote(target)) {
			t.Fatalf("进程名未按单行显示 %q %q", text, diag)
		}
		text, diag, rc = runCLI("--once", "name", base)
		if rc != 1 || text != "" || !strings.Contains(diag, "not found") {
			t.Fatalf("错误合并名称 %q 退出=%d stdout=%q stderr=%q", target, rc, text, diag)
		}
		machine, diag, rc = runCLI("--json", "--once", "--invert", "name", target, "--", "/bin/true")
		if rc != 1 || diag != "" || json.Unmarshal([]byte(machine), &env) != nil ||
			env.OK || env.Result == nil || env.Result.Satisfied || env.Result.Exec != nil || env.Result.Target != target {
			t.Fatalf("反向判定 %q 退出=%d stdout=%q stderr=%q", target, rc, machine, diag)
		}
	}
}
