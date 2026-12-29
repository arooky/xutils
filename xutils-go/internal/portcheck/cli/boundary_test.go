package cli

import (
	"encoding/json"
	"net"
	"os"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/portcheck/output"
)

func TestQuietClosedPortExactBytes(t *testing.T) {
	out, errb, exit := runCLI("-q", "--no-color", "127.0.0.1:1")
	if exit != 1 {
		t.Fatalf("exit=%d", exit)
	}
	if out != "refused\n" {
		t.Fatalf("stdout 字节=%q，期望 refused\\n", out)
	}
	if errb != "" {
		t.Fatalf("stderr 字节=%q，期望空", errb)
	}
	if home := os.Getenv("USERPROFILE"); home != "" && strings.Contains(out+errb, home) {
		t.Fatal("结果里出现了用户目录")
	}
}

func TestQuietOpenPortExactBytes(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go func() {
		c, aerr := ln.Accept()
		if aerr == nil {
			_ = c.Close()
		}
	}()

	out, errb, exit := runCLI("-q", "--no-color", ln.Addr().String())
	if exit != 0 {
		t.Fatalf("exit=%d out=%q err=%q", exit, out, errb)
	}
	if out != "open\n" {
		t.Fatalf("stdout 字节=%q，期望 open\\n", out)
	}
	if errb != "" {
		t.Fatalf("stderr 字节=%q，期望空", errb)
	}
}

func TestJSONRefusedFieldsAndNoProfileLeak(t *testing.T) {
	out, errb, exit := runCLI("--json", "--no-color", "--timeout", "2s", "127.0.0.1:1")
	if exit != 1 {
		t.Fatalf("exit=%d", exit)
	}
	if errb != "" {
		t.Fatalf("json 模式 stderr=%q", errb)
	}
	if !strings.Contains(out, "\n") {
		t.Fatal("JSON 应以换行结束")
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Tool != "portcheck" || env.Version != "0.5.0" || env.Command != "portcheck" {
		t.Fatalf("header=%+v", env)
	}
	if env.Error == nil || env.Error.Code != "unreachable" {
		t.Fatalf("error=%+v", env.Error)
	}
	if env.Result == nil || env.Result.Reachable || env.Result.Status != "refused" || env.Result.Target != "127.0.0.1:1" || env.Result.Port != 1 {
		t.Fatalf("result=%+v", env.Result)
	}
	want := "connection refused"
	if os.PathSeparator == '\\' {
		want = "No connection could be made because the target machine actively refused it."
	}
	if env.Result.LastMessage != want {
		t.Fatalf("last_message=%q", env.Result.LastMessage)
	}
	if strings.Contains(out, `"ok": true`) || strings.Contains(out, `"reachable": true`) {
		t.Fatalf("拒绝连接被写成成功：%s", out)
	}
	if home := os.Getenv("USERPROFILE"); home != "" && strings.Contains(out, home) {
		t.Fatal("JSON 含用户目录")
	}
}

func TestUDPSilenceCLIExit1(t *testing.T) {
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer pc.Close()
	go func() {
		buf := make([]byte, 64)
		_ = pc.SetReadDeadline(time.Now().Add(2 * time.Second))
		_, _, _ = pc.ReadFrom(buf)
	}()

	out, errb, exit := runCLI("--udp", "--timeout", "300ms", "--no-color", pc.LocalAddr().String())
	if exit != 1 {
		t.Fatalf("exit=%d out=%q err=%q", exit, out, errb)
	}
	if exit == 124 {
		t.Fatal("单次 UDP 超时不得是 124")
	}
	if errb != "" {
		t.Fatalf("stderr=%q", errb)
	}
	line := strings.TrimSuffix(out, "\n")
	parts := strings.Split(line, "  ")
	if len(parts) != 4 || parts[0] != pc.LocalAddr().String() || parts[1] != "no_reply" || parts[3] != "timeout" {
		t.Fatalf("stdout=%q", out)
	}
	if strings.Contains(out, "open") {
		t.Fatalf("超时被写成 open：%q", out)
	}
}
