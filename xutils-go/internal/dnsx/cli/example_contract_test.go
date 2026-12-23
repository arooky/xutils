package cli

import (
	"context"
	"encoding/json"
	"net"
	"strings"
	"sync"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

// TestExampleContract 覆盖 --help 二十条示例（设计文档 §2.4 / conventions §6）。
// 计时不锁死毫秒。localhost 的 A/AAAA 是确定的本机场景。
// .invalid、.test、MX、CNAME、PTR、SOA 与比较的系统侧用注入或 127.0.0.1 桩，不访问系统解析器。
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
		if env.Tool != "dnsx" || env.Command != "dnsx" || env.Version != "0.13.0" || !env.OK {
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
		_, _, exit := runInjected(func(_ context.Context, _, _ string) ([]net.IP, error) {
			return nil, &net.DNSError{Err: "no such host", Name: "no-such-host.invalid", IsNotFound: true}
		}, "no-such-host.invalid")
		if exit != core.ExitNotFound {
			t.Fatalf("注入 NXDOMAIN 应 4，得到 %d", exit)
		}
	})

	t.Run("example5_type_mx", func(t *testing.T) {
		out, _, exit := runInjectedLookups(core.Lookups{
			MX: func(context.Context, string) ([]*net.MX, error) {
				return []*net.MX{{Host: "mail.localhost.", Pref: 10}}, nil
			},
		}, "--type", "MX", "localhost")
		if exit != core.ExitOK {
			t.Fatalf("注入 MX 应 0，得到 %d out=%q", exit, out)
		}
		if !strings.Contains(out, "MX:") {
			t.Errorf("有 MX 时应有分组：%q", out)
		}
		if strings.Contains(out, "A:") || strings.Contains(out, "AAAA:") {
			t.Errorf("--type MX 不应含 A/AAAA：%q", out)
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

	t.Run("example10_cname_stub", func(t *testing.T) {
		addr := dnstest.Start(t)
		out, errb, exit := runCLI("--json", "--type", "A", "--server", addr, "--cname", "alias.dnsx-stub.test")
		if exit != core.ExitOK {
			t.Fatalf("--cname 桩应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.CNAME == nil || len(*env.Result.CNAME) != 1 {
			t.Fatalf("cname 字段：%+v", env.Result)
		}
		if (*env.Result.CNAME)[0] != "dnsx-stub.test." {
			t.Fatalf("cname=%v", *env.Result.CNAME)
		}
		if len(env.Result.Records) != 1 || env.Result.Records[0].Type != "A" || env.Result.Records[0].Value != "192.0.2.1" {
			t.Fatalf("records 仍是 A：%+v", env.Result.Records)
		}
		human, _, hexit := runCLI("--type", "A", "--server", addr, "--cname", "alias.dnsx-stub.test")
		if hexit != core.ExitOK {
			t.Fatalf("人类轨 --cname 应 0，得到 %d", hexit)
		}
		if !strings.Contains(human, "CNAME:\n  dnsx-stub.test.") || !strings.Contains(human, "A:\n  192.0.2.1") {
			t.Fatalf("人类轨应先链后 A：%q", human)
		}
		quiet, _, qexit := runCLI("-q", "--type", "A", "--server", addr, "--cname", "alias.dnsx-stub.test")
		if qexit != core.ExitOK || strings.TrimSpace(quiet) != "192.0.2.1" {
			t.Fatalf("-q 不得打印链：exit=%d out=%q", qexit, quiet)
		}
		omit, _, oexit := runCLI("--json", "--type", "A", "--server", addr, "alias.dnsx-stub.test")
		if oexit != core.ExitOK {
			t.Fatalf("未开 --cname 应 0，得到 %d", oexit)
		}
		var omitEnv output.Envelope
		if err := json.Unmarshal([]byte(omit), &omitEnv); err != nil {
			t.Fatal(err)
		}
		if omitEnv.Result == nil || omitEnv.Result.CNAME != nil {
			t.Fatalf("未开 flag 应省略 cname：%+v", omitEnv.Result)
		}
	})

	t.Run("example11_type_cname", func(t *testing.T) {
		out, _, exit := runInjectedLookups(core.Lookups{
			CNAME: func(context.Context, string) (string, error) {
				return "target.localhost.", nil
			},
		}, "--type", "CNAME", "localhost")
		if exit != core.ExitOK {
			t.Fatalf("注入 CNAME 应 0，得到 %d out=%q", exit, out)
		}
		if !strings.Contains(out, "CNAME:") {
			t.Errorf("有 CNAME 时应有分组：%q", out)
		}
		if strings.Contains(out, "A:") || strings.Contains(out, "AAAA:") {
			t.Errorf("--type CNAME 不应含 A/AAAA：%q", out)
		}

		addr := dnstest.Start(t)
		jout, errb, jexit := runCLI("--json", "--type", "CNAME", "--server", addr, "alias.dnsx-stub.test")
		if jexit != core.ExitOK {
			t.Fatalf("桩 --type CNAME 应 0，得到 %d out=%q err=%q", jexit, jout, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.CNAME != nil {
			t.Fatalf("--type CNAME 不得填 cname[]：%+v", env.Result)
		}
		if len(env.Result.Records) != 1 || env.Result.Records[0].Type != "CNAME" || env.Result.Records[0].Value != "dnsx-stub.test." {
			t.Fatalf("records=%+v", env.Result.Records)
		}
	})

	t.Run("example12_repeat_stub", func(t *testing.T) {
		addr := dnstest.Start(t)
		out, errb, exit := runCLI("--json", "--type", "A", "--server", addr, "--repeat", "2", "dnsx-stub.test")
		if exit != core.ExitOK {
			t.Fatalf("--repeat 2 桩应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.Match == nil || !*env.Result.Match {
			t.Fatalf("envelope=%+v", env)
		}
		if len(env.Result.Attempts) != 2 {
			t.Fatalf("attempts 长度：%d", len(env.Result.Attempts))
		}
		if env.Result.Attempts[0].Records[0].Value != "192.0.2.1" || env.Result.Attempts[1].Records[0].Value != "192.0.2.1" {
			t.Fatalf("attempts=%+v", env.Result.Attempts)
		}
		human, _, hexit := runCLI("--type", "A", "--server", addr, "--repeat", "2", "dnsx-stub.test")
		if hexit != core.ExitOK {
			t.Fatalf("人类轨 --repeat 应 0，得到 %d", hexit)
		}
		if !strings.Contains(human, "attempt 1: completed") || !strings.Contains(human, "attempt 2: completed") ||
			!strings.Contains(human, "completed: 2/2") || !strings.Contains(human, "match: true") {
			t.Fatalf("人类轨应分组 attempts：%q", human)
		}
		quiet, _, qexit := runCLI("-q", "--type", "A", "--server", addr, "--repeat", "2", "dnsx-stub.test")
		if qexit != core.ExitOK || strings.TrimSpace(quiet) != "true" {
			t.Fatalf("-q 应为 true：exit=%d out=%q", qexit, quiet)
		}
		omit, _, oexit := runCLI("--json", "--type", "A", "--server", addr, "dnsx-stub.test")
		if oexit != core.ExitOK {
			t.Fatalf("未开 --repeat 应 0，得到 %d", oexit)
		}
		var omitEnv output.Envelope
		if err := json.Unmarshal([]byte(omit), &omitEnv); err != nil {
			t.Fatal(err)
		}
		if omitEnv.Result == nil || omitEnv.Result.Attempts != nil || omitEnv.Result.RepeatSummary != nil || omitEnv.Result.Match != nil {
			t.Fatalf("未开 flag 应省略 attempts/match：%+v", omitEnv.Result)
		}
	})

	t.Run("example13_bad_repeat", func(t *testing.T) {
		out, _, exit := runCLI("--json", "--repeat", "1", "localhost")
		if exit != core.ExitInvalidInput {
			t.Fatalf("非法 --repeat 应 3，得到 %d out=%q", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Error == nil || env.Error.Code != core.CodeInvalidInput || env.Result != nil {
			t.Fatalf("envelope=%+v", env)
		}
	})

	t.Run("example14_ttl_stub", func(t *testing.T) {
		addr := dnstest.Start(t)
		out, errb, exit := runCLI("--json", "--type", "A", "--server", addr, "--ttl", "dnsx-stub.test")
		if exit != core.ExitOK {
			t.Fatalf("--ttl 桩应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, `"ttl"`) {
			t.Fatalf("开 --ttl 原始 JSON 应含 ttl：%s", out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || len(env.Result.Records) != 1 {
			t.Fatalf("envelope=%+v", env)
		}
		rec := env.Result.Records[0]
		if rec.Value != "192.0.2.1" || rec.TTL == nil || *rec.TTL != dnstest.StubTTL {
			t.Fatalf("records[].ttl：%+v", rec)
		}
		human, _, hexit := runCLI("--type", "A", "--server", addr, "--ttl", "dnsx-stub.test")
		if hexit != core.ExitOK {
			t.Fatalf("人类轨 --ttl 应 0，得到 %d", hexit)
		}
		if !strings.Contains(human, "192.0.2.1 ttl=300") {
			t.Fatalf("人类轨应在 value 旁 ttl=：%q", human)
		}
		quiet, _, qexit := runCLI("-q", "--type", "A", "--server", addr, "--ttl", "dnsx-stub.test")
		if qexit != core.ExitOK || strings.TrimSpace(quiet) != "192.0.2.1" {
			t.Fatalf("-q 不得打印 ttl=：exit=%d out=%q", qexit, quiet)
		}
		omit, _, oexit := runCLI("--json", "--type", "A", "--server", addr, "dnsx-stub.test")
		if oexit != core.ExitOK {
			t.Fatalf("未开 --ttl 应 0，得到 %d", oexit)
		}
		if strings.Contains(omit, `"ttl"`) {
			t.Fatalf("未开 flag 不得出现 ttl：%s", omit)
		}
	})

	t.Run("example15_ttl_without_server", func(t *testing.T) {
		out, _, exit := runCLI("--json", "--ttl", "localhost")
		if exit != core.ExitUsage {
			t.Fatalf("无 --server 却 --ttl 应 2，得到 %d out=%q", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError || env.Result != nil {
			t.Fatalf("envelope=%+v", env)
		}
	})

	t.Run("example16_type_ptr", func(t *testing.T) {
		out, _, exit := runInjectedLookups(core.Lookups{
			Addr: func(context.Context, string) ([]string, error) {
				return []string{"localhost"}, nil
			},
		}, "--type", "PTR", "127.0.0.1")
		if exit != core.ExitOK {
			t.Fatalf("注入 PTR 应 0，得到 %d out=%q", exit, out)
		}
		if !strings.Contains(out, "PTR:") {
			t.Errorf("有 PTR 时应有分组：%q", out)
		}
		if strings.Contains(out, "A:") || strings.Contains(out, "AAAA:") {
			t.Errorf("--type PTR 不应含 A/AAAA：%q", out)
		}
		addr := dnstest.Start(t)
		jout, errb, jexit := runCLI("--json", "--type", "PTR", "--server", addr, "127.0.0.1")
		if jexit != core.ExitOK {
			t.Fatalf("桩 --type PTR 应 0，得到 %d out=%q err=%q", jexit, jout, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.Name != "127.0.0.1" {
			t.Fatalf("envelope=%+v", env)
		}
		if len(env.Result.Records) != 1 || env.Result.Records[0].Type != "PTR" || env.Result.Records[0].Value != dnstest.PtrIPv4Target {
			t.Fatalf("records=%+v", env.Result.Records)
		}
		arpaOut, _, aexit := runCLI("--json", "--type", "PTR", "--server", addr, "1.0.0.127.in-addr.arpa")
		if aexit != core.ExitOK {
			t.Fatalf("桩 arpa PTR 应 0，得到 %d", aexit)
		}
		var arpaEnv output.Envelope
		if err := json.Unmarshal([]byte(arpaOut), &arpaEnv); err != nil {
			t.Fatal(err)
		}
		if arpaEnv.Result == nil || arpaEnv.Result.Name != "1.0.0.127.in-addr.arpa" || len(arpaEnv.Result.Records) != 1 || arpaEnv.Result.Records[0].Value != dnstest.PtrIPv4Target {
			t.Fatalf("arpa envelope=%+v", arpaEnv.Result)
		}
		literal, _, lexit := runInjected(func(_ context.Context, _, _ string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		}, "--json", "127.0.0.1")
		if lexit != core.ExitOK {
			t.Fatalf("注入的 IP 字面量应 0，得到 %d", lexit)
		}
		var litEnv output.Envelope
		if err := json.Unmarshal([]byte(literal), &litEnv); err != nil {
			t.Fatal(err)
		}
		if litEnv.Result != nil {
			for _, rec := range litEnv.Result.Records {
				if rec.Type == "PTR" {
					t.Fatalf("默认 A/AAAA 不得自动 PTR：%+v", litEnv.Result.Records)
				}
			}
		}
	})

	t.Run("example17_type_soa", func(t *testing.T) {
		out, _, exit := runInjectedLookups(core.Lookups{
			SOA: func(context.Context, string) ([]core.SOAData, error) {
				return []core.SOAData{{
					MName: "ns.localhost.", RName: "hostmaster.localhost.",
					Serial: 1, Refresh: 2, Retry: 3, Expire: 4, Minimum: 5,
				}}, nil
			},
		}, "--type", "SOA", "localhost")
		if exit != core.ExitOK {
			t.Fatalf("注入 SOA 应 0，得到 %d out=%q", exit, out)
		}
		if !strings.Contains(out, "SOA:") {
			t.Errorf("有 SOA 时应有分组：%q", out)
		}
		if hasRecordGroup(out, "A") || hasRecordGroup(out, "AAAA") {
			t.Errorf("--type SOA 不应含 A/AAAA：%q", out)
		}
		addr := dnstest.Start(t)
		jout, errb, jexit := runCLI("--json", "--type", "SOA", "--server", addr, "dnsx-stub.test")
		if jexit != core.ExitOK {
			t.Fatalf("桩 --type SOA 应 0，得到 %d out=%q err=%q", jexit, jout, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.Name != "dnsx-stub.test" {
			t.Fatalf("envelope=%+v", env)
		}
		if len(env.Result.Records) != 1 {
			t.Fatalf("records=%+v", env.Result.Records)
		}
		rec := env.Result.Records[0]
		if rec.Type != "SOA" || rec.Value != dnstest.StubSOAValue {
			t.Fatalf("SOA value：%+v", rec)
		}
		if rec.MName != dnstest.StubSOAMname || rec.RName != dnstest.StubSOARname {
			t.Fatalf("SOA 名字：%+v", rec)
		}
		if rec.Serial == nil || *rec.Serial != dnstest.StubSOASerial || rec.Refresh == nil || *rec.Refresh != dnstest.StubSOARefresh {
			t.Fatalf("SOA serial/refresh：%+v", rec)
		}
		if rec.Retry == nil || *rec.Retry != dnstest.StubSOARetry || rec.Expire == nil || *rec.Expire != dnstest.StubSOAExpire || rec.Minimum == nil || *rec.Minimum != dnstest.StubSOAMinimum {
			t.Fatalf("SOA retry/expire/minimum：%+v", rec)
		}
		if rec.TTL != nil {
			t.Fatalf("未开 --ttl 不得有 ttl：%+v", rec)
		}
		human, _, hexit := runCLI("--type", "SOA", "--server", addr, "dnsx-stub.test")
		if hexit != core.ExitOK {
			t.Fatalf("人类轨 SOA 应 0，得到 %d", hexit)
		}
		if !strings.Contains(human, "SOA:\n  "+dnstest.StubSOAValue) {
			t.Fatalf("人类轨应一行权威 RDATA：%q", human)
		}
		quiet, _, qexit := runCLI("-q", "--type", "SOA", "--server", addr, "dnsx-stub.test")
		if qexit != core.ExitOK || strings.TrimSpace(quiet) != dnstest.StubSOAValue {
			t.Fatalf("-q 只打 value：exit=%d out=%q", qexit, quiet)
		}
		ttlOut, _, texit := runCLI("--json", "--type", "SOA", "--server", addr, "--ttl", "dnsx-stub.test")
		if texit != core.ExitOK {
			t.Fatalf("桩 SOA --ttl 应 0，得到 %d", texit)
		}
		if !strings.Contains(ttlOut, `"ttl"`) {
			t.Fatalf("开 --ttl 原始 JSON 应含 ttl：%s", ttlOut)
		}
		var ttlEnv output.Envelope
		if err := json.Unmarshal([]byte(ttlOut), &ttlEnv); err != nil {
			t.Fatal(err)
		}
		if ttlEnv.Result == nil || len(ttlEnv.Result.Records) != 1 || ttlEnv.Result.Records[0].TTL == nil || *ttlEnv.Result.Records[0].TTL != dnstest.StubTTL {
			t.Fatalf("SOA ttl：%+v", ttlEnv.Result)
		}
	})

	t.Run("example18_stdin_batch", func(t *testing.T) {
		var hosts []string
		lookups := core.Lookups{IP: func(_ context.Context, network, host string) ([]net.IP, error) {
			if network != "ip4" {
				t.Fatalf("network=%s", network)
			}
			hosts = append(hosts, host)
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		}}
		out, errb, exit := runBatchCLI(strings.NewReader("localhost\nlocalhost\n"), nil, lookups, "--type", "A", "-")
		if exit != core.ExitOK {
			t.Fatalf("exit=%d err=%q out=%q", exit, errb, out)
		}
		if strings.Join(hosts, ",") != "localhost,localhost" {
			t.Fatalf("hosts=%v", hosts)
		}
		if !strings.Contains(out, "localhost\nA:\n") || !strings.Contains(out, "\n\nlocalhost\n") {
			t.Fatalf("应按名字分块：%q", out)
		}
	})

	t.Run("example19_repeat_mutex", func(t *testing.T) {
		cr := &countReader{r: strings.NewReader("localhost\n")}
		_, errb, exit := runBatchCLI(cr, nil, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
			t.Fatal("互斥时不得查询")
			return nil, nil
		}}, "--repeat", "2", "-")
		if exit != core.ExitUsage {
			t.Fatalf("exit=%d err=%q", exit, errb)
		}
		if cr.n != 0 {
			t.Fatalf("不得读取 stdin，读了 %d 次", cr.n)
		}
		if !strings.Contains(errb, "stdin 批量") {
			t.Fatalf("stderr=%q", errb)
		}
	})

	t.Run("example20_jobs", func(t *testing.T) {
		var hosts []string
		var mu sync.Mutex
		lookups := core.Lookups{IP: func(_ context.Context, _, host string) ([]net.IP, error) {
			mu.Lock()
			hosts = append(hosts, host)
			mu.Unlock()
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		}}
		out, errb, exit := runBatchCLI(strings.NewReader("localhost\nlocalhost\n"), nil, lookups, "--jobs", "4", "--type", "A", "-")
		if exit != core.ExitOK {
			t.Fatalf("exit=%d err=%q out=%q", exit, errb, out)
		}
		if strings.Join(hosts, ",") != "localhost,localhost" {
			t.Fatalf("hosts=%v", hosts)
		}
		if !strings.Contains(out, "localhost\nA:\n") || !strings.Contains(out, "\n\nlocalhost\n") {
			t.Fatalf("应按输入顺序分块：%q", out)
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

func hasRecordGroup(out, name string) bool {
	want := name + ":"
	for _, line := range strings.Split(out, "\n") {
		if strings.TrimSpace(line) == want {
			return true
		}
	}
	return false
}
