package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"io"
	"net"
	"strings"
	"testing"

	"github.com/miekg/dns"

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

func TestNoDataJSONRecords(t *testing.T) {
	server := dnstest.Start(t)
	args := []string{"--json", "--server", server, "--type", "A", dnstest.NodataName}
	t.Run("单查", func(t *testing.T) {
		out, diag, exit := runCLI(args...)
		env := mustOneEnvelope(t, out)
		if exit != core.ExitNo || diag != "" || env.OK || env.Error == nil || env.Error.Code != core.CodeNoRecords ||
			env.Result == nil || env.Result.Records == nil || len(env.Result.Records) != 0 {
			t.Fatalf("完整空应答应为 no_records 和空数组：exit=%d stdout=%s stderr=%q", exit, out, diag)
		}
	})
	t.Run("比较", func(t *testing.T) {
		out, diag, exit := runInjected(func(context.Context, string, string) ([]net.IP, error) {
			return nil, nil
		}, append([]string{"--compare-system"}, args...)...)
		env := mustOneEnvelope(t, out)
		r := env.Result
		if exit != core.ExitOK || diag != "" || !env.OK || env.Error != nil || r == nil || r.Match == nil || !*r.Match ||
			r.RepeatSummary != nil || r.Records == nil || len(r.Records) != 0 || r.System == nil || *r.System == nil || len(*r.System) != 0 {
			t.Fatalf("两个空集合应匹配并输出两个空数组：exit=%d stdout=%s stderr=%q", exit, out, diag)
		}
	})
	t.Run("重复", func(t *testing.T) {
		out, diag, exit := runCLI(append([]string{"--repeat", "2"}, args...)...)
		env := mustOneEnvelope(t, out)
		r := env.Result
		if exit != core.ExitOK || diag != "" || !env.OK || env.Error != nil || r == nil || r.Match == nil || !*r.Match ||
			r.RepeatSummary == nil || r.Requested != 2 || r.Completed != 2 || r.WithRecords != 0 ||
			r.Records == nil || len(r.Records) != 0 || len(r.Attempts) != 2 {
			t.Fatalf("重复空应答应匹配且首轮为空数组：exit=%d stdout=%s stderr=%q", exit, out, diag)
		}
		for _, attempt := range r.Attempts {
			if attempt.Status != "completed" || attempt.Records == nil || len(attempt.Records) != 0 {
				t.Fatalf("每次应答均应保留空数组：%s", out)
			}
		}
	})
}

