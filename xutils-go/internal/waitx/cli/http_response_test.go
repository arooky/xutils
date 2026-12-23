package cli

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/output"
)

func TestHTTPExecutionRequiresDecisiveResult(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/short":
			w.Header().Set("Content-Length", "100")
		case "/unavailable":
			w.Header().Set("Content-Length", "100")
			w.WriteHeader(http.StatusServiceUnavailable)
		}
		_, _ = w.Write([]byte("ready"))
	}))
	defer srv.Close()
	t.Setenv("WAITX_RUNTIME_HELPER", "1")
	for _, tc := range []struct {
		path, contains string
		invert         bool
		message        string
		exit           int
	}{
		{"/short", "", false, "unexpected EOF", 1},
		{"/short", "", true, "unexpected EOF", 1},
		{"/short", "ready", false, "unexpected EOF", 1},
		{"/short", "missing", true, "unexpected EOF", 1},
		{"/unavailable", "ready", false, "status 503", 1},
		{"/unavailable", "ready", true, "status 503", 0},
		{"/ok", "missing", true, "missing substring", 0},
		{"/ok", "ready", false, "status 200", 0},
	} {
		marker := filepath.Join(t.TempDir(), "后续 命令.txt")
		args := []string{"--json", "-q", "--once", "--timeout", "3s"}
		if tc.invert {
			args = append(args, "--invert")
		}
		if tc.contains != "" {
			args = append(args, "--contains", tc.contains)
		}
		args = append(args, "http", srv.URL+tc.path, "--", os.Args[0], "-test.run=^TestWaitxRuntimeHelper$", "--", "mark", marker)
		out, stderr, exit := runCLI(args...)
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil || env.Result == nil || exit != tc.exit ||
			env.OK != (exit == 0) || env.Result.Satisfied != env.OK || env.Result.LastMessage != tc.message {
			t.Fatalf("输入 %+v，退出 %d，输出 %s，诊断 %s", tc, exit, out, stderr)
		}
		data, err := os.ReadFile(marker)
		if exit == 0 {
			if err != nil || string(data) != "x" || env.Result.Exec == nil || strings.TrimSpace(stderr) != "child" {
				t.Fatalf("应恰好执行一次：%+v，标记 %q，错误 %v，诊断 %q", tc, data, err, stderr)
			}
		} else if !os.IsNotExist(err) || env.Result.Exec != nil || env.Error == nil || env.Error.Code != "not_ready" || stderr != "" {
			t.Fatalf("未就绪不得执行：%+v，标记 %q，输出 %s，诊断 %q", tc, data, out, stderr)
		}
	}
}
