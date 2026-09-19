package cli

import (
	"context"
	"encoding/json"
	"net"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

// TestExampleContract 覆盖 --help 九条示例（设计文档 §2.4 / conventions §6）。
// 计时不锁死毫秒。localhost / .invalid 是本机 I/O 夹具；--server / --compare-system 成功路径用自建桩或注入。不把公网当门禁。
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
		if env.Tool != "dnsx" || env.Command != "dnsx" || env.Version != "0.4.0" || !env.OK {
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

	t.Run("example6_server_stub", func(t *testing.T) {
		addr := dnstest.Start(t)
		out, errb, exit := runCLI("--json", "--type", "A", "--server", addr, "dnsx-stub.test")
		if exit != core.ExitOK {
			t.Fatalf("--server 桩应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.Server != addr {
			t.Fatalf("server 字段：%+v", env)
		}
		if len(env.Result.Records) != 1 || env.Result.Records[0].Value != "192.0.2.1" {
			t.Fatalf("records=%+v", env.Result.Records)
		}
	})

	t.Run("example7_bad_server", func(t *testing.T) {
		out, _, exit := runCLI("--json", "--server", "bad server", "localhost")
		if exit != core.ExitInvalidInput {
			t.Fatalf("非法 --server 应 3，得到 %d out=%q", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Error == nil || env.Error.Code != core.CodeInvalidInput || env.Result != nil {
			t.Fatalf("envelope=%+v", env)
		}
	})

	t.Run("example8_compare_stub", func(t *testing.T) {
		addr := dnstest.Start(t)
		out, errb, exit := runInjectedLookups(core.Lookups{
			IP: func(_ context.Context, _, _ string) ([]net.IP, error) {
				return []net.IP{net.ParseIP("192.0.2.1")}, nil
			},
		}, "--json", "--type", "A", "--server", addr, "--compare-system", "dnsx-stub.test")
		if exit != core.ExitOK {
			t.Fatalf("比较相同应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.Match == nil || !*env.Result.Match {
			t.Fatalf("envelope=%+v", env)
		}
		if env.Result.System == nil || len(*env.Result.System) != 1 {
			t.Fatalf("system=%+v", env.Result.System)
		}
	})

	t.Run("example9_compare_without_server", func(t *testing.T) {
		out, _, exit := runCLI("--json", "--compare-system", "localhost")
		if exit != core.ExitUsage {
			t.Fatalf("无 --server 比较应 2，得到 %d out=%q", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError || env.Result != nil {
			t.Fatalf("envelope=%+v", env)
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