func TestRepeatPresenceAndAgreement(t *testing.T) {
	for _, tc := range []struct {
		count int
		first string
		exit  int
	}{
		{0, "记录集合一致，2 轮均无所求记录。", 0},
		{1, "记录集合不同，2 轮中有 1 轮取得所求记录。", 1},
		{2, "记录集合一致，2 轮均有所求记录。", 0},
	} {
		calls := 0
		lookup := func(context.Context, string, string) ([]net.IP, error) {
			calls++
			if calls <= 2-tc.count {
				return nil, nil
			}
			return []net.IP{net.ParseIP("192.0.2.1"), net.ParseIP("192.0.2.2")}, nil
		}
		args := []string{"--type", "A", "--repeat", "2", "demo.test"}
		out, _, exit := runInjected(lookup, args...)
		if exit != tc.exit || !strings.HasPrefix(out, tc.first+"\n") || calls != 2 {
			t.Fatalf("实际查询次数 %d，退出 %d，输出 %q", calls, exit, out)
		}
		calls = 0
		out, _, exit = runInjected(lookup, append([]string{"--json"}, args...)...)
		r := mustOneEnvelope(t, out).Result
		if exit != tc.exit || r == nil || r.RepeatSummary == nil || r.WithRecords != tc.count || r.Completed != 2 {
			t.Fatalf("应按轮数而非记录条数统计：%q", out)
		}
	}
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
		"dnsx --server 127.0.0.1 --ttl localhost",
		"dnsx --server 127.0.0.1 --repeat 2 localhost",
		"dnsx --jobs 4 --type A -",
		"--completion",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少示例 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "dnsx 0.14.0" {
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

// precheckCases 同时供 writer 与真实子进程管道回归使用，固定首个错误的优先级。
func precheckCases() []struct {
	name string
	args []string
	code int
	frag string
} {
	return []struct {
		name string
		args []string
		code int
		frag string
	}{
		{"unknown", []string{"--nope", "-"}, 2, "unknown flag"},
		{"missing value", []string{"--server"}, 2, "needs an argument"},
		{"missing jobs value", []string{"--jobs"}, 2, "needs an argument"},
		{"bad bool", []string{"--ttl=bad", "-"}, 2, "invalid argument"},
		{"missing name", nil, 2, "需要 <name>"},
		{"extra name", []string{"-", "extra"}, 2, "多余参数"},
		{"duration", []string{"--timeout", "xyz", "-"}, 3, "duration"},
		{"zero timeout", []string{"--timeout", "0s", "-"}, 2, "--timeout"},
		{"negative timeout", []string{"--timeout", "-1s", "-"}, 2, "--timeout"},
		{"type", []string{"--type", "ANY", "-"}, 3, "ANY"},
		{"type combination", []string{"--type", "A,SOA", "-"}, 3, "--type"},
		{"server", []string{"--server", "bad server", "-"}, 3, "--server"},
		{"repeat", []string{"--repeat", "1", "-"}, 3, "--repeat"},
		{"jobs zero", []string{"--jobs", "0", "-"}, 3, "--jobs"},
		{"jobs above", []string{"--jobs", "65", "-"}, 3, "--jobs"},
		{"jobs text", []string{"--jobs", "abc", "-"}, 3, "--jobs"},
		{"jobs empty", []string{"--jobs=", "-"}, 3, "--jobs"},
		{"jobs negative", []string{"--jobs=-1", "-"}, 3, "--jobs"},
		{"jobs single", []string{"--jobs", "1", "localhost"}, 2, "--jobs 只能"},
		{"jobs single two", []string{"--jobs", "2", "example.invalid"}, 2, "--jobs 只能"},
		{"compare", []string{"--compare-system", "-"}, 2, "需要同时给出 --server"},
		{"ttl", []string{"--ttl", "-"}, 2, "需要同时给出 --server"},
		{"repeat compare", []string{"--server", "127.0.0.1", "--repeat", "2", "--compare-system", "-"}, 2, "不能与 --compare-system"},
		{"batch repeat", []string{"--repeat", "2", "-"}, 2, "stdin 批量不能"},
		{"batch compare", []string{"--server", "127.0.0.1", "--compare-system", "-"}, 2, "stdin 批量不能"},
		{"name", []string{"bad\u00a0name"}, 3, "含空白"},
		{"duration before type", []string{"--timeout", "xyz", "--type", "ANY", "-"}, 3, "duration"},
		{"type before combo", []string{"--type", "ANY", "--compare-system", "-"}, 3, "ANY"},
		{"combo before repeat", []string{"--server", "127.0.0.1", "--compare-system", "--repeat", "bad", "-"}, 2, "不能与 --compare-system"},
		{"repeat before server", []string{"--repeat", "bad", "--server", "bad server", "-"}, 3, "--repeat"},
		{"server before jobs", []string{"--server", "bad server", "--jobs", "bad", "-"}, 3, "--server"},
		{"jobs before batch combo", []string{"--jobs", "bad", "--repeat", "2", "-"}, 3, "--jobs"},
		{"jobs value before single", []string{"--jobs", "bad", "localhost"}, 3, "--jobs"},
		{"arity before duration", []string{"--timeout", "bad"}, 2, "需要 <name>"},
	}
}

// 记录真实写次数：JSON 只尝试一次；人类错误绝不能探测或写 stdout。
type precheckWriter struct {
	writes int
	fail   bool
	bytes.Buffer
}

func (w *precheckWriter) Write(p []byte) (int, error) {
	w.writes++
	if w.fail {
		return 0, io.ErrClosedPipe
	}
	return w.Buffer.Write(p)
}

func TestPrecheckWriterMatrix(t *testing.T) {
	for _, c := range precheckCases() {
		modes := []string{"json", "json failed", "human", "human failed"}
		if c.name == "unknown" {
			modes = append(modes, "json after unknown", "json after unknown failed")
		}
		for _, mode := range modes {
			t.Run(c.name+"/"+mode, func(t *testing.T) {
				jsonMode := strings.HasPrefix(mode, "json")
				args := append([]string(nil), c.args...)
				if strings.HasPrefix(mode, "json after unknown") {
					// 检查解析中断后的 --json 检测，含写失败。
					args = append(args, "--json")
				} else if jsonMode {
					args = append([]string{"--json"}, args...)
				}
				w := &precheckWriter{fail: strings.Contains(mode, "failed")}
				r := &countReader{r: strings.NewReader("localhost\n")}
				var errb bytes.Buffer
				calls := 0
				lookups := core.Lookups{
					IP:       func(context.Context, string, string) ([]net.IP, error) { calls++; return nil, nil },
					Exchange: func(context.Context, string, string, uint16) ([]dns.RR, error) { calls++; return nil, nil },
				}
				exit := run(args, w, &errb, r, false, lookups, nil)
				if r.n != 0 || calls != 0 {
					t.Fatalf("前置错误有 I/O：reads=%d queries=%d", r.n, calls)
				}
				want, writes := c.code, 0
				if jsonMode {
					writes = 1
					if w.fail {
						want = 1
					}
				}
				if exit != want || w.writes != writes || !strings.Contains(errb.String(), diagnosticFragment(c.frag)) {
					t.Fatalf("exit=%d want=%d writes=%d want=%d stderr=%q", exit, want, w.writes, writes, errb.String())
				}
				if strings.Contains(errb.String(), "io_error") != (jsonMode && w.fail) {
					t.Fatalf("stderr=%q", errb.String())
				}
				if jsonMode && !w.fail {
					env := mustOneEnvelope(t, w.String())
					code := core.CodeUsageError
					if c.code == 3 {
						code = core.CodeInvalidInput
					}
					if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != code || !strings.Contains(env.Error.Message, c.frag) {
						t.Fatalf("env=%+v", env)
					}
					var expected bytes.Buffer
					if err := output.WriteJSON(&expected, nil, false, &core.Error{Code: env.Error.Code, Message: env.Error.Message}); err != nil {
						t.Fatal(err)
					}
					if w.String() != expected.String() {
						t.Fatalf("错误 envelope 形状改变：%q", w.String())
					}
				}
			})
		}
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
	if env.Tool != "dnsx" || env.Command != "dnsx" || env.Version != "0.14.0" {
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
	if env.Version != "0.14.0" || env.Result.Server != addr {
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
	if !env.OK || env.Version != "0.14.0" || env.Result == nil || env.Result.Match == nil || !*env.Result.Match {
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
	if env.Version != "0.14.0" || env.Result == nil || len(env.Result.Records) != 1 {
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

// JSON 保留解析器消息，标准错误按用户看到的中文原因单独断言。
func diagnosticFragment(fragment string) string {
	switch fragment {
	case "unknown flag":
		return "未知选项 --nope"
	case "needs an argument":
		return "需要一个值"
	case "invalid argument":
		return "选项 --ttl 的值 \"bad\" 无效"
	}
	return fragment
}
