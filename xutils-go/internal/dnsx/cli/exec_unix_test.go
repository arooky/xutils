//go:build unix

package cli

import (
	"bytes"
	"os"
	"os/exec"
	"strings"
	"sync"
	"syscall"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func TestExec_SigTermDuringLastUDPRead(t *testing.T) {
	testExecSignalDuringHold(t, "udp", syscall.SIGTERM, 143)
}

func TestExec_SigIntDuringLastUDPRead(t *testing.T) {
	testExecSignalDuringHold(t, "udp", syscall.SIGINT, 130)
}

func TestExec_SigTermDuringTCPRead(t *testing.T) {
	testExecSignalDuringHold(t, "tcp", syscall.SIGTERM, 143)
}

func TestExec_SigIntDuringTCPRead(t *testing.T) {
	testExecSignalDuringHold(t, "tcp", syscall.SIGINT, 130)
}

func testExecSignalDuringHold(t *testing.T, network string, sig os.Signal, want int) {
	t.Helper()
	bin := buildDnsx(t)
	seen := make(chan string, 8)
	var mu sync.Mutex
	var got []string
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		qname := ""
		if len(r.Question) > 0 {
			qname = r.Question[0].Name
		}
		netw := "udp"
		if w.LocalAddr() == nil || w.LocalAddr().Network() != "udp" {
			netw = "tcp"
		}
		label := netw + " " + qname
		mu.Lock()
		got = append(got, label)
		mu.Unlock()
		select {
		case seen <- label:
		default:
		}
		if strings.Contains(qname, "hold.") {
			if network == "tcp" && netw == "udp" {
				m := new(dns.Msg)
				m.SetReply(r)
				m.Truncated = true
				_ = w.WriteMsg(m)
			}
			return
		}
		dnstest.Handler(w, r)
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	args := []string{"--json", "--type", "A", "--timeout", "3s", "--server", addr}
	stdin := "hold.dnsx-stub.test\n"
	if network == "udp" {
		stdin = "dnsx-stub.test\nhold.dnsx-stub.test\ndnsx-stub.test\n"
		args = append(args, "-")
	} else {
		args = append(args, "hold.dnsx-stub.test")
	}
	cmd := exec.Command(bin, args...)
	if network == "udp" {
		cmd.Stdin = strings.NewReader(stdin)
	}
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	start := time.Now()
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	wantPrefix := network + " "
	timer := time.NewTimer(2 * time.Second)
	defer timer.Stop()
	for {
		select {
		case label := <-seen:
			if strings.HasPrefix(label, wantPrefix) && strings.Contains(label, "hold.") {
				goto signaled
			}
		case <-timer.C:
			mu.Lock()
			snap := append([]string(nil), got...)
			mu.Unlock()
			_ = cmd.Process.Kill()
			t.Fatalf("未看到 %s 静默查询：%v", network, snap)
		}
	}
signaled:
	if err := cmd.Process.Signal(sig); err != nil {
		t.Fatal(err)
	}
	waitErr := cmd.Wait()
	elapsed := time.Since(start)
	ee, ok := waitErr.(*exec.ExitError)
	if !ok || ee.ExitCode() != want {
		t.Fatalf("%s 应退出 %d，得到 %v out=%q err=%q", sig, want, waitErr, out.String(), errb.String())
	}
	if elapsed >= 2*time.Second {
		t.Fatalf("%s 不得等满 3s 超时，耗时 %s", sig, elapsed)
	}
	mu.Lock()
	snap := append([]string(nil), got...)
	mu.Unlock()
	if len(snap) == 0 || !strings.Contains(snap[len(snap)-1], "hold.") {
		t.Fatalf("取消后不得查询后项：%v", snap)
	}
}

func TestExec_BrokenStdoutBeforeStart(t *testing.T) {
	bin := buildDnsx(t)
	var queries sync.Mutex
	var n int
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		queries.Lock()
		n++
		queries.Unlock()
		dnstest.Handler(w, r)
	}
	addr, stop, err := dnstest.Listen(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	r, w, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	if err := r.Close(); err != nil {
		t.Fatal(err)
	}
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "-")
	cmd.Stdin = strings.NewReader("dnsx-stub.test\ndnsx-stub.test\n")
	cmd.Stdout = w
	var errb bytes.Buffer
	cmd.Stderr = &errb
	if err := cmd.Start(); err != nil {
		w.Close()
		t.Fatal(err)
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	waitErr := cmd.Wait()
	ee, ok := waitErr.(*exec.ExitError)
	if !ok || ee.ExitCode() != 1 {
		t.Fatalf("断管应退出 1，得到 %v stderr=%q", waitErr, errb.String())
	}
	if status, ok := cmd.ProcessState.Sys().(syscall.WaitStatus); ok && status.Signaled() {
		t.Fatalf("不得被信号杀死：%s", status.Signal())
	}
	if !strings.Contains(errb.String(), "io_error") {
		t.Fatalf("stderr=%q", errb.String())
	}
	queries.Lock()
	defer queries.Unlock()
	if n != 1 {
		t.Fatalf("写失败后不得查询第二项，queries=%d", n)
	}
}
