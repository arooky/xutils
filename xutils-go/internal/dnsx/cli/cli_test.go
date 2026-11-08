package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"net"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = Run(args, &out, &errb, false)
	return out.String(), errb.String(), exit
}

func runInjected(lookup core.LookupFunc, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = run(args, &out, &errb, nil, false, core.Lookups{IP: lookup}, nil)
	return out.String(), errb.String(), exit
}

func runInjectedLookups(lookups core.Lookups, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = run(args, &out, &errb, nil, false, lookups, nil)
	return out.String(), errb.String(), exit
}

func TestHelpAndVersion(t *testing.T) {
	out, _, exit := runCLI("--help")
	if exit != 0 {
		t.Fatalf("help exit=%d", exit)
	}
	for _, s := range []string{
		"dnsx localhost",
		"dnsx --json localhost",
		"dnsx --type A localhost",
		"dnsx no-such-host.invalid",
		"dnsx --type MX localhost",
		"dnsx --server 127.0.0.1 localhost",
		`dnsx --server "bad server" localhost`,
		"dnsx --server 127.0.0.1 --compare-system localhost",
		"dnsx --compare-system localhost",
		"dnsx --server 127.0.0.1 --cname localhost",
		"dnsx --type CNAME localhost",
		"dnsx --server 127.0.0.1 --repeat 2 localhost",
		"dnsx --repeat 1 localhost",
		"dnsx --server 127.0.0.1 --ttl localhost",
		"dnsx --ttl localhost",
		"dnsx --type PTR 127.0.0.1",
		"dnsx --type SOA localhost",
		"dnsx --type A -",
		"dnsx --repeat 2 -",
		"dnsx --jobs 4 --type A -",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少示例 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "dnsx 0.11.0" {
		t.Fatalf("version out=%q err=%q exit=%d", out, errb, exit)
	}
}

func TestUsageErrors(t *testing.T) {
	cases := []struct {
		name string
		args []string
		code int
		errc string
	}{
		{"missing args", []string{}, core.ExitUsage, core.CodeUsageError},
		{"extra args", []string{"localhost", "extra"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--nope", "localhost"}, core.ExitUsage, core.CodeUsageError},
		{"zero timeout", []string{"--timeout", "0s", "localhost"}, core.ExitUsage, core.CodeUsageError},
		{"neg timeout", []string{"--timeout", "-1s", "localhost"}, core.ExitUsage, core.CodeUsageError},
		{"bad duration", []string{"--timeout", "xyz", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad type", []string{"--type", "ANY", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"mixed type", []string{"--type", "A,MX", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"mixed cname", []string{"--type", "A,CNAME", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"mixed ptr", []string{"--type", "A,PTR", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"mixed soa", []string{"--type", "A,SOA", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"soa with mx", []string{"--type", "MX,SOA", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"url name", []string{"http://example.com"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"space name", []string{"foo bar"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad server", []string{"--server", "bad server", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"empty server", []string{"--server=", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"url server", []string{"--server", "udp://127.0.0.1", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad port", []string{"--server", "127.0.0.1:0", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"compare without server", []string{"--compare-system", "localhost"}, core.ExitUsage, core.CodeUsageError},
		{"ttl without server", []string{"--ttl", "localhost"}, core.ExitUsage, core.CodeUsageError},
		{"repeat with compare", []string{"--server", "127.0.0.1", "--compare-system", "--repeat", "2", "localhost"}, core.ExitUsage, core.CodeUsageError},
		{"repeat one", []string{"--repeat", "1", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"repeat zero", []string{"--repeat", "0", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"repeat neg", []string{"--repeat", "-2", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"repeat abc", []string{"--repeat", "abc", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			args := append([]string{"--json"}, c.args...)
			out, _, exit := runCLI(args...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d out=%s", exit, c.code, out)
			}
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatalf("json: %v %s", err, out)
			}
			if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.errc {
				t.Fatalf("envelope=%+v", env)
			}
		})
	}
}

func TestQuietIPsOnly(t *testing.T) {
	out, errb, exit := runInjected(func(_ context.Context, _, _ string) ([]net.IP, error) {
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}, "-q", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "127.0.0.1" {
		t.Errorf("quiet stdout=%q", out)
	}
	if strings.Contains(errb, "dnsx: lookup") {
		t.Errorf("quiet 不应有查找进度：%q", errb)
	}
}

func TestJSONSuccessInjected(t *testing.T) {
	out, _, exit := runInjected(func(_ context.Context, network, host string) ([]net.IP, error) {
		if network != "ip" || host != "localhost" {
			t.Fatalf("lookup %s %s", network, host)
		}
		return []net.IP{net.ParseIP("127.0.0.1"), net.ParseIP("::1")}, nil
	}, "--json", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Error != nil || env.Result == nil || len(env.Result.Records) != 2 {
		t.Fatalf("%+v", env)
	}
	if env.Tool != "dnsx" || env.Command != "dnsx" || env.Version != "0.11.0" {
		t.Fatalf("header=%+v", env)
	}
}

func TestJSONNXDOMAINInjected(t *testing.T) {
	out, _, exit := runInjected(func(_ context.Context, _, _ string) ([]net.IP, error) {
		return nil, &net.DNSError{Err: "no such host", Name: "no-such-host.invalid", IsNotFound: true}
	}, "--json", "no-such-host.invalid")
	if exit != core.ExitNotFound {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeNotFound || env.Result == nil {
		t.Fatalf("%+v", env)
	}
}

func TestJSONTimeoutInjected(t *testing.T) {
	out, _, exit := runInjected(func(ctx context.Context, _, _ string) ([]net.IP, error) {
		<-ctx.Done()
		return nil, ctx.Err()
	}, "--json", "--timeout", "50ms", "slow.example")
	if exit != core.ExitTimeout {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeTimeout {
		t.Fatalf("%+v", env)
	}
}

func TestJSONMXInjected(t *testing.T) {
	out, _, exit := runInjectedLookups(core.Lookups{
		MX: func(context.Context, string) ([]*net.MX, error) {
			return []*net.MX{{Host: "mail.localhost", Pref: 10}}, nil
		},
	}, "--json", "--type", "MX", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || len(env.Result.Records) != 1 {
		t.Fatalf("%+v", env)
	}
	if env.Result.Types[0] != "MX" || env.Result.Records[0].Value != "10 mail.localhost" {
		t.Fatalf("mx record=%+v", env.Result)
	}
}

func TestJSONTXTInjected(t *testing.T) {
	out, _, exit := runInjectedLookups(core.Lookups{
		TXT: func(context.Context, string) ([]string, error) {
			return []string{"v=spf1 -all"}, nil
		},
	}, "--json", "--type", "txt", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.Records[0].Type != "TXT" || env.Result.Records[0].Value != "v=spf1 -all" {
		t.Fatalf("%+v", env.Result)
	}
}

func TestJSONNSInjected(t *testing.T) {
	out, _, exit := runInjectedLookups(core.Lookups{
		NS: func(context.Context, string) ([]*net.NS, error) {
			return []*net.NS{{Host: "ns.localhost"}}, nil
		},
	}, "--json", "--type", "NS", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.Records[0].Type != "NS" || env.Result.Records[0].Value != "ns.localhost" {
		t.Fatalf("%+v", env.Result)
	}
}

func TestCompareJSONMatchAndMismatch(t *testing.T) {
	addr := dnstest.Start(t)

	out, errb, exit := runInjectedLookups(core.Lookups{
		IP: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		},
	}, "--json", "--type", "A", "--server", addr, "--compare-system", "dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("match 应 0：exit=%d out=%s err=%s", exit, out, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Error != nil || env.Result == nil || env.Result.Match == nil || !*env.Result.Match {
		t.Fatalf("%+v", env)
	}
	if env.Version != "0.11.0" || env.Result.Server != addr {
		t.Fatalf("header/server=%+v", env)
	}

	out, _, exit = runInjectedLookups(core.Lookups{
		IP: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
	}, "--json", "--type", "A", "--server", addr, "--compare-system", "dnsx-stub.test")
	if exit != core.ExitNo {
		t.Fatalf("mismatch 应 1：exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeMismatch || env.Result == nil || env.Result.Match == nil || *env.Result.Match {
		t.Fatalf("mismatch envelope=%+v", env)
	}
}

func TestCompareQuiet(t *testing.T) {
	addr := dnstest.Start(t)
	out, _, exit := runInjectedLookups(core.Lookups{
		IP: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		},
	}, "-q", "--type", "A", "--server", addr, "--compare-system", "dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if strings.TrimSpace(out) != "true" {
		t.Errorf("quiet match=%q", out)
	}

	out, _, exit = runInjectedLookups(core.Lookups{
		IP: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
	}, "-q", "--type", "A", "--server", addr, "--compare-system", "dnsx-stub.test")
	if exit != core.ExitNo {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if strings.TrimSpace(out) != "false" {
		t.Errorf("quiet mismatch=%q", out)
	}
}

func TestCompareHumanSides(t *testing.T) {
	addr := dnstest.Start(t)
	out, _, exit := runInjectedLookups(core.Lookups{
		IP: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
	}, "--type", "A", "--server", addr, "--compare-system", "dnsx-stub.test")
	if exit != core.ExitNo {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if !strings.Contains(out, "system:") || !strings.Contains(out, "server:") || !strings.Contains(out, "match: false") {
		t.Errorf("人类轨应写清两侧：%q", out)
	}
	if !strings.Contains(out, "127.0.0.1") || !strings.Contains(out, "192.0.2.1") {
		t.Errorf("应含两侧地址：%q", out)
	}
}

func TestJSONCnameFlagStub(t *testing.T) {
	addr := dnstest.Start(t)
	out, _, exit := runCLI("--json", "--type", "A", "--server", addr, "--cname", "alias.dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if !strings.Contains(out, `"cname"`) {
		t.Fatalf("开 --cname 原始 JSON 应含 cname：%s", out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.CNAME == nil || len(*env.Result.CNAME) != 1 {
		t.Fatalf("%+v", env.Result)
	}

	omit, _, oexit := runCLI("--json", "--type", "A", "--server", addr, "alias.dnsx-stub.test")
	if oexit != core.ExitOK {
		t.Fatalf("exit=%d", oexit)
	}
	if strings.Contains(omit, `"cname"`) {
		t.Fatalf("未开 --cname 不得出现字段：%s", omit)
	}
}

func TestJSONCnameWithoutServerOmits(t *testing.T) {
	out, _, exit := runInjected(func(_ context.Context, _, _ string) ([]net.IP, error) {
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}, "--json", "--cname", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if strings.Contains(out, `"cname"`) {
		t.Fatalf("无 --server 应省略 cname：%s", out)
	}
}

func TestJSONTypeCNAMEInjected(t *testing.T) {
	out, _, exit := runInjectedLookups(core.Lookups{
		CNAME: func(context.Context, string) (string, error) {
			return "target.localhost.", nil
		},
	}, "--json", "--type", "CNAME", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.Types[0] != "CNAME" || env.Result.Records[0].Value != "target.localhost." {
		t.Fatalf("%+v", env.Result)
	}
	if env.Result.CNAME != nil || strings.Contains(out, `"cname"`) {
		t.Fatalf("--type CNAME 不得填 cname[]：%s", out)
	}
}

func TestRepeatJSONMatchAndMismatch(t *testing.T) {
	addr := dnstest.Start(t)
	out, errb, exit := runCLI("--json", "--type", "A", "--server", addr, "--repeat", "2", "dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("match 应 0：exit=%d out=%s err=%s", exit, out, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Version != "0.11.0" || env.Result == nil || env.Result.Match == nil || !*env.Result.Match {
		t.Fatalf("%+v", env)
	}
	if len(env.Result.Attempts) != 2 {
		t.Fatalf("attempts=%d", len(env.Result.Attempts))
	}

	var n int
	out, _, exit = runInjectedLookups(core.Lookups{
		IP: func(context.Context, string, string) ([]net.IP, error) {
			n++
			if n == 1 {
				return []net.IP{net.ParseIP("192.0.2.1")}, nil
			}
			return []net.IP{net.ParseIP("192.0.2.99")}, nil
		},
	}, "--json", "--type", "A", "--repeat", "2", "localhost")
	if exit != core.ExitNo {
		t.Fatalf("mismatch 应 1：exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeMismatch || env.Result.Match == nil || *env.Result.Match {
		t.Fatalf("mismatch envelope=%+v", env)
	}
}

func TestRepeatQuiet(t *testing.T) {
	addr := dnstest.Start(t)
	out, _, exit := runCLI("-q", "--type", "A", "--server", addr, "--repeat", "2", "dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if strings.TrimSpace(out) != "true" {
		t.Errorf("quiet match=%q", out)
	}

	var n int
	out, _, exit = runInjectedLookups(core.Lookups{
		IP: func(context.Context, string, string) ([]net.IP, error) {
			n++
			if n == 1 {
				return []net.IP{net.ParseIP("192.0.2.1")}, nil
			}
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
	}, "-q", "--type", "A", "--repeat", "2", "localhost")
	if exit != core.ExitNo {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if strings.TrimSpace(out) != "false" {
		t.Errorf("quiet mismatch=%q", out)
	}
}

func TestRepeatWithCnameStub(t *testing.T) {
	addr := dnstest.Start(t)
	out, _, exit := runCLI("--json", "--type", "A", "--server", addr, "--cname", "--repeat", "2", "alias.dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Match == nil || !*env.Result.Match {
		t.Fatalf("%+v", env.Result)
	}
	if env.Result.CNAME == nil || len(*env.Result.CNAME) != 1 {
		t.Fatalf("cname 应来自第一次：%+v", env.Result.CNAME)
	}
	if len(env.Result.Attempts) != 2 {
		t.Fatalf("attempts=%d", len(env.Result.Attempts))
	}
}

func TestJSONTTLStub(t *testing.T) {
	addr := dnstest.Start(t)
	out, _, exit := runCLI("--json", "--type", "A", "--server", addr, "--ttl", "dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if !strings.Contains(out, `"ttl"`) {
		t.Fatalf("开 --ttl 原始 JSON 应含 ttl：%s", out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || len(env.Result.Records) != 1 || env.Result.Records[0].TTL == nil || *env.Result.Records[0].TTL != dnstest.StubTTL {
		t.Fatalf("%+v", env.Result)
	}

	omit, _, oexit := runCLI("--json", "--type", "A", "--server", addr, "dnsx-stub.test")
	if oexit != core.ExitOK {
		t.Fatalf("exit=%d", oexit)
	}
	if strings.Contains(omit, `"ttl"`) {
		t.Fatalf("未开 --ttl 不得出现字段：%s", omit)
	}
}

func TestJSONTTLWithoutServer(t *testing.T) {
	out, _, exit := runInjected(func(_ context.Context, _, _ string) ([]net.IP, error) {
		t.Fatal("无 --server 的 --ttl 不得发起查找")
		return nil, nil
	}, "--json", "--ttl", "localhost")
	if exit != core.ExitUsage {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if !strings.Contains(out, `"usage_error"`) {
		t.Fatalf("应 usage_error：%s", out)
	}
}

func TestJSONSOAStub(t *testing.T) {
	addr := dnstest.Start(t)
	out, _, exit := runCLI("--json", "--type", "SOA", "--server", addr, "dnsx-stub.test")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.11.0" || env.Result == nil || len(env.Result.Records) != 1 {
		t.Fatalf("%+v", env)
	}
	rec := env.Result.Records[0]
	if rec.Type != "SOA" || rec.Value != dnstest.StubSOAValue || rec.MName != dnstest.StubSOAMname {
		t.Fatalf("SOA record：%+v", rec)
	}
	if rec.Serial == nil || *rec.Serial != dnstest.StubSOASerial {
		t.Fatalf("serial：%+v", rec)
	}
	if strings.Contains(out, `"ttl"`) {
		t.Fatalf("未开 --ttl 不得出现 ttl：%s", out)
	}
}
