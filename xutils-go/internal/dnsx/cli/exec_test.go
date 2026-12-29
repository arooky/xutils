package cli

import (
	"bytes"
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func buildDnsx(t *testing.T) string {
	t.Helper()
	if bin := os.Getenv("DNSX_TEST_BINARY"); bin != "" {
		if _, err := os.Stat(bin); err != nil {
			t.Fatal(err)
		}
		return bin
	}
	goBin, err := exec.LookPath("go")
	if err != nil {
		t.Skipf("PATH 中无 go：%v", err)
	}
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	modRoot := filepath.Join(cwd, "..", "..", "..")
	name := "dnsx"
	if runtime.GOOS == "windows" {
		name = "dnsx.exe"
	}
	binPath := filepath.Join(t.TempDir(), name)
	cmd := exec.Command(goBin, "build", "-o", binPath, "./cmd/dnsx")
	cmd.Dir = modRoot
	env := make([]string, 0, len(os.Environ())+1)
	for _, e := range os.Environ() {
		if strings.HasPrefix(strings.ToUpper(e), "CGO_ENABLED=") {
			continue
		}
		env = append(env, e)
	}
	cmd.Env = append(env, "CGO_ENABLED=0")
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go build 失败：%v\n%s", err, out)
	}
	return binPath
}

func TestExec_PrecheckPipes(t *testing.T) {
	bin := buildDnsx(t)
	var queries atomic.Int32
	addr, stop, err := dnstest.Listen(func(w dns.ResponseWriter, r *dns.Msg) {
		queries.Add(1)
		dnstest.Handler(w, r)
	})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)
	for _, c := range precheckCases() {
		for _, jsonMode := range []bool{false, true} {
			for _, broken := range []bool{false, true} {
				mode := "human"
				if jsonMode {
					mode = "json"
				}
				if broken {
					mode += " closed"
				} else {
					mode += " open"
				}
				t.Run(c.name+"/"+mode, func(t *testing.T) {
					args := append([]string(nil), c.args...)
					// 保留缺 --server 的校验；其余可用服务器全部指向本次桩。
					hasServer := false
					for i, a := range args {
						if a == "--server" {
							hasServer = true
						}
						if a == "127.0.0.1" {
							args[i] = addr
						}
					}
					if !hasServer && c.name != "compare" && c.name != "ttl" {
						args = append([]string{"--server", addr}, args...)
					}
					if jsonMode {
						args = append([]string{"--json"}, args...)
					}
					ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
					defer cancel()
					cmd := exec.CommandContext(ctx, bin, args...)
					// 不写入也不关闭 stdin 的写端，误读 stdin 会触发期限而不是静默通过。
					inR, inW, err := os.Pipe()
					if err != nil {
						t.Fatal(err)
					}
					defer inR.Close()
					defer inW.Close()
					cmd.Stdin = inR
					var out, errb bytes.Buffer
					cmd.Stdout = &out
					cmd.Stderr = &errb
					if broken {
						r, w, err := os.Pipe()
						if err != nil {
							t.Fatal(err)
						}
						if err := r.Close(); err != nil {
							t.Fatal(err)
						}
						defer w.Close()
						cmd.Stdout = w
					}
					err = cmd.Run()
					t.Logf("args=%q exit=%d stdout=%q stderr=%q", args, cmd.ProcessState.ExitCode(), out.String(), errb.String())
					if ctx.Err() != nil {
						t.Fatalf("前置错误不应读取 stdin：%v", ctx.Err())
					}
					want := c.code
					if jsonMode && broken {
						want = 1
					}
					ee, ok := err.(*exec.ExitError)
					if !ok || ee.ExitCode() != want {
						t.Fatalf("exit=%v want=%d stdout=%q stderr=%q", err, want, out.String(), errb.String())
					}
					if !strings.Contains(errb.String(), diagnosticFragment(c.frag)) || strings.Contains(errb.String(), "io_error") != (jsonMode && broken) {
						t.Fatalf("stderr=%q", errb.String())
					}
					if jsonMode && !broken {
						env := mustOneEnvelope(t, out.String())
						if env.OK || env.Result != nil || env.Error == nil {
							t.Fatalf("env=%+v", env)
						}
					} else if out.Len() != 0 {
						t.Fatalf("stdout=%q", out.String())
					}
					if queries.Load() != 0 {
						t.Fatalf("前置错误发出了 DNS：%d", queries.Load())
					}
				})
			}
		}
	}
}

func TestExec_Version(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--version")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("--version 应以退出码 0 结束：%v", err)
	}
	if got := strings.TrimSpace(out.String()); got != "dnsx 0.14.0" {
		t.Errorf("--version = %q", got)
	}
}

func TestExec_Localhost(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "localhost")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("localhost 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), "elapsed:") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_TypeMXStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "MX", "--server", addr, "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 MX 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"MX"`) || !strings.Contains(out.String(), "mail.dnsx-stub.test.") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_BadServer(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--server", "bad server", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("非法 --server 应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 3 {
		t.Fatalf("期望退出码 3：%v", err)
	}
}

func TestExec_ServerStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩查询应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"192.0.2.1"`) || !strings.Contains(out.String(), addr) {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_CompareWithoutServer(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--compare-system", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("无 --server 比较应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 2 {
		t.Fatalf("期望退出码 2：%v", err)
	}
}

func TestExec_RepeatOne(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--repeat", "1", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("非法 --repeat 应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 3 {
		t.Fatalf("期望退出码 3：%v", err)
	}
}

func TestExec_RepeatStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "--repeat", "2", "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --repeat 2 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"attempts"`) || !strings.Contains(out.String(), `"match": true`) {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_TTLWithoutServer(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--ttl", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("无 --server 却 --ttl 应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 2 {
		t.Fatalf("期望退出码 2：%v", err)
	}
}

