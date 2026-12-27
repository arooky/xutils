package cli

import (
	"bytes"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"strings"
	"syscall"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	return runCLIStdin(bytes.NewReader(nil), args...)
}

func runCLIAt(now time.Time, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = RunAt(args, &out, &errb, bytes.NewReader(nil), false, now)
	return out.String(), errb.String(), exit
}

func runCLIStdin(stdin *bytes.Reader, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = Run(args, &out, &errb, stdin, false)
	return out.String(), errb.String(), exit
}

func runCLIWith(now time.Time, ctl core.FollowCtl, stdin io.Reader, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	if stdin == nil {
		stdin = bytes.NewReader(nil)
	}
	exit = RunWith(args, &out, &errb, stdin, false, now, ctl)
	return out.String(), errb.String(), exit
}

func fakeFollowClock(start time.Time) core.FollowCtl {
	cur := start
	return core.FollowCtl{
		Poll: time.Millisecond,
		Now: func() time.Time {
			return cur
		},
		Sleep: func(d time.Duration) {
			cur = cur.Add(d)
		},
	}
}

func TestHelpAndVersion(t *testing.T) {
	out, _, exit := runCLI("--help")
	if exit != 0 {
		t.Fatalf("help exit=%d", exit)
	}
	for _, s := range []string{
		"logx samples/fixtures/logx/app.log",
		"logx --level error --json samples/fixtures/logx/app.log",
		"logx --json samples/fixtures/logx/app.log samples/fixtures/logx/worker.log",
		"logx --since 10m --json samples/fixtures/logx/recent.log",
		"logx -f --idle-timeout 500ms samples/fixtures/logx/app.log",
		"logx --json -f --idle-timeout 500ms samples/fixtures/logx/app.log",
		"logx --json samples/fixtures/logx",
		"logx --exclude worker.log --json samples/fixtures/logx",
		"logx --contains \"connection refused\" --json samples/fixtures/logx/app.log",
		"logx --regex \"^connection (refused|reset)\" --json samples/fixtures/logx/app.log",
		"logx -C 1 --contains \"connection refused\" --json samples/fixtures/logx/app.log",
		"logx -f -C 1 --contains \"connection refused\" --idle-timeout 500ms samples/fixtures/logx/app.log",
		"--regex",
		"退出码",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "logx 0.17.0" {
		t.Fatalf("version out=%q err=%q exit=%d", out, errb, exit)
	}
}

func TestMissingFileArgumentExample(t *testing.T) {
	out, errb, exit := runCLI()
	if exit != core.ExitUsage || out != "" || !strings.Contains(errb, "logx app.log") {
		t.Fatalf("缺少文件参数时的提示：exit=%d stdout=%q stderr=%q", exit, out, errb)
	}
}

func TestUsageErrors(t *testing.T) {
	cases := []struct {
		name string
		args []string
		code int
		errc string
	}{
		{"missing args", []string{}, core.ExitUsage, core.CodeUsageError},
		{"mix dash", []string{"-", "a.log"}, core.ExitUsage, core.CodeUsageError},
		{"two dashes", []string{"-", "-"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--nope", "a.log"}, core.ExitUsage, core.CodeUsageError},
		{"empty path", []string{"   "}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad level", []string{"--level", "nope", "a.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad since", []string{"--since", "zzz", "a.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad relative", []string{"--since", "10min", "a.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"idle without follow", []string{"--idle-timeout", "200ms", "a.log"}, core.ExitUsage, core.CodeUsageError},
		{"timeout without follow", []string{"--timeout", "200ms", "a.log"}, core.ExitUsage, core.CodeUsageError},
		{"empty exclude", []string{"--exclude", "", "a.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad exclude glob", []string{"--exclude", "[", "a.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"missing contains", []string{"--contains"}, core.ExitUsage, core.CodeUsageError},
		{"empty contains before read", []string{"--contains", "", "no-such-logx-missing.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"missing regex", []string{"--regex"}, core.ExitUsage, core.CodeUsageError},
		{"empty regex before read", []string{"--regex", "", "no-such-logx-missing.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad regex before read", []string{"--regex", "(", "no-such-logx-missing.log"}, core.ExitInvalidInput, core.CodeInvalidInput},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			args := append([]string{"--json"}, c.args...)
			out, _, exit := runCLI(args...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d out=%s", exit, c.code, out)
			}
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatalf("json: %v %s", err, out)
			}
			if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.errc {
				t.Fatalf("envelope=%+v", env)
			}
		})
	}
}

func TestJSONAndHumanFromFile(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	body := "2026-07-27T17:10:00+08:00 INFO started\n2026-07-27T17:30:15.291+08:00 [ERROR] connection refused\n"
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI(p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(errb) != "" {
		t.Errorf("默认 stderr 应空：%q", errb)
	}
	if !strings.Contains(out, "info") || !strings.Contains(out, "started") {
		t.Fatalf("stdout=%q", out)
	}

	out, errb, exit = runCLI("--json", "--level", "error", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Tool != "logx" || env.Command != "logx" || env.Version != "0.17.0" {
		t.Fatalf("%+v", env)
	}
	if env.Result == nil || env.Result.Matched != 1 || env.Result.Level == nil || *env.Result.Level != "error" {
		t.Fatalf("%+v", env.Result)
	}
	if env.Result.Events[0].Message != "connection refused" {
		t.Fatalf("%+v", env.Result.Events)
	}
	if env.Result.Events[0].Path != p || len(env.Result.Paths) != 1 || env.Result.Paths[0] != p {
		t.Fatalf("path 字段：%+v", env.Result)
	}
	if env.Result.Exclude != nil {
		t.Fatalf("未指定 exclude 应为 null：%v", env.Result.Exclude)
	}
	if strings.Contains(out, `"contains"`) {
		t.Fatalf("未传 --contains 时 JSON 不得出现该字段：%s", out)
	}
}

func TestQuietMessageOnly(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI("-q", "-v", p)
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(out) != "started" {
		t.Fatalf("quiet stdout=%q", out)
	}
	if strings.Contains(errb, "scanned=") {
		t.Errorf("-q 优先，不应有摘要：%q", errb)
	}
}

func TestVerboseGoesToStderr(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI("-v", p)
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if !strings.Contains(out, "started") {
		t.Errorf("stdout=%q", out)
	}
	if !strings.Contains(errb, "scanned=1") {
		t.Errorf("stderr=%q", errb)
	}
}

func TestJSONImpliesQuiet(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI("--json", "-v", p)
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(errb) != "" {
		t.Errorf("--json 隐含 quiet：%q", errb)
	}
	if !strings.Contains(out, `"ok": true`) {
		t.Errorf("stdout=%q", out)
	}
}

func TestStdinDash(t *testing.T) {
	in := bytes.NewReader([]byte("2026-07-27T17:10:00Z ERROR boom\n"))
	out, errb, exit := runCLIStdin(in, "--json", "-")
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Path != "-" || env.Result.Matched != 1 {
		t.Fatalf("%+v", env.Result)
	}
	if env.Result.Events[0].Path != "-" || len(env.Result.Paths) != 1 || env.Result.Paths[0] != "-" {
		t.Fatalf("stdin path：%+v", env.Result)
	}
}

func TestMultiFileMergeJSONAndHuman(t *testing.T) {
	dir := t.TempDir()
	app := filepath.Join(dir, "app.log")
	worker := filepath.Join(dir, "worker.log")
	if err := os.WriteFile(app, []byte("2026-07-27T17:10:00+08:00 INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(worker, []byte("2026-07-27T17:20:00+08:00 INFO worker up\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	out, errb, exit := runCLI("--json", app, worker)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 2 {
		t.Fatalf("%+v", env.Result)
	}
	if env.Result.Events[0].Message != "started" || env.Result.Events[1].Message != "worker up" {
		t.Fatalf("合并序 %+v", env.Result.Events)
	}
	if env.Result.Events[0].Path != app || env.Result.Events[1].Path != worker {
		t.Fatalf("events.path %+v", env.Result.Events)
	}

	out, errb, exit = runCLI(app, worker)
	if exit != 0 {
		t.Fatalf("human exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, app+"\t") || !strings.Contains(out, worker+"\t") {
		t.Fatalf("多文件人类轨应带 path 列：%q", out)
	}
}

func TestMissingFileExit4(t *testing.T) {
	out, _, exit := runCLI("--json", filepath.Join(t.TempDir(), "nope.log"))
	if exit != core.ExitNotFound {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeNotFound {
		t.Fatalf("%+v", env)
	}
}

func TestSinceUntilWindow(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	body := strings.Join([]string{
		"2026-07-27T17:10:00+08:00 INFO started",
		"2026-07-27T17:30:00+08:00 ERROR boom",
		"2026-07-27T17:50:00+08:00 INFO done",
	}, "\n") + "\n"
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit := runCLI("--json", "--since", "2026-07-27T17:20:00+08:00", "--until", "2026-07-27T17:40:00+08:00", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.Matched != 1 || env.Result.Events[0].Message != "boom" {
		t.Fatalf("%+v", env.Result)
	}
}

func TestSinceAfterUntil(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("x\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit := runCLI("--json", "--since", "2026-07-27T18:00:00Z", "--until", "2026-07-27T17:00:00Z", p)
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
}

func TestNoColorEnvDisablesColor(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	if colorFrom(false, true) {
		t.Fatal("NO_COLOR 应禁用颜色")
	}
	if colorFrom(true, true) {
		t.Fatal("--no-color 应禁用颜色")
	}
}

func TestEmptyFileOK(t *testing.T) {
	p := filepath.Join(t.TempDir(), "empty.log")
	if err := os.WriteFile(p, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit := runCLI("--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.Scanned != 0 || env.Result.Matched != 0 || env.Result.Events == nil {
		t.Fatalf("%+v", env.Result)
	}
}

func TestRelativeSince10mInjectedClock(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	p := filepath.Join(t.TempDir(), "recent.log")
	body := now.Add(-2*time.Hour).UTC().Format(time.RFC3339Nano) + " WARN too-old\n" +
		now.Add(-time.Minute).UTC().Format(time.RFC3339Nano) + " INFO recent-in-window\n"
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLIAt(now, "--json", "--since", "10m", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.17.0" || env.Result == nil || env.Result.Matched != 1 {
		t.Fatalf("%+v", env)
	}
	if env.Result.Events[0].Message != "recent-in-window" {
		t.Fatalf("%+v", env.Result.Events)
	}
	wantSince := now.Add(-10 * time.Minute).Format(time.RFC3339Nano)
	if env.Result.Since == nil || *env.Result.Since != wantSince {
		t.Fatalf("since=%v want=%s", env.Result.Since, wantSince)
	}
}

func TestRelativeUntilForwardInjectedClock(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	p := filepath.Join(t.TempDir(), "app.log")
	future := now.Add(30 * time.Second).UTC().Format(time.RFC3339Nano)
	far := now.Add(2 * time.Hour).UTC().Format(time.RFC3339Nano)
	past := now.Add(-time.Minute).UTC().Format(time.RFC3339Nano)
	body := past + " INFO past\n" + future + " INFO near-future\n" + far + " INFO far-future\n"
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit := runCLIAt(now, "--json", "--until", "1h30m", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.Matched != 2 {
		t.Fatalf("until 往前 1h30m 应留下 past+near-future，得到 %+v", env.Result)
	}
}

func decodeJSONL(t *testing.T, s string) []output.Envelope {
	t.Helper()
	dec := json.NewDecoder(strings.NewReader(s))
	var out []output.Envelope
	for {
		var env output.Envelope
		if err := dec.Decode(&env); err == io.EOF {
			break
		} else if err != nil {
			t.Fatalf("jsonl: %v\n%s", err, s)
		}
		out = append(out, env)
	}
	return out
}

func TestFollowIdleJSONMatchesScan(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	body := "2026-07-27T17:10:00Z INFO started\n2026-07-27T17:30:00Z ERROR boom\n"
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	ctl := fakeFollowClock(now)
	out, errb, exit := runCLIWith(now, ctl, nil, "--json", "-f", "--idle-timeout", "50ms", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if strings.Contains(out, "\n  ") {
		t.Fatalf("JSONL 应为 compact，不应 pretty-print：%q", out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("应两行 envelope，得到 %d\n%s", len(envs), out)
	}
	if !envs[0].OK || envs[0].Version != "0.17.0" || envs[0].Result == nil || envs[0].Result.Matched != 1 {
		t.Fatalf("第1行 %+v", envs[0])
	}
	if len(envs[0].Result.Events) != 1 || envs[0].Result.Events[0].Message != "started" {
		t.Fatalf("第1条 %+v", envs[0].Result.Events)
	}
	if envs[1].Result == nil || envs[1].Result.Matched != 2 || envs[1].Result.Events[0].Message != "boom" {
		t.Fatalf("第2行 %+v", envs[1].Result)
	}
	if envs[1].Result.Scanned != 2 {
		t.Fatalf("累计 scanned=%d", envs[1].Result.Scanned)
	}
}

func TestJSONWithoutFollowStaysSingleEnvelope(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	body := "2026-07-27T17:10:00Z INFO started\n2026-07-27T17:30:00Z ERROR boom\n"
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI("--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 1 {
		t.Fatalf("无 -f 的 --json 必须是单个 envelope，得到 %d\n%s", len(envs), out)
	}
	if envs[0].Result == nil || envs[0].Result.Matched != 2 || len(envs[0].Result.Events) != 2 {
		t.Fatalf("%+v", envs[0].Result)
	}
	if !strings.Contains(out, "\n  ") {
		t.Fatalf("无 -f 应 pretty-print：%q", out)
	}
}

func TestFollowHumanStreamsThenIdle(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	out, errb, exit := runCLIWith(now, fakeFollowClock(now), nil, "-f", "--idle-timeout", "50ms", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%q", exit, errb, out)
	}
	if !strings.Contains(out, "started") || !strings.Contains(out, "\t") {
		t.Fatalf("stdout=%q", out)
	}
}

func TestFollowTimeout124FakeClock(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	out, errb, exit := runCLIWith(now, fakeFollowClock(now), nil, "--json", "-f", "--timeout", "10ms", p)
	if exit != core.ExitTimeout {
		t.Fatalf("exit=%d 期望 124 err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) < 1 {
		t.Fatalf("至少应有事件行或错误行：%s", out)
	}
	last := envs[len(envs)-1]
	if last.OK || last.Result != nil || last.Error == nil || last.Error.Code != core.CodeTimeout {
		t.Fatalf("末行应为 timeout %+v", last)
	}
	if len(envs) >= 2 {
		if !envs[0].OK || envs[0].Result == nil || envs[0].Result.Events[0].Message != "started" {
			t.Fatalf("超时前应已写出事件行 %+v", envs[0])
		}
	}
}

func TestFollowStdinEOF(t *testing.T) {
	in := bytes.NewReader([]byte("2026-07-27T17:10:00Z ERROR boom\n"))
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	out, errb, exit := runCLIWith(now, fakeFollowClock(now), in, "--json", "-f", "-")
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 1 || envs[0].Result == nil || envs[0].Result.Path != "-" || envs[0].Result.Matched != 1 {
		t.Fatalf("%+v", envs)
	}
}

func TestFollowGrowsThenIdle(t *testing.T) {
	p := filepath.Join(t.TempDir(), "grow.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO first\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	go func() {
		time.Sleep(40 * time.Millisecond)
		f, err := os.OpenFile(p, os.O_APPEND|os.O_WRONLY, 0o644)
		if err != nil {
			return
		}
		_, _ = f.WriteString("2026-07-27T17:10:01Z INFO second\n")
		_ = f.Close()
	}()
	ctl := core.FollowCtl{
		Poll:  10 * time.Millisecond,
		Now:   time.Now,
		Sleep: time.Sleep,
	}
	now := time.Now()
	out, errb, exit := runCLIWith(now, ctl, nil, "--json", "-f", "--idle-timeout", "250ms", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("应看到追加行 JSONL %d\n%s", len(envs), out)
	}
	if envs[0].Result == nil || envs[0].Result.Events[0].Message != "first" {
		t.Fatalf("第1行 %+v", envs[0].Result)
	}
	if envs[1].Result == nil || envs[1].Result.Matched != 2 || envs[1].Result.Events[0].Message != "second" {
		t.Fatalf("第2行 %+v", envs[1].Result)
	}
}

func TestFollowStopChannel(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	stop := make(chan struct{})
	close(stop)
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	ctl := fakeFollowClock(now)
	ctl.Stop = stop
	out, errb, exit := runCLIWith(now, ctl, nil, "--json", "-f", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 1 || envs[0].Result == nil || envs[0].Result.Matched != 1 {
		t.Fatalf("%+v", envs)
	}
}

func TestEmptyDirJSONSuccess(t *testing.T) {
	dir := t.TempDir()
	out, errb, exit := runCLI("--json", dir)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || env.Result.Matched != 0 || env.Result.Scanned != 0 {
		t.Fatalf("%+v", env)
	}
	if env.Result.Events == nil || len(env.Result.Events) != 0 {
		t.Fatalf("events 应为空数组：%+v", env.Result.Events)
	}
	if env.Result.Path != dir || len(env.Result.Paths) != 1 {
		t.Fatalf("paths=%+v", env.Result)
	}
}

func TestDirHumanIncludesPathColumn(t *testing.T) {
	dir := t.TempDir()
	if err := os.WriteFile(filepath.Join(dir, "a.log"), []byte("2026-07-27T17:10:00Z INFO a\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "b.log"), []byte("2026-07-27T17:20:00Z INFO b\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI(dir)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "a.log") || !strings.Contains(out, "b.log") {
		t.Fatalf("单目录多文件人类轨应带 path：%q", out)
	}
}

func TestStopSignalsIncludeInterruptAndTerm(t *testing.T) {
	var hasInt, hasTerm bool
	for _, s := range stopSignals() {
		if s == os.Interrupt {
			hasInt = true
		}
		if s == syscall.SIGTERM {
			hasTerm = true
		}
	}
	if !hasInt || !hasTerm {
		t.Fatalf("停止信号应为 SIGINT 与 SIGTERM，得到 %v", stopSignals())
	}
}
