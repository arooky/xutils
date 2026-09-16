package cli

import (
	"encoding/json"
	"net"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/portcheck/core"
	"github.com/xutils/xutils-go/internal/portcheck/output"
)

// TestExampleContract 覆盖 --help 四条示例（设计文档 §2.4 / conventions §6）。
// 计时不锁死毫秒。
func TestExampleContract(t *testing.T) {
	t.Run("example1_closed_hostport", func(t *testing.T) {
		out, _, exit := runCLI("127.0.0.1:1")
		if exit != core.ExitUnreachable {
			t.Fatalf("关闭端口应 1，得到 %d out=%q", exit, out)
		}
		line := strings.TrimRight(out, "\r\n")
		if !strings.HasPrefix(line, "127.0.0.1:1  closed  ") {
			t.Errorf("人类轨：%q", out)
		}
	})

	t.Run("example2_two_args", func(t *testing.T) {
		out, _, exit := runCLI("127.0.0.1", "1")
		if exit != core.ExitUnreachable {
			t.Fatalf("关闭端口应 1，得到 %d out=%q", exit, out)
		}
		if !strings.HasPrefix(strings.TrimRight(out, "\r\n"), "127.0.0.1:1  closed  ") {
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
		if env.Tool != "portcheck" || env.Command != "portcheck" || env.Version != "0.1.0" || env.OK {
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
		if !strings.Contains(out, "closed") {
			t.Errorf("stdout=%q", out)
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
}
