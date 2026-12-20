package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

func runBatchCLI(stdin io.Reader, base context.Context, lookups core.Lookups, args ...string) (string, string, int) {
	var out, errb bytes.Buffer
	exit := run(args, &out, &errb, stdin, false, lookups, base)
	return out.String(), errb.String(), exit
}

func TestBatchBadLastLineQueriesNothing(t *testing.T) {
	var calls int
	out, errb, exit := runBatchCLI(strings.NewReader("ok.test\nfoo bar"), nil, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		calls++
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}}, "--json", "--type", "A", "-")
	if calls != 0 {
		t.Fatalf("坏末行不得查询，调用了 %d 次", calls)
	}
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	env := mustOneEnvelope(t, out)
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeInvalidInput {
		t.Fatalf("%+v", env)
	}
	if !strings.Contains(env.Error.Message, "第 2 行") {
		t.Fatalf("message=%q", env.Error.Message)
	}
	if strings.Count(out, `"tool"`) != 1 {
		t.Fatalf("前置错误只能有一个对象：%s", out)
	}
}

func TestBatchUnicodeSpaceLastLineQueriesNothing(t *testing.T) {
	for _, bad := range []string{"bad\u00a0name", "bad\vname", "bad\fname"} {
		var calls int
		out, errb, exit := runBatchCLI(strings.NewReader("ok.test\n"+bad+"\n"), nil, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
			calls++
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		}}, "--json", "--type", "A", "-")
		if calls != 0 {
			t.Fatalf("bad=%q 查询了 %d 次", bad, calls)
		}
		if exit != core.ExitInvalidInput {
			t.Fatalf("bad=%q exit=%d err=%q out=%s", bad, exit, errb, out)
		}
		env := mustOneEnvelope(t, out)
		if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeInvalidInput {
			t.Fatalf("bad=%q %+v", bad, env)
		}
		if !strings.Contains(env.Error.Message, "第 2 行") {
			t.Fatalf("bad=%q message=%q", bad, env.Error.Message)
		}
	}
}

func TestBatchCancelAfterReturnSkipsRest(t *testing.T) {
	base, cancel := context.WithCancel(context.Background())
	defer cancel()
	var calls int
	out, _, exit := runBatchCLI(strings.NewReader("one.test\ntwo.test\n"), base, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		calls++
		cancel()
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}}, "--type", "A", "-")
	if exit != core.ExitInterrupted {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if calls != 1 {
		t.Fatalf("返回后仍须停住，calls=%d", calls)
	}
	if strings.Contains(out, "two.test") {
		t.Fatalf("不得查询后项：%q", out)
	}
}

func TestBatchReadErrorQueriesNothing(t *testing.T) {
	var calls int
	r := &scriptedReader{ops: []readOp{
		{data: "ok.test\n", err: nil},
		{err: errors.New("stdin exploded")},
	}}
	out, _, exit := runBatchCLI(r, nil, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		calls++
		return nil, nil
	}}, "--json", "-")
	if calls != 0 {
		t.Fatalf("读取错误不得查询，调用了 %d 次", calls)
	}
	if exit != core.ExitNo {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	env := mustOneEnvelope(t, out)
	if env.Result != nil || env.Error == nil || env.Error.Code != core.CodeIOError {
		t.Fatalf("%+v", env)
	}
}

func TestBatchComboPriorityDoesNotReadStdin(t *testing.T) {
	cases := []struct {
		name string
		args []string
		code int
		frag string
	}{
		{"timeout", []string{"--timeout", "0s", "-"}, core.ExitUsage, "--timeout"},
		{"bad duration", []string{"--timeout", "xyz", "-"}, core.ExitInvalidInput, "duration"},
		{"bad type", []string{"--type", "A,SOA", "-"}, core.ExitInvalidInput, "SOA"},
		{"bad server", []string{"--server", "bad server", "-"}, core.ExitInvalidInput, "--server"},
		{"repeat one", []string{"--repeat", "1", "-"}, core.ExitInvalidInput, "--repeat"},
		{"repeat and compare", []string{"--server", "127.0.0.1", "--compare-system", "--repeat", "2", "-"}, core.ExitUsage, "不能与 --compare-system"},
		{"repeat batch", []string{"--repeat", "2", "-"}, core.ExitUsage, "stdin 批量"},
		{"compare batch", []string{"--server", "127.0.0.1", "--compare-system", "-"}, core.ExitUsage, "stdin 批量"},
		{"compare without server", []string{"--compare-system", "-"}, core.ExitUsage, "需要同时给出 --server"},
		{"ttl without server", []string{"--ttl", "-"}, core.ExitUsage, "需要同时给出 --server"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			cr := &countReader{r: strings.NewReader("ok.test\n")}
			out, errb, exit := runBatchCLI(cr, nil, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
				t.Fatal("校验失败不得查询")
				return nil, nil
			}}, append([]string{"--json"}, c.args...)...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d err=%q out=%s", exit, c.code, errb, out)
			}
			if cr.n != 0 {
				t.Fatalf("不得读取 stdin，读了 %d 次", cr.n)
			}
			env := mustOneEnvelope(t, out)
			if env.Result != nil || env.Error == nil || !strings.Contains(env.Error.Message, c.frag) {
				t.Fatalf("env=%+v err=%q", env, errb)
			}
		})
	}
}

