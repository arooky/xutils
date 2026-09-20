package cli

import (
	"encoding/json"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/waitx/core"
	"github.com/xutils/xutils-go/internal/waitx/output"
)

func shortUnixSock(t *testing.T) string {
	t.Helper()
	dir := filepath.Join(os.TempDir(), "wxu")
	if err := os.MkdirAll(dir, 0o700); err != nil {
		t.Fatal(err)
	}
	p := filepath.Join(dir, strconv.FormatInt(time.Now().UnixNano()%1_000_000_000_000, 16)+".s")
	_ = os.Remove(p)
	t.Cleanup(func() { _ = os.Remove(p) })
	return p
}

func TestUnixOnceMissingJSON(t *testing.T) {
	out, errb, exit := runCLI("--json", "--once", "unix", "./no-such-waitx.sock")
	if !core.AFUNIXSupported() {
		if exit != core.ExitInvalidInput {
			t.Fatalf("无 AF_UNIX 应 3，得到 %d err=%q out=%s", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeUnsupportedPlatform {
			t.Fatalf("envelope=%+v", env)
		}
		return
	}
	if exit != core.ExitNotReady {
		t.Fatalf("缺失 unix --once 应 1，得到 %d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeNotReady {
		t.Fatalf("%+v", env)
	}
	if env.Result == nil || env.Result.Kind != "unix" || env.Result.Satisfied || env.Result.Attempts != 1 {
		t.Fatalf("result=%+v", env.Result)
	}
}

func TestUnixInvertOnceMissing(t *testing.T) {
	if !core.AFUNIXSupported() {
		t.Skip("本机不支持 AF_UNIX，unix 探测测试 skip（设计文档 §2.3）")
	}
	out, errb, exit := runCLI("--invert", "--once", "unix", "./no-such-waitx.sock")
	if exit != 0 {
		t.Fatalf("连不上 invert 应 0，得到 %d err=%q out=%q", exit, errb, out)
	}
	if !strings.Contains(out, "ready") {
		t.Errorf("stdout=%q", out)
	}
}

func TestUnixOnceListen(t *testing.T) {
	if !core.AFUNIXSupported() {
		t.Skip("本机不支持 AF_UNIX，unix 探测测试 skip（设计文档 §2.3）")
	}
	p := shortUnixSock(t)
	ln, err := net.Listen("unix", p)
	if err != nil {
		t.Fatalf("Listen unix %s：%v", p, err)
	}
	defer ln.Close()

	out, errb, exit := runCLI("--once", "unix", p)
	if exit != 0 {
		t.Fatalf("监听中应 0，得到 %d err=%q out=%q", exit, errb, out)
	}
	if !strings.Contains(out, "ready") {
		t.Errorf("stdout=%q", out)
	}

	out, errb, exit = runCLI("--invert", "--once", "unix", p)
	if exit != core.ExitNotReady {
		t.Fatalf("可连 invert 应 1，得到 %d err=%q out=%q", exit, errb, out)
	}

	out, errb, exit = runCLI("--once", "unix", p, "--", "hostname")
	if exit != 0 {
		t.Fatalf("unix 就绪后 hostname 应 0，得到 %d err=%q out=%q", exit, errb, out)
	}
	if strings.Contains(out, "ready") {
		t.Errorf("有 -- 时 stdout 不应含 ready：%q", out)
	}
	if strings.TrimSpace(out) == "" {
		t.Errorf("hostname 应写 stdout：%q", out)
	}
}
