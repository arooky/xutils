package cli

import (
	"encoding/json"
	"net"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

// TestExampleContract 覆盖 --help 五条示例（设计文档 §2.4 / conventions §6）。
// 计时不锁死毫秒。localhost / .invalid 是本机 I/O 夹具，不把公网当门禁。
func TestExampleContract(t *testing.T) {
	t.Run("example1_localhost", func(t *testing.T) {
		out, _, exit := runCLI("localhost")
		if exit != core.ExitOK {
			t.Fatalf("localhost 应 0，得到 %d out=%q", exit, out)
		}
		if !strings.Contains(out, "elapsed:") {
			t.Errorf("人类轨应含 elapsed：%q", out)
		}
		if !strings.Contains(out, "A:") && !strings.Contains(out, "AAAA:") {
			t.Errorf("应有 A 或 AAAA 分组：%q", out)
		}
		if !hasLoopbackLine(out) {
			t.Errorf("应含环回地址：%q", out)
		}
	})

	t.Run("example2_json", func(t *testing.T) {
		out, _, exit := runCLI("--json", "localhost")
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "dnsx" || env.Command != "dnsx" || env.Version != "0.2.0" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil || len(env.Result.Records) == 0 {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Name != "localhost" {
			t.Errorf("name=%q", env.Result.Name)
		}
	})

	t.Run("example3_type_a", func(t *testing.T) {
		out, _, exit := runCLI("--type", "A", "localhost")
		if exit == core.ExitNo {
			t.Skip("本机 localhost 无 A 记录")
		}
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q", exit, out)
		}
		if strings.Contains(out, "AAAA:") {
			t.Errorf("--type A 不应含 AAAA：%q", out)
		}
		if !strings.Contains(out, "A:") {
			t.Errorf("应有 A 分组：%q", out)
		}
	})

	t.Run("example4_nxdomain", func(t *testing.T) {
		_, _, exit := runCLI("no-such-host.invalid")
		if exit != core.ExitNotFound {
			t.Skipf("本机 DNS 未对 .invalid 返回 NXDOMAIN（得到 %d），注入用例仍锁死", exit)
		}
	})

	t.Run("example5_type_mx", func(t *testing.T) {
		out, _, exit := runCLI("--type", "MX", "localhost")
		switch exit {
		case core.ExitOK:
			if !strings.Contains(out, "MX:") {
				t.Errorf("有 MX 时应有分组：%q", out)
			}
			if strings.Contains(out, "A:") || strings.Contains(out, "AAAA:") {
				t.Errorf("--type MX 不应含 A/AAAA：%q", out)
			}
		case core.ExitNo, core.ExitNotFound:
			// 本机 localhost 无 MX 或被当成 NXDOMAIN；不把公网当门禁
		default:
			t.Skipf("本机 --type MX localhost 得到 %d，注入用例仍锁死", exit)
		}
	})
}

func hasLoopbackLine(out string) bool {
	for _, line := range strings.Split(out, "\n") {
		s := strings.TrimSpace(line)
		ip := net.ParseIP(s)
		if ip != nil && ip.IsLoopback() {
			return true
		}
	}
	return false
}
