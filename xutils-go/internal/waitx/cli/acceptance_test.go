package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/waitx/core"
	"github.com/xutils/xutils-go/internal/waitx/output"
)

func TestWaitxRuntimeHelper(t *testing.T) {
	if os.Getenv("WAITX_RUNTIME_HELPER") != "1" {
		return
	}
	i := 0
	for i < len(os.Args) && os.Args[i] != "--" {
		i++
	}
	args := os.Args[i+1:]
	switch args[0] {
	case "alive":
		_, _ = io.Copy(io.Discard, os.Stdin)
	case "echo":
		fmt.Println("child")
	case "mark":
		f, err := os.OpenFile(args[1], os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0600)
		if err != nil {
			t.Fatal(err)
		}
		if _, err := f.WriteString("x"); err != nil {
			t.Fatal(err)
		}
		if err := f.Close(); err != nil {
			t.Fatal(err)
		}
		fmt.Println("child")
	case "slow":
		time.Sleep(150 * time.Millisecond)
		fmt.Println("child")
	case "exit7":
		os.Exit(7)
	case "cancel", "cancel-http":
		if err := prepareWaitxSignalConsole(); err != nil {
			t.Fatal(err)
		}
		argv := []string{"--json", "--once", "--timeout", "15s"}
		if args[2] == "invert" {
			argv = append(argv, "--invert")
		}
		var pc net.PacketConn
		httpStarted := make(chan struct{})
		if args[0] == "cancel-http" {
			srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				_, _ = io.WriteString(w, "ready")
				w.(http.Flusher).Flush()
				close(httpStarted)
				<-r.Context().Done()
			}))
			defer srv.Close()
			argv = append(argv, "--contains", "ready", "http", srv.URL)
		} else {
			var err error
			pc, err = net.ListenPacket("udp4", "127.0.0.1:0")
			if err != nil {
				t.Fatal(err)
			}
			defer pc.Close()
			argv = append(argv, "udp", pc.LocalAddr().String())
		}
		argv = append(argv, "--", os.Args[0], "-test.run=^TestWaitxRuntimeHelper$", "--", "echo")
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, args[1], argv...)
		configureWaitxSignalProcess(cmd)
		var stdout, stderr bytes.Buffer
		cmd.Stdout, cmd.Stderr = &stdout, &stderr
		if err := cmd.Start(); err != nil {
			t.Fatal(err)
		}
		if pc != nil {
			_ = pc.SetReadDeadline(time.Now().Add(2 * time.Second))
			if _, _, err := pc.ReadFrom(make([]byte, 8)); err != nil {
				t.Fatal(err)
			}
		} else {
			select {
			case <-httpStarted:
			case <-time.After(2 * time.Second):
				t.Fatal("未收到 HTTP 探测")
			}
		}
		started := time.Now()
		want, err := sendWaitxSignal(cmd.Process, args[3])
		if err != nil {
			t.Fatal(err)
		}
		err = cmd.Wait()
		ee, exited := err.(*exec.ExitError)
		if !exited || ee.ExitCode() != want || time.Since(started) > 2*time.Second {
			t.Fatalf("信号退出：err=%v stdout=%q stderr=%q elapsed=%s want=%d", err, stdout.String(), stderr.String(), time.Since(started), want)
		}
		var env output.Envelope
		if err := json.Unmarshal(stdout.Bytes(), &env); err != nil || env.OK || env.Result == nil || env.Result.Satisfied || env.Result.Exec != nil || strings.Contains(stderr.String(), "child") {
			t.Fatalf("取消不得成功或 spawn：env=%+v err=%v stderr=%q", env, err, stderr.String())
		}
		fmt.Printf("cancel %s %s exit=%d elapsed=%s\n", args[2], args[3], want, time.Since(started))
	default:
		t.Fatalf("未知测试辅助模式 %q", args[0])
	}
	os.Exit(0)
}

