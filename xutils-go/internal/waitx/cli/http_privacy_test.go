package cli

import (
	"bytes"
	"context"
	"net/http"
	"net/http/httptest"
	"os/exec"
	"strings"
	"testing"
	"time"
)

func TestHTTPURLPasswordDoesNotReachOutput(t *testing.T) {
	bin := buildWaitx(t)
	run := func(args ...string) (string, string, int) {
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, bin, args...)
		var out, errb bytes.Buffer
		cmd.Stdout = &out
		cmd.Stderr = &errb
		err := cmd.Run()
		code := 0
		if ctx.Err() != nil {
			t.Fatal(ctx.Err())
		}
		if err != nil {
			if ee, ok := err.(*exec.ExitError); ok {
				code = ee.ExitCode()
			} else {
				t.Fatal(err)
			}
		}
		return out.String(), errb.String(), code
	}
	const password = "synthetic-waitx-url-password-583a"
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		user, pass, ok := r.BasicAuth()
		if !ok || user != "waitx" || pass != password {
			t.Error("请求认证被显示脱敏错误改变")
		}
		if r.URL.Path == "/slow" {
			<-r.Context().Done()
			return
		}
		if r.URL.Path == "/fail" {
			w.WriteHeader(503)
			return
		}
		w.WriteHeader(200)
	}))
	defer server.Close()
	target := strings.Replace(server.URL, "http://", "http://waitx:"+password+"@", 1)
	for _, prefix := range [][]string{nil, {"-v"}, {"-vv"}, {"--json"}} {
		args := append(append([]string{}, prefix...), "--once", "http", target)
		out, err, code := run(args...)
		if code != 0 || strings.Contains(out+err, password) {
			t.Fatalf("URL密码泄露或任务失败：prefix=%q code=%d stdout=%s stderr=%s", prefix, code, out, err)
		}
		for _, path := range []string{"/fail", "/slow"} {
			args = append(append([]string{}, prefix...), "--timeout", "40ms", "http", target+path)
			out, err, code = run(args...)
			if code != 124 || strings.Contains(out+err, password) {
				t.Fatalf("失败/超时路径泄露：path=%s code=%d stdout=%s stderr=%s", path, code, out, err)
			}
		}
	}
	for _, prefix := range [][]string{nil, {"--json"}} {
		args := append(append([]string{}, prefix...), "--once", "http", "http://waitx:"+password+"%zz@localhost/")
		out, err, code := run(args...)
		if code != 3 || strings.Contains(out+err, password) {
			t.Fatalf("坏URL错误泄露密码：code=%d stdout=%s stderr=%s", code, out, err)
		}
		args = append(append([]string{}, prefix...), "--once", "--header", "Authorization Bearer "+password, "http", server.URL)
		out, err, code = run(args...)
		if code != 3 || strings.Contains(out+err, password) {
			t.Fatalf("请求头格式错误泄露值：code=%d stdout=%s stderr=%s", code, out, err)
		}
	}
}