func TestBatchPreservesOrderAndDuplicates(t *testing.T) {
	var hosts []string
	out, _, exit := runBatchCLI(strings.NewReader("\uFEFFone.test\r\n\r\none.test\ntwo.test"), nil, core.Lookups{IP: func(_ context.Context, _, host string) ([]net.IP, error) {
		hosts = append(hosts, host)
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}}, "--json", "--type", "A", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if strings.Join(hosts, ",") != "one.test,one.test,two.test" {
		t.Fatalf("hosts=%v", hosts)
	}
	if strings.Contains(out, "\n  ") {
		t.Fatalf("批量 JSON 应为紧凑行：%s", out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 3 {
		t.Fatalf("行数=%d %s", len(envs), out)
	}
	if envs[0].Result.Name != "one.test" || envs[1].Result.Name != "one.test" || envs[2].Result.Name != "two.test" {
		t.Fatalf("names %+v %+v %+v", envs[0].Result, envs[1].Result, envs[2].Result)
	}
	if strings.HasPrefix(strings.TrimSpace(out), "[") {
		t.Fatalf("禁止批包装：%s", out)
	}
}

func TestBatchHumanBlocksAndQuiet(t *testing.T) {
	lookup := func(_ context.Context, _, host string) ([]net.IP, error) {
		if host == "beta.test" {
			return []net.IP{net.ParseIP("192.0.2.2")}, nil
		}
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	in := strings.NewReader("alpha.test\nbeta.test\n")
	out, _, exit := runBatchCLI(in, nil, core.Lookups{IP: lookup}, "--type", "A", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if !strings.Contains(out, "alpha.test\nA:\n") || !strings.Contains(out, "\n\nbeta.test\nA:\n") {
		t.Fatalf("分块：%q", out)
	}

	q, _, qexit := runBatchCLI(strings.NewReader("alpha.test\nbeta.test\n"), nil, core.Lookups{IP: lookup}, "-q", "--type", "A", "-")
	if qexit != core.ExitOK {
		t.Fatalf("quiet exit=%d", qexit)
	}
	if strings.TrimSpace(q) != "192.0.2.1\n192.0.2.2" {
		t.Fatalf("quiet=%q", q)
	}
	if strings.Contains(q, "alpha.test") || strings.Contains(q, "elapsed") {
		t.Fatalf("quiet 只应有值：%q", q)
	}

	js, _, jexit := runBatchCLI(strings.NewReader("alpha.test\n"), nil, core.Lookups{IP: lookup}, "--json", "-q", "--type", "A", "-")
	if jexit != core.ExitOK || !strings.HasPrefix(strings.TrimSpace(js), "{") || strings.Contains(js, "\n  ") {
		t.Fatalf("JSON 优先：exit=%d out=%s", jexit, js)
	}
}

func TestBatchIndependentTimeoutAndAggregate(t *testing.T) {
	var calls int
	var remains []time.Duration
	lookup := func(ctx context.Context, _, host string) ([]net.IP, error) {
		calls++
		if dl, ok := ctx.Deadline(); ok {
			remains = append(remains, time.Until(dl))
		}
		if host == "slow.test" {
			<-ctx.Done()
			return nil, ctx.Err()
		}
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	out, _, exit := runBatchCLI(strings.NewReader("slow.test\nok.test\n"), nil, core.Lookups{IP: lookup}, "--json", "--timeout", "150ms", "--type", "A", "-")
	if exit != core.ExitTimeout {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if calls != 2 {
		t.Fatalf("超时后应继续，calls=%d", calls)
	}
	if len(remains) != 2 || remains[0] < 80*time.Millisecond || remains[1] < 80*time.Millisecond {
		t.Fatalf("每名应有独立预算：%v", remains)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 || envs[0].Error == nil || envs[0].Error.Code != core.CodeTimeout || !envs[1].OK {
		t.Fatalf("%+v %+v", envs[0].Error, envs[1])
	}
}

func TestBatchMixedFailureAggregate(t *testing.T) {
	lookup := func(_ context.Context, _, host string) ([]net.IP, error) {
		switch host {
		case "ok.test":
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		case "nx.test":
			return nil, &net.DNSError{Err: "no such host", Name: host, IsNotFound: true}
		case "empty.test":
			return nil, nil
		default:
			t.Fatalf("意外名字 %s", host)
			return nil, nil
		}
	}
	out, _, exit := runBatchCLI(strings.NewReader("ok.test\nnx.test\nempty.test\n"), nil, core.Lookups{IP: lookup}, "--json", "--type", "A", "-")
	if exit != core.ExitNo {
		t.Fatalf("1 应盖过 4 和 0，exit=%d out=%s", exit, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 3 || !envs[0].OK || envs[1].Error.Code != core.CodeNotFound || envs[2].Error.Code != core.CodeNoRecords {
		t.Fatalf("%+v", envs)
	}
	if r := envs[2].Result; r == nil || r.Records == nil || len(r.Records) != 0 {
		t.Fatalf("批量无记录行应输出空数组：%s", out)
	}

	_, _, nxExit := runBatchCLI(strings.NewReader("nx.test\nnx.test\n"), nil, core.Lookups{IP: lookup}, "--type", "A", "-")
	if nxExit != core.ExitNotFound {
		t.Fatalf("全 NXDOMAIN 应为 4，得到 %d", nxExit)
	}
	_, _, mix := runBatchCLI(strings.NewReader("ok.test\nnx.test\n"), nil, core.Lookups{IP: lookup}, "--type", "A", "-")
	if mix != core.ExitNotFound {
		t.Fatalf("0 与 4 聚合应为 4，得到 %d", mix)
	}
}

func TestBatchCancelStops(t *testing.T) {
	base, cancel := context.WithCancel(context.Background())
	defer cancel()
	var calls int
	out, _, exit := runBatchCLI(strings.NewReader("one.test\ntwo.test\n"), base, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		calls++
		cancel()
		return nil, context.Canceled
	}}, "--type", "A", "-")
	if exit != core.ExitInterrupted {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if calls != 1 {
		t.Fatalf("中断后不得继续，calls=%d", calls)
	}
	if strings.Contains(out, "two.test") {
		t.Fatalf("不得输出后续名字：%q", out)
	}
}

func TestBatchWriterFailureStops(t *testing.T) {
	for _, jsonMode := range []bool{false, true} {
		var calls int
		args := []string{"--type", "A", "-"}
		if jsonMode {
			args = []string{"--json", "--type", "A", "-"}
		}
		var errb bytes.Buffer
		exit := run(args, failWriter{}, &errb, strings.NewReader("a.test\nb.test\n"), false, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
			calls++
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		}}, nil)
		if exit != core.ExitNo {
			t.Fatalf("json=%v exit=%d err=%q", jsonMode, exit, errb.String())
		}
		if calls != 1 {
			t.Fatalf("json=%v 输出失败后不得继续，calls=%d", jsonMode, calls)
		}
		if !strings.Contains(errb.String(), "io_error") {
			t.Fatalf("json=%v stderr=%q", jsonMode, errb.String())
		}
	}
}

func TestBatchTTLAndCNAMEOnStub(t *testing.T) {
	addr := dnstest.Start(t)
	in := "alias.dnsx-stub.test\ndnsx-stub.test\n"
	out, errb, exit := runBatchCLI(strings.NewReader(in), nil, core.Lookups{}, "--json", "--type", "A", "--server", addr, "--cname", "--ttl", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if strings.Contains(out, "\n  ") {
		t.Fatalf("应为紧凑 JSONL：%s", out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("行数=%d", len(envs))
	}
	if envs[0].Result.CNAME == nil || len(*envs[0].Result.CNAME) != 1 || (*envs[0].Result.CNAME)[0] != "dnsx-stub.test." {
		t.Fatalf("cname=%v", envs[0].Result.CNAME)
	}
	if len(envs[0].Result.Records) != 1 || envs[0].Result.Records[0].TTL == nil || *envs[0].Result.Records[0].TTL != dnstest.StubTTL {
		t.Fatalf("alias ttl=%+v", envs[0].Result.Records)
	}
	if envs[1].Result.CNAME == nil || len(*envs[1].Result.CNAME) != 0 {
		t.Fatalf("无链仍应有空 cname：%v", envs[1].Result.CNAME)
	}
	if len(envs[1].Result.Records) != 1 || envs[1].Result.Records[0].TTL == nil || *envs[1].Result.Records[0].TTL != dnstest.StubTTL {
		t.Fatalf("stub ttl=%+v", envs[1].Result.Records)
	}
}

func TestSingleNameStaysIndentedJSON(t *testing.T) {
	out, _, exit := runInjected(func(context.Context, string, string) ([]net.IP, error) {
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}, "--json", "localhost")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d", exit)
	}
	if !strings.Contains(out, "\n  \"tool\"") {
		t.Fatalf("单名字应保持缩进：%s", out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.12.3" || !env.OK {
		t.Fatalf("%+v", env)
	}

	var calls int
	_, _, dashExit := runBatchCLI(nil, nil, core.Lookups{IP: func(_ context.Context, _, host string) ([]net.IP, error) {
		calls++
		if host != "-" {
			t.Fatalf("host=%q", host)
		}
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}}, " - ")
	if dashExit != core.ExitOK || calls != 1 {
		t.Fatalf("trim 后的 - 不是批量开关：exit=%d calls=%d", dashExit, calls)
	}
}

func TestBatchReadErrorStdoutFailureKeepsInputClass(t *testing.T) {
	for _, jsonMode := range []bool{false, true} {
		var calls int
		args := []string{"--type", "A", "-"}
		if jsonMode {
			args = []string{"--json", "--type", "A", "-"}
		}
		var errb bytes.Buffer
		exit := run(args, failWriter{}, &errb, &scriptedReader{ops: []readOp{
			{data: "ok.test\n"},
			{err: errors.New("stdin exploded")},
		}}, false, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
			calls++
			return nil, nil
		}}, nil)
		if calls != 0 {
			t.Fatalf("json=%v 读取错误不得查询，调用了 %d 次", jsonMode, calls)
		}
		if exit != core.ExitNo {
			t.Fatalf("json=%v exit=%d err=%q", jsonMode, exit, errb.String())
		}
		if !strings.Contains(errb.String(), "读取 stdin 失败") {
			t.Fatalf("json=%v 应保留读取错误分类：%q", jsonMode, errb.String())
		}
		if strings.Contains(errb.String(), "invalid_input") {
			t.Fatalf("json=%v 不得改写成输入无效：%q", jsonMode, errb.String())
		}
		hasOutput := strings.Contains(errb.String(), "输出错误（io_error）")
		if jsonMode != hasOutput {
			t.Fatalf("json=%v 输出错误出现=%v stderr=%q", jsonMode, hasOutput, errb.String())
		}
	}
}

func TestBatchPrecheckWriteFailureIsOutputError(t *testing.T) {
	var calls int
	var errb bytes.Buffer
	exit := run([]string{"--json", "-"}, failWriter{}, &errb, strings.NewReader(""), false, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		calls++
		return nil, nil
	}}, nil)
	if calls != 0 {
		t.Fatalf("预校验失败不得查询，调用了 %d 次", calls)
	}
	if exit != core.ExitNo {
		t.Fatalf("stdout 写失败应盖过输入错误，exit=%d err=%q", exit, errb.String())
	}
	if !strings.Contains(errb.String(), "没有有效主机名") || !strings.Contains(errb.String(), "输出错误（io_error）") {
		t.Fatalf("stderr=%q", errb.String())
	}
}

func TestBatchEmptyStdin(t *testing.T) {
	out, _, exit := runBatchCLI(strings.NewReader("\n  \r\n"), nil, core.Lookups{}, "--json", "-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	env := mustOneEnvelope(t, out)
	if env.Result != nil || env.Error == nil || !strings.Contains(env.Error.Message, "没有有效主机名") {
		t.Fatalf("%+v", env)
	}
}

func mustOneEnvelope(t *testing.T, out string) output.Envelope {
	t.Helper()
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatalf("json: %v\n%s", err, out)
	}
	return env
}

func decodeJSONL(t *testing.T, out string) []output.Envelope {
	t.Helper()
	dec := json.NewDecoder(strings.NewReader(out))
	var envs []output.Envelope
	for {
		var env output.Envelope
		err := dec.Decode(&env)
		if err == io.EOF {
			break
		}
		if err != nil {
			t.Fatalf("jsonl: %v\n%s", err, out)
		}
		envs = append(envs, env)
	}
	return envs
}

type countReader struct {
	r io.Reader
	n int
}

func (c *countReader) Read(p []byte) (int, error) {
	c.n++
	if c.r == nil {
		return 0, io.EOF
	}
	return c.r.Read(p)
}

type readOp struct {
	data string
	err  error
}

type scriptedReader struct {
	ops []readOp
	i   int
}

func (s *scriptedReader) Read(p []byte) (int, error) {
	if s.i >= len(s.ops) {
		return 0, io.EOF
	}
	op := s.ops[s.i]
	s.i++
	n := copy(p, op.data)
	return n, op.err
}

type failWriter struct{}

func (failWriter) Write([]byte) (int, error) {
	return 0, errors.New("disk full")
}
