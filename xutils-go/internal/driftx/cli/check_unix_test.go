//go:build unix

package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"syscall"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func TestCheckFifoDoesNotBlock(t *testing.T) {
	dir := t.TempDir()
	fifo := filepath.Join(dir, "base.fifo")
	if err := syscall.Mkfifo(fifo, 0o644); err != nil {
		t.Fatal(err)
	}
	probe := bombProbe(t)
	var out, errb bytes.Buffer
	done := make(chan int, 1)
	go func() {
		done <- RunWith([]string{"--json", "--probe-version", "check", "--tools-file", filepath.Join(dir, "missing-tools.txt"), fifo}, &out, &errb, false, probe)
	}()
	var code int
	select {
	case code = <-done:
	case <-time.After(2 * time.Second):
		t.Fatal("check FIFO 阻塞")
	}
	if code != core.ExitInvalidInput {
		t.Fatalf("exit=%d out=%s err=%s", code, out.String(), errb.String())
	}
	env := decodeEnvelope(t, out.String())
	if env.Error == nil || env.Error.Code != core.CodeNotAFile {
		t.Fatalf("%+v", env.Error)
	}
	fi, err := os.Lstat(fifo)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode()&os.ModeNamedPipe == 0 {
		t.Fatalf("FIFO 被改掉：%v", fi.Mode())
	}
}

func TestCheckPermissionDenied(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Fatal("权限测试必须以普通用户运行")
	}
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	if _, _, exit := runCLIWith(syntheticProbe(), "snapshot", "--scope", "path", base); exit != 0 {
		t.Fatal(exit)
	}
	before := mustRead(t, base)
	if err := os.Chmod(base, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(base, 0o644) })
	probe := bombProbe(t)
	var out, errb bytes.Buffer
	code := RunWith([]string{"--json", "check", base}, &out, &errb, false, probe)
	if code != core.ExitPermission {
		t.Fatalf("exit=%d out=%s err=%s", code, out.String(), errb.String())
	}
	env := decodeEnvelope(t, out.String())
	if env.Error == nil || env.Error.Code != core.CodePermissionDenied {
		t.Fatalf("%+v", env.Error)
	}
	if err := os.Chmod(base, 0o644); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(mustRead(t, base), before) {
		t.Fatal("权限失败不得改基线")
	}
}
