package cli

import (
	"bytes"
	"encoding/json"
	"fmt"
	"github.com/xutils/xutils-go/internal/driftx/core"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func requirementsFile(t *testing.T, raw string) string {
	t.Helper()
	p := filepath.Join(t.TempDir(), "项目 要求.json")
	if err := os.WriteFile(p, []byte(raw), 0600); err != nil {
		t.Fatal(err)
	}
	return p
}

func TestVerifyHelpExamples(t *testing.T) {
	t.Chdir(t.TempDir())
	const rules = `{"schema":"driftx.requirements.v1","tools":[{"name":"git"}],"env":[{"name":"CI","state":"nonempty"}]}`
	if err := os.WriteFile("requirements.json", []byte(rules), 0600); err != nil {
		t.Fatal(err)
	}
	help, diag, code := runCLIWith(bombProbe(t), "verify", "--help")
	if code != 0 || diag != "" || !strings.Contains(help, rules) || strings.Contains(help, "--scope") || !strings.Contains(help, "driftx verify requirements.json") || !strings.Contains(help, "driftx verify --json requirements.json") {
		t.Fatal(help, diag)
	}
	p := syntheticProbe()
	p.VersionOf = bombProbe(t).VersionOf
	p.LookupEnv = func(k string) (string, bool) {
		if k != "CI" {
			t.Fatal(k)
		}
		return "private-value", true
	}
	out, diag, code := runCLIWith(p, "verify", "requirements.json")
	if code != 0 || diag != "" || out != "项目环境要求共 2 项，未满足 0 项\ntool[1] git\t符合\nenv[1] CI\t符合\n" {
		t.Fatal(out, diag)
	}
	out, diag, code = runCLIWith(p, "verify", "--json", "requirements.json")
	var obj struct {
		OK      bool
		Command string
		Result  core.VerifyReport
	}
	if code != 0 || diag != "" || json.Unmarshal([]byte(out), &obj) != nil || obj.Command != "verify" || !obj.OK || !obj.Result.Satisfied || obj.Result.Failed != 0 || len(obj.Result.Checks) != 2 || strings.Contains(out, "private-value") {
		t.Fatal(out, diag)
	}
	out, diag, code = runCLIWith(p, "verify", "-q", "requirements.json")
	if code != 0 || out+diag != "" {
		t.Fatal(out, diag)
	}
	if b, e := os.ReadFile("requirements.json"); e != nil || string(b) != rules {
		t.Fatal("规则文件被修改")
	}
}

func TestVerifyVersionAndRedaction(t *testing.T) {
	const rules = `{"schema":"driftx.requirements.v1","tools":[{"name":"git","version":"git version driftx-fixture"},{"name":"custom"}],"env":[{"name":"HOME","state":"empty"},{"name":"JAVA_HOME","state":"empty"},{"name":"OTHER","state":"unset"}],"path":[{"entry":"私有目录","state":"present"},{"entry":"无","state":"absent"}]}`
	file := requirementsFile(t, "\xef\xbb\xbf"+rules+"\r\n")
	p := syntheticProbe()
	p.LookupEnv = func(key string) (string, bool) {
		if key == "PATH" {
			return "私有目录" + string(os.PathListSeparator) + "x", true
		}
		return syntheticProbe().LookupEnv(key)
	}
	p.VersionOf = bombProbe(t).VersionOf
	for _, tc := range []struct {
		args []string
		want string
	}{
		{[]string{"--json", "-q"}, `"status": "version_not_probed"`},
		{[]string{"-v"}, "未满足 3 项"},
		{[]string{"-q"}, "变量非空"},
	} {
		out, diag, code := runCLIWith(p, append([]string{"verify", file}, tc.args...)...)
		if code != 1 || !strings.Contains(out, tc.want) || strings.Contains(out+diag, "/synth") || strings.Contains(out+diag, "私有目录") || strings.Contains(out+diag, "driftx-fixture") {
			t.Fatal(out, diag)
		}
		if tc.args[0] == "-q" && strings.Count(out, "\n") != 3 {
			t.Fatal(out)
		}
	}
	p.VersionOf = syntheticProbe().VersionOf
	out, diag, code := runCLIWith(p, "verify", "--probe-version", "--json", file)
	if code != 1 || diag != "" || !strings.Contains(out, `"code": "requirements_not_met"`) || !strings.Contains(out, `"failed": 2`) || strings.Contains(out, "driftx-fixture") {
		t.Fatal(out, diag)
	}
	for _, tc := range []struct {
		r      core.VersionProbeResult
		status string
	}{
		{core.VersionProbeResult{TimedOut: true}, "version_timeout"},
		{core.VersionProbeResult{StartErr: "private-value"}, "version_unavailable"},
		{core.VersionProbeResult{Line: "private-value"}, "version_mismatch"},
	} {
		p.VersionOf = func(path string, args []string, d time.Duration) core.VersionProbeResult {
			if path != "/synth/bin/git" || len(args) != 1 || args[0] != "--version" || d != time.Second {
				t.Fatal(path, args, d)
			}
			return tc.r
		}
		out, diag, code = runCLIWith(p, "verify", file, "--probe-version", "--json")
		if code != 1 || diag != "" || !strings.Contains(out, tc.status) || strings.Contains(out, "private-value") {
			t.Fatal(out, diag)
		}
	}
	p.LookPath = func(string) (string, error) { return "", exec.ErrDot }
	out, _, code = runCLIWith(p, "verify", "--probe-version", "--json", file)
	if code != 1 || strings.Count(out, "tool_lookup_failed") != 2 {
		t.Fatal(out)
	}
}

func TestVerifyRejectsInvalidBeforeProbe(t *testing.T) {
	p := bombProbe(t)
	for _, suffix := range []string{`}`, `,"schema":"driftx.requirements.v1"}`, `,"Tools":[]}`, `,"env":null}`, `,"x":"SECRET"}`, `,"tools":[{"name":"../git"}]}`, `,"tools":[{"name":"git","args":["SECRET"]}]}`, `,"tools":[{"name":"git","version":null}]}`, `,"tools":[{"name":"git","n\u0061me":"git"}]}`, `,"tools":[{"name":"git"},{"name":"git"}]}`, `,"tools":[{"name":"custom","version":"x"}]}`, `,"env":[{"name":"PATH","state":"empty"}]}`, `,"env":[{"name":"A","state":"SECRET"}]}`, `,"path":[{"entry":"/a","state":"absent"},{"entry":"/a/","state":"present"}]}`, `,"path":[{"state":"present"}]}`, `,"tools":[{"name":"git"}]} {}`, "\xff", strings.Repeat(" ", 1<<20)} {
		file := requirementsFile(t, `{"schema":"driftx.requirements.v1"`+suffix)
		out, diag, code := runCLIWith(p, "verify", "--json", "--probe-version", file)
		if code != 3 || !strings.Contains(out, "invalid_requirements") || !strings.Contains(out, `"result": null`) || strings.Contains(out+diag, "SECRET") {
			t.Fatal(out, diag)
		}
	}
	file := requirementsFile(t, `{"schema":"driftx.requirements.v1","env":[{"name":"A","state":"empty"}]}`)
	for _, flag := range []string{"--scope=env", "--vars-file=x", "--tools-file=x", "--dry-run", "--native-path", "--diagnostics", "--env-state-only", "--use-snapshot-scope", "other"} {
		out, diag, code := runCLIWith(p, "verify", "--json", flag, file)
		if code != 2 || !strings.Contains(out, "usage_error") {
			t.Fatal(out, diag)
		}
	}
	for _, tc := range []struct {
		path   string
		status int
	}{{file + "missing", 4}, {filepath.Dir(file), 3}, {"-", 3}} {
		if out, diag, code := runCLIWith(p, "verify", tc.path); code != tc.status || out != "" || diag == "" {
			t.Fatal(out, diag)
		}
	}
}

func TestVerifyCountLimitAndOutputFailure(t *testing.T) {
	var names []string
	for i := 0; i <= 4096; i++ {
		names = append(names, fmt.Sprintf(`{"name":"X%d","state":"unset"}`, i))
	}
	for _, n := range []int{4096, 4097} {
		file := requirementsFile(t, `{"schema":"driftx.requirements.v1","env":[`+strings.Join(names[:n], ",")+`]}`)
		expected := 0
		p := syntheticProbe()
		if n > 4096 {
			expected = 3
			p = bombProbe(t)
		}
		out, diag, code := runCLIWith(p, "verify", "-q", file)
		if code != expected || out != "" {
			t.Fatal(code, diag)
		}
		if n == 4096 {
			w := &failingOutput{}
			var err bytes.Buffer
			if got := RunWith([]string{"verify", file}, w, &err, false, p); got != 1 || w.calls != 1 {
				t.Fatal(got, err.String())
			}
		}
	}
}
