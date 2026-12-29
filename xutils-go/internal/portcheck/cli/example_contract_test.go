package cli

import (
	"encoding/json"
	"net"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/portcheck/core"
	"github.com/xutils/xutils-go/internal/portcheck/output"
	"github.com/xutils/xutils-go/internal/portcheck/udptest"
)

// TestExampleContract 覆盖 --help 八条示例（设计文档 §2.4 / conventions §6）。
// 计时不锁死毫秒。
func TestExampleContract(t *testing.T) {
	t.Run("example1_refused_hostport", func(t *testing.T) {
		out, _, exit := runCLI("127.0.0.1:1")
		if exit != core.ExitUnreachable {
			t.Fatalf("关闭端口应 1，得到 %d out=%q", exit, out)
		}
		line := strings.TrimRight(out, "\r\n")
		if !strings.HasPrefix(line, "127.0.0.1:1  refused  ") {
			t.Errorf("人类轨：%q", out)
		}
	})

	t.Run("example2_two_args", func(t *testing.T) {
		out, _, exit := runCLI("127.0.0.1", "1")
		if exit != core.ExitUnreachable {
			t.Fatalf("关闭端口应 1，得到 %d out=%q", exit, out)
		}
		if !strings.HasPrefix(strings.TrimRight(out, "\r\n"), "127.0.0.1:1  refused  ") {
			t.Errorf("人类轨：%q", out)
		}
	})

	t.Run("example3_json", func(t *testing.T) {
		out, _, exit := runCLI("--json", "127.0.0.1:1")
		if exit != core.ExitUnreachable {
			t.Fatalf("退出码 = %d", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "portcheck" || env.Command != "portcheck" || env.Version != "0.5.0" || env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error == nil || env.Result == nil || env.Result.Reachable {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Target != "127.0.0.1:1" || env.Result.Port != 1 {
			t.Errorf("result=%+v", env.Result)
		}
	})

	t.Run("example4_timeout_flag", func(t *testing.T) {
		out, _, exit := runCLI("--timeout", "500ms", "127.0.0.1:1")
		if exit != core.ExitUnreachable {
			t.Fatalf("退出码 = %d out=%q", exit, out)
		}
		if !strings.Contains(out, "  refused  ") && !strings.Contains(out, "  timeout  ") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("example5_ipv4", func(t *testing.T) {
		out, _, exit := runCLI("--ipv4", "127.0.0.1:1")
		if exit != core.ExitUnreachable {
			t.Fatalf("退出码 = %d out=%q", exit, out)
		}
		if !strings.HasPrefix(strings.TrimRight(out, "\r\n"), "127.0.0.1:1  refused  ") {
			t.Errorf("人类轨：%q", out)
		}
	})

	t.Run("example6_ipv6", func(t *testing.T) {
		out, _, exit := runCLI("--ipv6", "[::1]:1")
		if exit != core.ExitUnreachable {
			t.Fatalf("退出码 = %d out=%q", exit, out)
		}
		if !strings.HasPrefix(strings.TrimRight(out, "\r\n"), "[::1]:1  refused  ") {
			t.Errorf("人类轨：%q", out)
		}
	})

	t.Run("example8_stdin_batch", func(t *testing.T) {
		out, _, exit := runCLIStdin("127.0.0.1:1\n[::1]:1\n", "-q", "-")
		if exit != core.ExitUnreachable {
			t.Fatalf("批处理任一不通应 1，得到 %d out=%q", exit, out)
		}
		if out != "refused\nrefused\n" {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("example7_udp", func(t *testing.T) {
		out, _, exit := runCLI("--udp", "127.0.0.1:1")
		if exit != core.ExitUnreachable {
			t.Fatalf("UDP 关闭/无应答应 1，得到 %d out=%q", exit, out)
		}
		if !strings.HasPrefix(out, "127.0.0.1:1  refused  ") && !strings.HasPrefix(out, "127.0.0.1:1  no_reply  ") {
			t.Errorf("人类轨：%q", out)
		}
	})
}

func TestLocalListenOpen(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	addr := ln.Addr().String()
	out, _, exit := runCLI(addr)
	if exit != 0 {
		t.Fatalf("本机监听应 0，得到 %d out=%q", exit, out)
	}
	if !strings.Contains(out, "open") {
		t.Errorf("stdout=%q", out)
	}
	out, _, exit = runCLI("--json", addr)
	if exit != 0 {
		t.Fatalf("json 通应 0，得到 %d", exit)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || !env.Result.Reachable || env.Error != nil {
		t.Fatalf("envelope=%+v", env)
	}
}

func TestIPv6LoopbackIfAvailable(t *testing.T) {
	ln, err := net.Listen("tcp", "[::1]:0")
	if err != nil {
		t.Skipf("本机无法监听 ::1：%v", err)
	}
	defer ln.Close()
	out, _, exit := runCLI(ln.Addr().String())
	if exit != 0 {
		t.Fatalf("IPv6 环回应 0，得到 %d out=%q", exit, out)
	}
	if !strings.Contains(out, "open") {
		t.Errorf("stdout=%q", out)
	}
	out, _, exit = runCLI("--ipv6", ln.Addr().String())
	if exit != 0 {
		t.Fatalf("--ipv6 环回应 0，得到 %d out=%q", exit, out)
	}
}

func TestIPv4LocalListen(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	addr := ln.Addr().String()
	out, _, exit := runCLI("--ipv4", addr)
	if exit != 0 {
		t.Fatalf("--ipv4 本机监听应 0，得到 %d out=%q", exit, out)
	}
	if !strings.Contains(out, "open") {
		t.Errorf("stdout=%q", out)
	}
}

func TestIPv4AgainstIPv6Literal(t *testing.T) {
	out, _, exit := runCLI("--ipv4", "[::1]:1")
	if exit != core.ExitUnreachable {
		t.Fatalf("族不匹配应 1，得到 %d out=%q", exit, out)
	}
	if !strings.Contains(out, "unreachable") {
		t.Errorf("stdout=%q", out)
	}
}

func TestJSONResultHasNoFamilyField(t *testing.T) {
	out, _, exit := runCLI("--json", "--ipv4", "127.0.0.1:1")
	if exit != core.ExitUnreachable {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if strings.Contains(out, `"family"`) || strings.Contains(out, `"network"`) || strings.Contains(out, `"protocol"`) {
		t.Fatalf("result 不得新增 family/network/protocol：%s", out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.5.0" || env.Result == nil || env.Result.Host != "127.0.0.1" || env.Result.Port != 1 {
		t.Fatalf("result 形状应与 v0.1 兼容：%+v", env)
	}
}

func TestUDPLocalEcho(t *testing.T) {
	addr := udptest.Start(t)
	out, _, exit := runCLI("--udp", addr)
	if exit != 0 {
		t.Fatalf("本机 UDP 应答桩应 0，得到 %d out=%q", exit, out)
	}
	if !strings.Contains(out, "reply") {
		t.Errorf("stdout=%q", out)
	}
	out, _, exit = runCLI("--json", "--udp", "--ipv4", addr)
	if exit != 0 {
		t.Fatalf("json UDP 通应 0，得到 %d out=%q", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || !env.Result.Reachable || env.Result.Status != "reply" || env.Result.LastMessage != "replied" || env.Error != nil {
		t.Fatalf("envelope=%+v", env)
	}
}

func TestUDPIPv6LoopbackIfAvailable(t *testing.T) {
	addr := udptest.StartOn(t, "udp6", "[::1]:0")
	out, _, exit := runCLI("--udp", "--ipv6", addr)
	if exit != 0 {
		t.Fatalf("--udp --ipv6 环回应 0，得到 %d out=%q", exit, out)
	}
	if !strings.Contains(out, "reply") {
		t.Errorf("stdout=%q", out)
	}
}
