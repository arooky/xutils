package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"net"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = Run(args, &out, &errb, false)
	return out.String(), errb.String(), exit
}

func runInjected(lookup core.LookupFunc, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = run(args, &out, &errb, false, lookup)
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
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少示例 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "dnsx 0.1.0" {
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
		{"bad type", []string{"--type", "MX", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"url name", []string{"http://example.com"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"space name", []string{"foo bar"}, core.ExitInvalidInput, core.CodeInvalidInput},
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
	if env.Tool != "dnsx" || env.Command != "dnsx" || env.Version != "0.1.0" {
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
