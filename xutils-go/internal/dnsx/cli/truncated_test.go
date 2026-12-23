package cli

import (
	"context"
	"net"
	"slices"
	"strings"
	"testing"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func TestTruncatedTCPResults(t *testing.T) {
	const name = "partial.dnsx-stub.test"
	addr, stop, err := dnstest.ListenBoth(func(w dns.ResponseWriter, r *dns.Msg) {
		if r.Question[0].Name != name+"." {
			dnstest.Handler(w, r)
			return
		}
		m := new(dns.Msg).SetReply(r)
		m.Truncated = true
		m.Answer = []dns.RR{
			&dns.CNAME{Hdr: dns.RR_Header{Name: name + ".", Rrtype: dns.TypeCNAME, Class: dns.ClassINET}, Target: dnstest.StubName},
			&dns.A{Hdr: dns.RR_Header{Name: dnstest.StubName, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 7}, A: dnstest.AValue},
		}
		_ = w.WriteMsg(m)
	})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	args := []string{"--type", "A", "--server", addr, "--cname", "--ttl", "--no-color"}
	out, diag, exit := runCLI(append(args, name)...)
	if exit != 1 || !strings.HasPrefix(out, "elapsed:") || strings.Count(out, "\n") != 1 || !strings.Contains(diag, "截断") {
		t.Fatalf("人读结果只保留耗时，诊断应说明截断：exit=%d stdout=%q stderr=%q", exit, out, diag)
	}
	out, diag, exit = runCLI(append(args, "-q", name)...)
	if exit != 1 || out != "" || diag != "" {
		t.Fatalf("静默模式不应泄漏部分记录：exit=%d stdout=%q stderr=%q", exit, out, diag)
	}

	lookups := core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		// 系统侧与截断应答中的地址相同，仍不能判为匹配。
		return []net.IP{dnstest.AValue}, nil
	}}
	for _, flags := range [][]string{{}, {"--repeat", "2"}, {"--compare-system"}} {
		cmd := slices.Concat(args, []string{"--json"}, flags, []string{name})
		out, diag, exit = runInjectedLookups(lookups, cmd...)
		env := mustOneEnvelope(t, out)
		r := env.Result
		if exit != 1 || diag != "" || env.OK || env.Error == nil || env.Error.Code != core.CodeLookupFailed ||
			r == nil || r.Records == nil || len(r.Records) != 0 || r.CNAME == nil || len(*r.CNAME) != 0 {
			t.Fatalf("%v：exit=%d stdout=%q stderr=%q", flags, exit, out, diag)
		}
		if len(flags) == 0 {
			continue
		}
		if r.Match == nil || *r.Match {
			t.Fatalf("查询失败应为 match=false：%s", out)
		}
		if flags[0] == "--repeat" {
			if len(r.Attempts) != 2 || r.RepeatSummary == nil || r.Requested != 2 || r.Completed != 0 {
				t.Fatalf("应保留两次查询：%s", out)
			}
			for _, attempt := range r.Attempts {
				if attempt.Status != "failed" || attempt.Records == nil || len(attempt.Records) != 0 {
					t.Fatalf("截断的结果应为空数组：%s", out)
				}
			}
		} else if r.System == nil || len(*r.System) != 1 || (*r.System)[0].TTL != nil {
			t.Fatalf("系统记录应保留且无 TTL：%s", out)
		}
	}

	input := strings.NewReader("dnsx-stub.test\r\n" + name + "\nnx.dnsx-stub.test")
	out, diag, exit = runBatchCLI(input, nil, core.Lookups{}, append(args, "--jobs", "3", "--json", "-")...)
	lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
	if exit != 1 || diag != "" || len(lines) != 3 {
		t.Fatalf("批量退出码应为 1，保留三行：exit=%d stdout=%q stderr=%q", exit, out, diag)
	}
	first, failed, last := mustOneEnvelope(t, lines[0]), mustOneEnvelope(t, lines[1]), mustOneEnvelope(t, lines[2])
	if !first.OK || first.Result == nil || first.Result.Name != "dnsx-stub.test" ||
		failed.OK || failed.Result == nil || failed.Result.Name != name || len(failed.Result.Records) != 0 ||
		failed.Error == nil || failed.Error.Code != core.CodeLookupFailed ||
		last.Error == nil || last.Error.Code != core.CodeNotFound {
		t.Fatalf("成功、截断和 NXDOMAIN 应按输入顺序独立输出：%s", out)
	}
}
