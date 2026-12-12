package cli

import (
	"encoding/json"
	"github.com/xutils/xutils-go/internal/waitx/output"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestStableFor(t *testing.T) {
	p := filepath.Join(t.TempDir(), "空 文件")
	if err := os.WriteFile(p, nil, 0600); err != nil {
		t.Fatal(err)
	}
	raw, _, code := runCLI("--json", "file", p, "--stable-for", "25ms", "--interval", "5ms", "--timeout", "2s")
	var env output.Envelope
	if code != 0 || json.Unmarshal([]byte(raw), &env) != nil || env.Result == nil || env.Result.StableForMs == nil || *env.Result.StableForMs != 25 || env.Result.LastMessage != "stable" || env.Result.Attempts < 2 || env.Result.ElapsedMs < 25 {
		t.Fatal(raw, code)
	}
	raw, _, code = runCLI("--json", "--once", "file", p)
	if code != 0 || strings.Contains(raw, "stable_for_ms") {
		t.Fatal(raw, code)
	}
	for _, tc := range []struct {
		args []string
		code int
	}{
		{[]string{"file", p, "--once", "--stable-for", "1s"}, 2},
		{[]string{"file", p, "--invert", "--stable-for", "1s"}, 2},
		{[]string{"tcp", "127.0.0.1:1", "--stable-for", "1s"}, 2},
		{[]string{"file", p, "--stable-for", "0"}, 3},
		{[]string{"file", p, "--stable-for", "bad"}, 3},
		{[]string{"file", p, "--stable-for", "1s", "--timeout", "25ms", "--", "should-not-execute"}, 124},
		{[]string{"file", filepath.Dir(p), "--stable-for", "1ms", "--timeout", "25ms", "--interval", "2ms"}, 124},
	} {
		out, _, rc := runCLI(append([]string{"--json"}, tc.args...)...)
		if rc != tc.code || !json.Valid([]byte(out)) {
			t.Fatal(tc.args, rc, out)
		}
	}
}
