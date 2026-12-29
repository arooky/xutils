package cli

import (
	"bytes"
	"encoding/json"
	"net"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/portcheck/core"
	"github.com/xutils/xutils-go/internal/portcheck/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = Run(args, &out, &errb, false)
	return out.String(), errb.String(), exit
}

func TestHelpAndVersion(t *testing.T) {
	out, _, exit := runCLI("--help")
	if exit != 0 {
		t.Fatalf("help exit=%d", exit)
	}
	for _, s := range []string{
		"portcheck 127.0.0.1:1",
		"portcheck 127.0.0.1 1",
		"portcheck --json 127.0.0.1:1",
		"portcheck --timeout 500ms 127.0.0.1:1",
		"portcheck --ipv4 127.0.0.1:1",
		"portcheck --ipv6 [::1]:1",
		"portcheck --udp 127.0.0.1:1",
		`printf '127.0.0.1:1\n[::1]:1\n' | portcheck -q -`,
		"portcheck [选项] -",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少示例 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "portcheck 0.5.0" {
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
		{"extra args", []string{"127.0.0.1", "1", "extra"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--nope", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"zero timeout", []string{"--timeout", "0s", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"neg timeout", []string{"--timeout", "-1s", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"bad duration", []string{"--timeout", "xyz", "127.0.0.1:1"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad hostport", []string{"localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"empty host", []string{":80"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"port range", []string{"127.0.0.1:80-90"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"port overflow", []string{"127.0.0.1", "99999"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"ipv4 and ipv6", []string{"--ipv4", "--ipv6", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"ipv6 and ipv4 no target", []string{"--ipv6", "--ipv4"}, core.ExitUsage, core.CodeUsageError},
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

func TestQuietResultOnly(t *testing.T) {
	out, errb, exit := runCLI("-q", "127.0.0.1:1")
	if exit != core.ExitUnreachable {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(out) != "refused" {
		t.Errorf("quiet stdout=%q", out)
	}
	if strings.Contains(errb, "portcheck: dial") {
		t.Errorf("quiet 不应有拨号进度：%q", errb)
	}
}

func TestJSONUnreachableClosedPort(t *testing.T) {
	out, _, exit := runCLI("--json", "127.0.0.1:1")
	if exit != core.ExitUnreachable {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeUnreachable {
		t.Fatalf("%+v", env)
	}
	if env.Result == nil || env.Result.Reachable || env.Result.Host != "127.0.0.1" || env.Result.Port != 1 {
		t.Fatalf("result=%+v", env.Result)
	}
	if env.Tool != "portcheck" || env.Command != "portcheck" || env.Version != "0.5.0" {
		t.Fatalf("header=%+v", env)
	}
}

func TestTwoArgFormMatchesHostPort(t *testing.T) {
	out1, _, e1 := runCLI("-q", "127.0.0.1:1")
	out2, _, e2 := runCLI("-q", "127.0.0.1", "1")
	if e1 != e2 || strings.TrimSpace(out1) != strings.TrimSpace(out2) {
		t.Fatalf("两形式应同源：%q/%d vs %q/%d", out1, e1, out2, e2)
	}
}

func TestIPv4AndIPv6ConflictDoesNotDial(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	out, errb, exit := runCLI("--json", "--ipv4", "--ipv6", ln.Addr().String())
	if exit != core.ExitUsage {
		t.Fatalf("互斥应 2 且不拨号，得到 %d out=%s err=%s", exit, out, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatalf("json: %v %s", err, out)
	}
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("envelope=%+v", env)
	}
	if !strings.Contains(env.Error.Message, "不能同时指定 --ipv4 与 --ipv6") {
		t.Errorf("message=%q", env.Error.Message)
	}
}

func TestHelpWinsOverFamilyConflict(t *testing.T) {
	out, _, exit := runCLI("--ipv4", "--ipv6", "--help")
	if exit != 0 {
		t.Fatalf("help 应优先，exit=%d", exit)
	}
	if !strings.Contains(out, "portcheck --ipv4 127.0.0.1:1") {
		t.Errorf("help=%s", out)
	}
}

func TestDialNetwork(t *testing.T) {
	if got := dialNetwork(false, false, false); got != "tcp" {
		t.Fatalf("缺省 %q", got)
	}
	if got := dialNetwork(true, false, false); got != "tcp4" {
		t.Fatalf("ipv4 %q", got)
	}
	if got := dialNetwork(false, true, false); got != "tcp6" {
		t.Fatalf("ipv6 %q", got)
	}
	if got := dialNetwork(false, false, true); got != "udp" {
		t.Fatalf("udp %q", got)
	}
	if got := dialNetwork(true, false, true); got != "udp4" {
		t.Fatalf("udp4 %q", got)
	}
	if got := dialNetwork(false, true, true); got != "udp6" {
		t.Fatalf("udp6 %q", got)
	}
}
