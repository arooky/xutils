package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/core"
	"github.com/xutils/xutils-go/internal/waitx/output"
)

// TestExampleContract 覆盖 --help 十八条示例（设计文档 §2.4 / conventions §6）。
// 计时不锁死毫秒。
func TestExampleContract(t *testing.T) {
	t.Run("example1_once_file_dot", func(t *testing.T) {
		out, _, exit := runCLI("--once", "file", ".")
		if exit != 0 {
			t.Fatalf("退出码 = %d，期望 0", exit)
		}
		line := strings.TrimRight(out, "\n")
		if !strings.HasPrefix(line, "file  .  ready  ") {
			t.Errorf("人类轨：%q", out)
		}
	})

	t.Run("example2_wait_file_ready", func(t *testing.T) {
		dir := t.TempDir()
		p := filepath.Join(dir, "ready.txt")
		if err := os.WriteFile(p, []byte("ok"), 0o644); err != nil {
			t.Fatal(err)
		}
		out, _, exit := runCLI("--timeout", "30s", "file", p)
		if exit != 0 {
			t.Fatalf("文件已存在应立即 0，得到 %d", exit)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("example3_once_tcp_closed", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "tcp", "127.0.0.1:1")
		if exit != core.ExitNotReady {
			t.Fatalf("关闭端口 --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example4_json_once_file", func(t *testing.T) {
		out, _, exit := runCLI("--json", "--once", "file", ".")
		if exit != 0 {
			t.Fatalf("退出码 = %d", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "waitx" || env.Command != "waitx" || env.Version != "0.11.2" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Kind != "file" || env.Result.Target != "." || !env.Result.Satisfied || !env.Result.Once {
			t.Errorf("result=%+v", env.Result)
		}
		if env.Result.Attempts != 1 || env.Result.ElapsedMs < 0 {
			t.Errorf("attempts/elapsed：%+v", env.Result)
		}
		if env.Result.Exec != nil {
			t.Errorf("无 -- 不应有 exec：%+v", env.Result.Exec)
		}
		if env.Result.Invert {
			t.Errorf("缺省 invert 应为 false：%+v", env.Result)
		}
	})

	t.Run("example5_once_file_hostname", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "file", ".", "--", "hostname")
		if exit != 0 {
			t.Fatalf("退出码 = %d stderr=%q stdout=%q", exit, errb, out)
		}
		if strings.Contains(out, "ready") {
			t.Errorf("有 -- 时 stdout 不应含 ready 行：%q", out)
		}
		if strings.TrimSpace(out) == "" {
			t.Errorf("hostname 应写 stdout：%q", out)
		}
	})

	t.Run("example6_invert_once_missing_file", func(t *testing.T) {
		p := filepath.Join(t.TempDir(), "gone.txt")
		out, _, exit := runCLI("--invert", "--once", "file", p)
		if exit != 0 {
			t.Fatalf("文件不存在 --invert 应 0，得到 %d", exit)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("example7_invert_once_file_dot", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "file", ".")
		if exit != core.ExitNotReady {
			t.Fatalf("目录存在 --invert 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example8_once_missing_pid", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "pid", "999999")
		if exit != 0 {
			t.Fatalf("不存在 pid --once 应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("example9_once_self_pid", func(t *testing.T) {
		self := strconv.Itoa(os.Getpid())
		out, errb, exit := runCLI("--once", "pid", self)
		if exit != core.ExitNotReady {
			t.Fatalf("自身 pid --once 应 1（不是 124），得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") || !strings.Contains(errb, "alive") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example10_once_method_head_closed", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "--method", "HEAD", "http", "http://127.0.0.1:1/")
		if exit != core.ExitNotReady {
			t.Fatalf("关闭端口 HEAD --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example11_once_header_closed", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "--header", "X-Waitx:1", "http", "http://127.0.0.1:1/")
		if exit != core.ExitNotReady {
			t.Fatalf("关闭端口 --header --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example12_once_unix_missing", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "unix", "./no-such-waitx.sock")
		if !core.AFUNIXSupported() {
			if exit != core.ExitInvalidInput {
				t.Fatalf("无 AF_UNIX 应 3，得到 %d out=%q err=%q", exit, out, errb)
			}
			if !strings.Contains(errb, "AF_UNIX") {
				t.Errorf("stderr=%q", errb)
			}
			return
		}
		if exit != core.ExitNotReady {
			t.Fatalf("缺失 unix --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example13_once_missing_name", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "name", "no-such-waitx-proc-xyz")
		if exit != core.ExitNotReady {
			t.Fatalf("不存在进程名 --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") || !strings.Contains(errb, "not found") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example14_invert_once_missing_name", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "name", "no-such-waitx-proc-xyz")
		if exit != 0 {
			t.Fatalf("零匹配 --invert --once 应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("example15_once_udp_closed_hostport", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "--timeout", "2s", "udp", "127.0.0.1:1")
		if exit != core.ExitNotReady {
			t.Fatalf("关闭 UDP --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example16_once_udp_closed_host_port", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "--timeout", "2s", "udp", "127.0.0.1", "1")
		if exit != core.ExitNotReady {
			t.Fatalf("双参数关闭 UDP --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("example17_invert_once_udp_closed", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "--timeout", "2s", "udp", "127.0.0.1:1")
		if exit != 0 {
			t.Fatalf("关闭 UDP --invert --once 应 0，得到 %d out=%q err=%q", exit, errb, out)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("example18_once_user_basic_closed", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "--user", "waitx:secret", "http", "http://127.0.0.1:1/")
		if exit != core.ExitNotReady {
			t.Fatalf("关闭端口 --user --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "not ready") {
			t.Errorf("stderr=%q", errb)
		}
		if strings.Contains(out, "secret") || strings.Contains(errb, "secret") {
			t.Errorf("不得打印明文密码 out=%q err=%q", out, errb)
		}
	})
}