func TestExec_TTLStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "--ttl", "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --ttl 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"ttl"`) || !strings.Contains(out.String(), "300") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_PTRStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "PTR", "--server", addr, "127.0.0.1")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --type PTR 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"PTR"`) || !strings.Contains(out.String(), "localhost.") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_SOAStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "SOA", "--server", addr, "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --type SOA 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	s := out.String()
	if !strings.Contains(s, `"SOA"`) || !strings.Contains(s, dnstest.StubSOAMname) || !strings.Contains(s, `"serial"`) {
		t.Errorf("stdout=%q", s)
	}
}

func TestExec_StdinBatchLocalhost(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--type", "A", "-")
	cmd.Stdin = strings.NewReader("localhost\n")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("stdin localhost 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), "localhost") || !strings.Contains(out.String(), "elapsed:") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_StdinBatchNXStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "-")
	cmd.Stdin = strings.NewReader("nx.dnsx-stub.test\n")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	err := cmd.Run()
	code := 0
	if err != nil {
		ee, ok := err.(*exec.ExitError)
		if !ok {
			t.Fatalf("启动失败：%v", err)
		}
		code = ee.ExitCode()
	}
	if code != 4 {
		t.Fatalf("桩 NXDOMAIN 应 4，得到 %d out=%q err=%q", code, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), "nx.dnsx-stub.test") || !strings.Contains(out.String(), "not_found") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_StdinUnicodeSpaceQueriesNothing(t *testing.T) {
	bin := buildDnsx(t)
	var queries atomic.Int32
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		queries.Add(1)
		dnstest.Handler(w, r)
	}
	addr, stop, err := dnstest.Listen(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "-")
	cmd.Stdin = strings.NewReader("ok.test\nbad\u00a0name\n")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	err = cmd.Run()
	code := 0
	if err != nil {
		ee, ok := err.(*exec.ExitError)
		if !ok {
			t.Fatalf("启动失败：%v", err)
		}
		code = ee.ExitCode()
	}
	if code != 3 {
		t.Fatalf("坏末行应 3，得到 %d out=%q err=%q", code, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"result": null`) || !strings.Contains(out.String(), "第 2 行") {
		t.Fatalf("stdout=%q", out.String())
	}
	if queries.Load() != 0 {
		t.Fatalf("坏末行不得查询，queries=%d", queries.Load())
	}
}

func TestExec_StubTimeoutStill124(t *testing.T) {
	bin := buildDnsx(t)
	h := func(dns.ResponseWriter, *dns.Msg) {}
	addr, stop, err := dnstest.Listen(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)
	cmd := exec.Command(bin, "--timeout", "400ms", "--type", "A", "--server", addr, "hold.dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	start := time.Now()
	err = cmd.Run()
	elapsed := time.Since(start)
	ee, ok := err.(*exec.ExitError)
	if !ok || ee.ExitCode() != 124 {
		t.Fatalf("静默桩应 124，得到 %v out=%q err=%q", err, out.String(), errb.String())
	}
	if elapsed < 200*time.Millisecond || elapsed > 2*time.Second {
		t.Fatalf("超时应接近 400ms，耗时 %s", elapsed)
	}
}

func TestExec_RepeatTimeoutRecords(t *testing.T) {
	bin := buildDnsx(t)
	for _, tc := range []struct {
		name             string
		repeat, answered int
	}{
		{"首轮超时", 3, 0},
		{"首轮成功后超时并压缩尾段", 20, 1},
	} {
		t.Run(tc.name, func(t *testing.T) {
			var queries atomic.Int32
			addr, stop, err := dnstest.Listen(func(w dns.ResponseWriter, r *dns.Msg) {
				if int(queries.Add(1)) <= tc.answered {
					dnstest.Handler(w, r)
				}
			})
			if err != nil {
				t.Fatal(err)
			}
			t.Cleanup(stop)
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, bin, "--json", "--type", "A", "--server", addr,
				"--repeat", strconv.Itoa(tc.repeat), "--timeout", "400ms", dnstest.StubName)
			var stdout, stderr bytes.Buffer
			cmd.Stdout, cmd.Stderr = &stdout, &stderr
			exit, ok := cmd.Run().(*exec.ExitError)
			if !ok || exit.ExitCode() != 124 || stderr.Len() != 0 || int(queries.Load()) != tc.answered+1 {
				t.Fatalf("退出 %v，查询 %d 次，stdout=%q stderr=%q", exit, queries.Load(), stdout.String(), stderr.String())
			}
			env := mustOneEnvelope(t, stdout.String())
			r := env.Result
			if env.OK || env.Error == nil || env.Error.Code != "timeout" || r == nil ||
				r.Match == nil || *r.Match || len(r.Attempts) != tc.repeat ||
				r.RepeatSummary == nil || r.Requested != tc.repeat || r.Completed != tc.answered || r.WithRecords != tc.answered ||
				r.Records == nil || len(r.Records) != tc.answered {
				t.Fatal(stdout.String())
			}
			for i, a := range r.Attempts {
				want := "not_started"
				if i < tc.answered {
					want = "completed"
				} else if i == tc.answered {
					want = "timeout"
				}
				if a.Status != want {
					t.Fatalf("第 %d 项状态应为 %s：%s", i+1, want, stdout.String())
				}
				if i < tc.answered {
					if len(a.Records) != 1 || a.Records[0].Value != "192.0.2.1" || a.Records[0] != r.Records[0] {
						t.Fatal(stdout.String())
					}
				} else if a.Records == nil || len(a.Records) != 0 {
					t.Fatalf("第 %d 项应为空数组：%s", i+1, stdout.String())
				}
			}
		})
	}
}