func TestOptimizedBinaryAcceptance(t *testing.T) {
	if os.Getenv("WAITX_TEST_BINARY") == "" {
		t.Skip("优化产物门禁须显式传 WAITX_TEST_BINARY，不以临时调试构建代替")
	}
	bin := buildWaitx(t)
	dir := t.TempDir()
	helper := filepath.Join(dir, "wxv"+filepath.Ext(os.Args[0]))
	data, err := os.ReadFile(os.Args[0])
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(helper, data, 0o755); err != nil {
		t.Fatal(err)
	}
	helperArgv := func(mode string) []string {
		return []string{helper, "-test.run=^TestWaitxRuntimeHelper$", "--", mode}
	}
	alive := exec.Command(helper, helperArgv("alive")[1:]...)
	alive.Env = append(os.Environ(), "WAITX_RUNTIME_HELPER=1")
	stdin, err := alive.StdinPipe()
	if err != nil {
		t.Fatal(err)
	}
	if err := alive.Start(); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = stdin.Close(); _ = alive.Wait() })
	exited := exec.Command(helper, helperArgv("echo")[1:]...)
	exited.Env = alive.Env
	if err := exited.Run(); err != nil {
		t.Fatal(err)
	}
	missingPID := strconv.Itoa(exited.Process.Pid)

	run := func(t *testing.T, argv []string, want int, jsonMode bool, child bool) output.Envelope {
		t.Helper()
		ctx, cancel := context.WithTimeout(context.Background(), 6*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, bin, argv...)
		cmd.Dir = dir
		cmd.Env = append(os.Environ(), "WAITX_RUNTIME_HELPER=1", "NO_COLOR=1")
		var out, errb bytes.Buffer
		cmd.Stdout, cmd.Stderr = &out, &errb
		err := cmd.Run()
		code := 0
		if err != nil {
			if ee, ok := err.(*exec.ExitError); ok {
				code = ee.ExitCode()
			} else {
				t.Fatal(err)
			}
		}
		t.Logf("argv=%q exit=%d stdout=%q stderr=%q", argv, code, out.String(), errb.String())
		if strings.Contains(out.String()+errb.String(), "synthetic-waitx-password") {
			t.Fatal("产物输出不得包含合成密码")
		}
		if code != want || ctx.Err() != nil || strings.Contains(out.String()+errb.String(), "\x1b[") {
			t.Fatalf("退出码/墙钟/颜色：want=%d got=%d err=%v", want, code, ctx.Err())
		}
		var env output.Envelope
		if jsonMode {
			if err := json.Unmarshal(out.Bytes(), &env); err != nil || env.Version != core.Version || env.Tool != "waitx" || env.Command != "waitx" || env.OK != (want == 0) {
				t.Fatalf("机器轨不符合契约：%+v err=%v", env, err)
			}
			if want != 0 && env.Error == nil {
				t.Fatal("非成功应带 error")
			}
			if child && (!strings.Contains(errb.String(), "child") || env.Result == nil || env.Result.Exec == nil || env.Result.Exec.ExitCode != 0) {
				t.Fatal("JSON 子进程输出应走 stderr 并保留 exec")
			}
		} else if want == 0 {
			if child {
				if strings.Contains(strings.Join(argv, " "), "-- hostname") {
					if strings.TrimSpace(out.String()) == "" || strings.Contains(out.String(), "ready") {
						t.Fatal("hostname stdout 契约")
					}
				} else if strings.TrimSpace(out.String()) != "child" {
					t.Fatal("子进程 stdout 不应夹带 ready 行")
				}
			} else if !strings.Contains(out.String(), "ready") {
				t.Fatal("人类轨缺 ready")
			}
		} else if out.Len() != 0 {
			t.Fatal("人类错误 stdout 应为空")
		}
		if strings.Contains(" "+strings.Join(argv, " ")+" ", " -q ") && errb.Len() != 0 {
			t.Fatal("quiet 应抑制进度和 verbose")
		}
		if !child && strings.Contains(out.String()+errb.String(), "child") {
			t.Fatal("未就绪不应执行子进程")
		}
		return env
	}

	file := filepath.Join(dir, "中文 ready.txt")
	if err := os.WriteFile(file, []byte("ready\r\nline\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go func() {
		for {
			c, err := ln.Accept()
			if err != nil {
				return
			}
			_ = c.Close()
		}
	}()
	closed, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	closedTCP := closed.Addr().String()
	_ = closed.Close()
	const password = "synthetic-waitx-password"
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/bad":
			w.WriteHeader(503)
		case "/auth":
			u, p, ok := r.BasicAuth()
			if !ok || u != "waitx" || p != password || r.Method != "HEAD" || strings.Join(r.Header.Values("X-Waitx"), ",") != "1,2" {
				w.WriteHeader(401)
			}
		default:
			_, _ = io.WriteString(w, "ready\r\nline\n")
		}
	}))
	defer srv.Close()
	udp, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer udp.Close()
	go func() {
		buf := make([]byte, 8)
		for {
			n, from, err := udp.ReadFrom(buf)
			if err != nil {
				return
			}
			_, _ = udp.WriteTo(buf[:n], from)
		}
	}()
	closedUDP, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	udpAddr := closedUDP.LocalAddr().String()
	_ = closedUDP.Close()
	targets := []struct{ kind, ready, unready string }{
		{"file", file, filepath.Join(dir, "missing")},
		{"tcp", ln.Addr().String(), closedTCP},
		{"http", srv.URL, srv.URL + "/bad"},
		{"pid", missingPID, strconv.Itoa(alive.Process.Pid)},
		{"name", filepath.Base(helper), "wxv-does-not-exist"},
		{"udp", udp.LocalAddr().String(), udpAddr},
	}
	if core.AFUNIXSupported() {
		sock := filepath.Join(dir, "w.sock")
		ul, err := net.Listen("unix", sock)
		if err != nil {
			t.Fatal(err)
		}
		defer ul.Close()
		go func() {
			for {
				c, err := ul.Accept()
				if err != nil {
					return
				}
				_ = c.Close()
			}
		}()
		targets = append(targets, struct{ kind, ready, unready string }{"unix", sock, filepath.Join(dir, "missing.sock")})
	} else {
		t.Log("PLATFORM_LIMIT AF_UNIX unsupported；另验 exit=3/unsupported_platform")
		env := run(t, []string{"--json", "--once", "unix", "missing.sock"}, 3, true, false)
		if env.Result != nil || env.Error.Code != core.CodeUnsupportedPlatform {
			t.Fatal("unsupported_platform 契约")
		}
	}
	for _, target := range targets {
		t.Run(target.kind, func(t *testing.T) {
			for _, jsonMode := range []bool{false, true} {
				prefix := []string{"--once", "--timeout", "200ms"}
				if jsonMode {
					prefix = append(prefix, "--json")
				}
				for _, c := range []struct {
					target string
					invert bool
					want   int
				}{
					{target.ready, false, 0}, {target.unready, false, 1}, {target.ready, true, 1}, {target.unready, true, 0},
				} {
					argv := append(append([]string(nil), prefix...), target.kind, c.target)
					if c.invert {
						argv = append([]string{"--invert"}, argv...)
					}
					env := run(t, argv, c.want, jsonMode, false)
					if jsonMode && (env.Result == nil || env.Result.Kind != target.kind || env.Result.Satisfied != (c.want == 0) || env.Result.Attempts != 1) {
						t.Fatal("探测快照")
					}
					argv = append(argv, "--")
					argv = append(argv, helperArgv("echo")...)
					run(t, argv, c.want, jsonMode, c.want == 0)
				}
			}
			run(t, []string{"--json", "--timeout", "30ms", "--interval", "10ms", target.kind, target.unready}, 124, true, false)
		})
	}
	for _, tc := range []struct {
		name string
		args []string
		want int
	}{
		{"total", []string{"--json", "--invert", "--timeout", "200ms"}, 124},
		{"total_text", []string{"--invert", "--timeout", "200ms"}, 124},
		{"probe", []string{"--json", "--invert", "--timeout", "3s", "--interval", "100ms"}, 0},
		{"unlimited", []string{"--json", "--invert", "--timeout", "0", "--interval", "100ms"}, 0},
		{"once", []string{"--json", "--once", "--timeout", "100ms"}, 1},
		{"once_invert", []string{"--json", "--once", "--invert", "--timeout", "100ms"}, 0},
	} {
		t.Run("silent_udp_"+tc.name, func(t *testing.T) {
			// 保持端口绑定但不回复，排除关闭端口的 ICMP 拒绝。
			silent, err := net.ListenPacket("udp4", "127.0.0.1:0")
			if err != nil {
				t.Fatal(err)
			}
			defer silent.Close()
			marker := filepath.Join(t.TempDir(), "执行次数")
			args := append(tc.args, "udp", silent.LocalAddr().String(), "--")
			args = append(args, helperArgv("mark")...)
			jsonMode := tc.args[0] == "--json"
			env := run(t, append(args, marker), tc.want, jsonMode, tc.want == 0)
			_ = silent.SetReadDeadline(time.Now().Add(time.Second))
			if n, _, err := silent.ReadFrom(make([]byte, 8)); err != nil || n != 0 {
				t.Fatalf("未收到空探测包：n=%d err=%v", n, err)
			}
			data, err := os.ReadFile(marker)
			if tc.want == 0 {
				if err != nil || string(data) != "x" {
					t.Fatalf("应执行一次：%q err=%v", data, err)
				}
			} else if !os.IsNotExist(err) {
				t.Fatalf("不应执行：%q err=%v", data, err)
			}
			if jsonMode {
				r := env.Result
				if r == nil || r.Attempts != 1 || r.LastMessage != "timeout" || r.Satisfied != (tc.want == 0) || (r.Exec != nil) != r.Satisfied {
					t.Fatalf("静默 UDP 快照：%+v", r)
				}
				if tc.want == 124 && env.Error.Code != core.CodeTimeout || tc.want == 1 && env.Error.Code != core.CodeNotReady {
					t.Fatalf("错误类型：%+v", env.Error)
				}
			}
		})
	}
	t.Run("help_examples", func(t *testing.T) {
		out, err := exec.Command(bin, "--help").Output()
		if err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(dir, "ready.txt"), []byte("ready"), 0o600); err != nil {
			t.Fatal(err)
		}
		n := 0
		_, examples, found := strings.Cut(string(out), "示例：")
		if !found {
			t.Fatal("帮助缺示例段")
		}
		// shell重定向由TestCurrentHelpExamplesRun真实写文件验证，不能作为程序argv。
		examples, _, _ = strings.Cut(examples, "\n补全：")
		for _, line := range strings.Split(examples, "\n") {
			if !strings.HasPrefix(line, "  waitx ") {
				continue
			}
			argv := strings.Fields(strings.TrimPrefix(line, "  waitx "))
			want, child, jsonMode := 0, false, false
			if strings.Contains(line, "tcp ") || strings.Contains(line, " http ") || strings.Contains(line, " name ") || strings.Contains(line, " udp ") || strings.Contains(line, " unix ") {
				want = 1
			}
			if strings.Contains(line, "--invert") {
				want = 0
			}
			if strings.HasSuffix(strings.TrimSpace(line), "--invert --once file .") {
				want = 1
			}
			if len(argv) >= 3 && argv[len(argv)-2] == "pid" && argv[len(argv)-1] != "999999" {
				argv[len(argv)-1] = strconv.Itoa(alive.Process.Pid)
				want = 1
				t.Log("帮助自身 PID 示例使用仍存活的自建进程替代已退出的 help 进程")
			}
			if strings.Contains(line, " unix ") && !core.AFUNIXSupported() {
				want = 3
			}
			if strings.Contains(line, "--json") {
				jsonMode = true
			}
			if strings.Contains(line, "-- hostname") {
				child = true
			}
			if strings.Contains(line, "999999") {
				argv[len(argv)-1] = missingPID
			}
			run(t, argv, want, jsonMode, child)
			n++
		}
		if n != 4 {
			t.Fatalf("帮助示例数量：%d", n)
		}
	})
	t.Run("content_headers_credentials", func(t *testing.T) {
		for _, target := range []struct{ kind, value string }{{"file", file}, {"http", srv.URL}} {
			for _, text := range []string{"ready\r\n", "line\n"} {
				run(t, []string{"--json", "--once", "--contains", text, target.kind, target.value}, 0, true, false)
			}
			run(t, []string{"--json", "--once", "--contains", "ready\n", target.kind, target.value}, 1, true, false)
		}
		for _, prefix := range [][]string{nil, {"--json"}, {"-vv"}, {"--json", "-vv"}} {
			argv := append(append([]string(nil), prefix...), "--once", "--method", "HEAD", "--header", "X-Waitx:1", "--header", "X-Waitx:2", "--user", "waitx:"+password, "http", srv.URL+"/auth")
			run(t, argv, 0, strings.Contains(strings.Join(prefix, " "), "--json"), false)
			argv = append(append([]string(nil), prefix...), "--once", "--user", "waitx:"+password, "http", srv.URL+"/auth")
			run(t, argv, 1, strings.Contains(strings.Join(prefix, " "), "--json"), false)
			argv = append(append([]string(nil), prefix...), "--once", "--user", ":"+password, "http", srv.URL)
			run(t, argv, 3, strings.Contains(strings.Join(prefix, " "), "--json"), false)
			argv = append(append([]string(nil), prefix...), "--once", "--user", password, "http", srv.URL)
			run(t, argv, 3, strings.Contains(strings.Join(prefix, " "), "--json"), false)
		}
	})
	t.Run("exec_and_arguments", func(t *testing.T) {
		run(t, []string{"--json", "--once", "file", file, "--", "wxv-command-does-not-exist"}, 127, true, false)
		bad := filepath.Join(dir, "bad"+filepath.Ext(helper))
		if err := os.WriteFile(bad, []byte("invalid executable"), 0o755); err != nil {
			t.Fatal(err)
		}
		run(t, []string{"--json", "--once", "file", file, "--", bad}, 126, true, false)
		argv := append([]string{"--json", "--once", "file", file, "--"}, helperArgv("exit7")...)
		run(t, argv, 7, true, false)
		argv = append([]string{"--json", "--timeout", "20ms", "file", file, "--"}, helperArgv("slow")...)
		run(t, argv, 0, true, true)
		run(t, []string{"--json", "--method", "POST", "http", srv.URL}, 2, true, false)
		run(t, []string{"--json", "--header", "no-colon", "http", srv.URL}, 3, true, false)
		run(t, []string{"--json", "--user", "waitx:" + password, "file", file}, 2, true, false)
		run(t, []string{"-q", "-vv", "--once", "file", file}, 0, false, false)
	})
	for _, sig := range waitxRuntimeSignals() {
		for _, invert := range []string{"normal", "invert"} {
			for _, mode := range []string{"cancel", "cancel-http"} {
				t.Run(mode+"_"+sig+"_"+invert, func(t *testing.T) {
					ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
					defer cancel()
					cmd := exec.CommandContext(ctx, helper, "-test.run=^TestWaitxRuntimeHelper$", "--", mode, bin, invert, sig)
					cmd.Env = append(os.Environ(), "WAITX_RUNTIME_HELPER=1")
					out, err := cmd.CombinedOutput()
					if err != nil {
						t.Fatalf("隔离信号辅助进程：%v %s", err, out)
					}
					t.Log(string(out))
				})
			}
		}
	}
}
