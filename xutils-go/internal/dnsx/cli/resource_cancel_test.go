package cli

import (
	"bytes"
	"context"
	"fmt"
	"github.com/miekg/dns"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestDnsxResourceCancellationHelper(t *testing.T) {
	if os.Getenv("DNSX_RESOURCE_CANCEL_HELPER") != "1" {
		return
	}
	index := 0
	for index < len(os.Args) && os.Args[index] != "--" {
		index++
	}
	args := os.Args[index+1:]
	bin, phase, signalName := args[0], args[1], args[2]
	if err := prepareDnsxSignalConsole(); err != nil {
		t.Fatal(err)
	}
	queried := make(chan struct{}, 1)
	addr, stop, err := dnstest.Listen(func(w dns.ResponseWriter, r *dns.Msg) {
		select {
		case queried <- struct{}{}:
		default:
		}
		dnstest.Handler(w, r)
	})
	if err != nil {
		t.Fatal(err)
	}
	defer stop()
	root := t.TempDir()
	argv := []string{"--server", addr, "--type", "A", "--timeout", "20ms", "--repeat", "9223372036854775807", "--json", "dnsx-stub.test"}
	if phase == "query" {
		argv = []string{"--server", addr, "--type", "A", "--timeout", "10s", "--repeat", "9223372036854775807", "--json", dnstest.SlowName}
	}
	if phase == "read" {
		argv = []string{"--server", addr, "--type", "A", "--jobs", "4", "--json", "-"}
	}
	cmd := exec.Command(bin, argv...)
	configureDnsxSignalProcess(cmd)
	cmd.Env = append(os.Environ(), "TMPDIR="+root, "TEMP="+root, "TMP="+root)
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	var publishRead, publishWrite *os.File
	if strings.HasPrefix(phase, "publish") {
		publishRead, publishWrite, err = os.Pipe()
		if err != nil {
			t.Fatal(err)
		}
		defer publishRead.Close()
		defer publishWrite.Close()
		cmd.Stdout = publishWrite
		argv = []string{"--server", addr, "--type", "A", "--timeout", "20ms", "--repeat", "1000000", "--json", "dnsx-stub.test"}
		cmd.Args = append([]string{bin}, argv...)
		if phase == "publish-human" {
			filtered := []string{bin}
			for _, arg := range argv {
				if arg != "--json" {
					filtered = append(filtered, arg)
				}
			}
			cmd.Args = filtered
			cmd.Stderr = publishWrite
		}
	}
	if phase == "read" {
		r, w, e := os.Pipe()
		if e != nil {
			t.Fatal(e)
		}
		defer r.Close()
		defer w.Close()
		cmd.Stdin = r
		go func() { _, _ = w.Write([]byte(strings.Repeat("dnsx-stub.test\n", 10000))) }()
	}
	if err = cmd.Start(); err != nil {
		t.Fatal(err)
	}
	defer cmd.Process.Kill()
	done := make(chan error, 1)
	go func() { done <- cmd.Wait() }()
	ready := false
	var firstPublished chan error
	if strings.HasPrefix(phase, "publish") {
		firstPublished = make(chan error, 1)
		go func() {
			var one [1]byte
			if phase != "publish-human" {
				_, e := publishRead.Read(one[:])
				firstPublished <- e
				return
			}
			var prefix bytes.Buffer
			for prefix.Len() < 4096 {
				_, e := publishRead.Read(one[:])
				if e != nil {
					firstPublished <- e
					return
				}
				prefix.WriteByte(one[0])
				if strings.Contains(prefix.String(), "attempt 1:") {
					firstPublished <- nil
					return
				}
			}
			firstPublished <- fmt.Errorf("未观察到人读发布前缀")
		}()
	}
	deadline := time.Now().Add(5 * time.Second)
	for !ready {
		if strings.HasPrefix(phase, "publish") {
			select {
			case e := <-firstPublished:
				if e != nil {
					t.Fatal(e)
				}
				ready = true
			default:
			}
		} else if phase == "query" {
			select {
			case <-queried:
				ready = true
			default:
			}
		} else {
			pattern := "result-*"
			if phase == "read" {
				pattern = "records.bin"
			}
			files, _ := filepath.Glob(filepath.Join(root, "dnsx-private-*", pattern))
			for _, file := range files {
				if info, e := os.Stat(file); e == nil && info.Size() > 0 {
					ready = true
				}
			}
		}
		if ready {
			break
		}
		select {
		case e := <-done:
			t.Fatalf("取消前退出：%v %q %q", e, stdout.String(), stderr.String())
		default:
		}
		if time.Now().After(deadline) {
			t.Fatal("受控阶段未就绪")
		}
		time.Sleep(time.Millisecond)
	}
	started := time.Now()
	if strings.HasPrefix(phase, "publish") {
		time.Sleep(20 * time.Millisecond)
	}
	want, e := sendDnsxSignal(cmd.Process, signalName)
	if e != nil {
		t.Fatal(e)
	}
	select {
	case e := <-done:
		x, ok := e.(*exec.ExitError)
		if !ok || x.ExitCode() != want {
			t.Fatalf("退出%v stdout=%q stderr=%q", e, stdout.String(), stderr.String())
		}
	case <-time.After(2 * time.Second):
		t.Fatal("资源阶段取消超过2秒")
	}
	if stdout.Len() != 0 {
		t.Fatal("取消前发布了不完整业务结果")
	}
	entries, e := os.ReadDir(root)
	if e != nil || len(entries) != 0 {
		t.Fatalf("取消后私有暂存未清理：%v %v", entries, e)
	}
	fmt.Printf("phase=%s signal=%s exit=%d elapsed=%s temporaryLeftovers=0 publishStarted=%t\n", phase, signalName, want, time.Since(started), strings.HasPrefix(phase, "publish"))
}

func TestActualCancellationDuringReadQueryAndPreparation(t *testing.T) {
	bin := buildDnsx(t)
	for _, phase := range []string{"read", "query", "stage", "publish", "publish-human"} {
		for _, name := range dnsxRuntimeSignals() {
			t.Run(phase+"/"+name, func(t *testing.T) {
				ctx, cancel := context.WithTimeout(context.Background(), 12*time.Second)
				defer cancel()
				cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestDnsxResourceCancellationHelper$", "-test.v", "--", bin, phase, name)
				cmd.Env = append(os.Environ(), "DNSX_RESOURCE_CANCEL_HELPER=1")
				b, e := cmd.CombinedOutput()
				if e != nil || ctx.Err() != nil {
					t.Fatalf("%v context=%v\n%s", e, ctx.Err(), b)
				}
				t.Logf("%s", b)
			})
		}
	}
}
