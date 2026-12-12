package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

func fixtureLogx(t *testing.T, name string) string {
	t.Helper()
	dir, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 8; i++ {
		candidate := filepath.Join(dir, "samples", "fixtures", "logx", name)
		if st, err := os.Stat(candidate); err == nil && !st.IsDir() {
			return candidate
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			break
		}
		dir = parent
	}
	t.Skip("缺少 samples/fixtures/logx/" + name + "，请先运行 pwsh samples/generate.ps1")
	return ""
}

func fixtureAppLog(t *testing.T) string {
	return fixtureLogx(t, "app.log")
}

func fixtureWorkerLog(t *testing.T) string {
	return fixtureLogx(t, "worker.log")
}

func fixtureLogxDir(t *testing.T) string {
	t.Helper()
	p := fixtureAppLog(t)
	return filepath.Dir(p)
}

// TestExampleContract 覆盖 --help 十二条示例（设计文档 §2.5 / conventions §6）。
func TestExampleContract(t *testing.T) {
	logPath := fixtureAppLog(t)
	workerPath := fixtureWorkerLog(t)

	t.Run("example1_timeline", func(t *testing.T) {
		out, errb, exit := runCLI(logPath)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "started") || !strings.Contains(out, "connection refused") {
			t.Fatalf("stdout=%q", out)
		}
		if !strings.Contains(out, "\t") {
			t.Fatal("人类轨应为 timestamp<TAB>level<TAB>message")
		}
	})

	t.Run("example2_json_level_error", func(t *testing.T) {
		out, errb, exit := runCLI("--level", "error", "--json", logPath)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "logx" || env.Command != "logx" || env.Version != "0.15.0" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Level == nil || *env.Result.Level != "error" {
			t.Fatalf("level=%v", env.Result.Level)
		}
		if env.Result.Matched != 2 {
			t.Fatalf("error+ 含续行应为 2，得到 %d", env.Result.Matched)
		}
		if env.Result.Events[0].Message != "connection refused" {
			t.Fatalf("events=%+v", env.Result.Events)
		}
		if env.Result.Events[0].Path != logPath {
			t.Fatalf("event.path=%q", env.Result.Events[0].Path)
		}
	})

	t.Run("example3_multi_file_json", func(t *testing.T) {
		out, errb, exit := runCLI("--json", logPath, workerPath)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Version != "0.15.0" {
			t.Fatalf("%+v", env)
		}
		if env.Result.Matched != 9 {
			t.Fatalf("app(6)+worker(3) 应为 9，得到 %d", env.Result.Matched)
		}
		msgs := make([]string, 0, len(env.Result.Events))
		for _, ev := range env.Result.Events {
			msgs = append(msgs, ev.Message)
			if ev.Path != logPath && ev.Path != workerPath {
				t.Fatalf("未知 path=%q", ev.Path)
			}
		}
		want := []string{
			"started",
			"worker up",
			"connecting to db",
			"connection refused",
			"    at Worker.Run line 42",
			"worker fail",
			"retrying",
			"完成",
			"worker done",
		}
		if strings.Join(msgs, "|") != strings.Join(want, "|") {
			t.Fatalf("合并序 got=%v want=%v", msgs, want)
		}
	})

	t.Run("example4_relative_since_10m", func(t *testing.T) {
		now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
		p := filepath.Join(t.TempDir(), "recent.log")
		body := now.Add(-2*time.Hour).UTC().Format(time.RFC3339Nano) + " WARN too-old\n" +
			now.Add(-time.Minute).UTC().Format(time.RFC3339Nano) + " INFO recent-in-window\n"
		if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
			t.Fatal(err)
		}
		out, errb, exit := runCLIAt(now, "--since", "10m", "--json", p)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Version != "0.15.0" {
			t.Fatalf("%+v", env)
		}
		if env.Result.Matched != 1 || env.Result.Events[0].Message != "recent-in-window" {
			t.Fatalf("%+v", env.Result)
		}
	})

	t.Run("example5_follow_idle", func(t *testing.T) {
		now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
		ctl := fakeFollowClock(now)
		out, errb, exit := runCLIWith(now, ctl, nil, "-f", "--idle-timeout", "500ms", logPath)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "started") || !strings.Contains(out, "connection refused") {
			t.Fatalf("stdout=%q", out)
		}
	})

	t.Run("example6_json_follow_jsonl", func(t *testing.T) {
		now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
		ctl := fakeFollowClock(now)
		out, errb, exit := runCLIWith(now, ctl, nil, "--json", "-f", "--idle-timeout", "500ms", logPath)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		envs := decodeJSONL(t, out)
		if len(envs) < 2 {
			t.Fatalf("JSONL 至少两行 envelope，得到 %d\n%s", len(envs), out)
		}
		for i, env := range envs {
			if !env.OK || env.Version != "0.15.0" || env.Result == nil || len(env.Result.Events) != 1 {
				t.Fatalf("行 %d %+v", i, env)
			}
		}
		if envs[0].Result.Events[0].Message != "started" {
			t.Fatalf("首条 %q", envs[0].Result.Events[0].Message)
		}
	})

	t.Run("example7_dir_json", func(t *testing.T) {
		dir := fixtureLogxDir(t)
		out, errb, exit := runCLI("--json", dir)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Version != "0.15.0" {
			t.Fatalf("%+v", env)
		}
		if env.Result.Path != dir || len(env.Result.Paths) != 1 || env.Result.Paths[0] != dir {
			t.Fatalf("paths 应为目录 argv：%+v", env.Result)
		}
		if env.Result.Matched == 0 {
			t.Fatal("目录递归应扫到事件")
		}
		sawApp := false
		for _, ev := range env.Result.Events {
			if filepath.Base(ev.Path) == "app.log" {
				sawApp = true
				break
			}
		}
		if !sawApp {
			t.Fatalf("应含 app.log 事件：%+v", env.Result.Events)
		}
		if env.Result.Exclude != nil {
			t.Fatalf("未指定 exclude 应为 null：%v", env.Result.Exclude)
		}
	})

	t.Run("example8_dir_exclude_worker", func(t *testing.T) {
		dir := fixtureLogxDir(t)
		out, errb, exit := runCLI("--exclude", "worker.log", "--json", dir)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil {
			t.Fatalf("%+v", env)
		}
		if len(env.Result.Exclude) != 1 || env.Result.Exclude[0] != "worker.log" {
			t.Fatalf("exclude 回显：%v", env.Result.Exclude)
		}
		for _, ev := range env.Result.Events {
			if filepath.Base(ev.Path) == "worker.log" {
				t.Fatalf("不应含 worker.log：%+v", ev)
			}
		}
	})

	t.Run("example9_contains_literal", func(t *testing.T) {
		out, errb, exit := runCLI("--contains", "connection refused", "--json", logPath)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Version != "0.15.0" {
			t.Fatalf("%+v", env)
		}
		if env.Result.Contains == nil || *env.Result.Contains != "connection refused" {
			t.Fatalf("contains=%v", env.Result.Contains)
		}
		if env.Result.Scanned != 6 || env.Result.Matched != 1 {
			t.Fatalf("scanned/matched=%d/%d", env.Result.Scanned, env.Result.Matched)
		}
		if len(env.Result.Events) != 1 || env.Result.Events[0].Message != "connection refused" {
			t.Fatalf("%+v", env.Result.Events)
		}
		if env.Result.Regex != nil {
			t.Fatalf("未传 --regex 时不应有 regex 字段：%v", *env.Result.Regex)
		}
	})

	t.Run("example10_regex", func(t *testing.T) {
		out, errb, exit := runCLI("--regex", "^connection (refused|reset)", "--json", logPath)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Version != "0.15.0" {
			t.Fatalf("%+v", env)
		}
		if env.Result.Regex == nil || *env.Result.Regex != "^connection (refused|reset)" {
			t.Fatalf("regex=%v", env.Result.Regex)
		}
		if env.Result.Contains != nil {
			t.Fatalf("未传 --contains 时不应有 contains 字段")
		}
		if env.Result.Scanned != 6 || env.Result.Matched != 1 {
			t.Fatalf("scanned/matched=%d/%d", env.Result.Scanned, env.Result.Matched)
		}
		if len(env.Result.Events) != 1 || env.Result.Events[0].Message != "connection refused" {
			t.Fatalf("%+v", env.Result.Events)
		}
	})

	t.Run("example11_context", func(t *testing.T) {
		out, errb, exit := runCLI("-C", "1", "--contains", "connection refused", "--json", logPath)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Version != "0.15.0" {
			t.Fatalf("%+v", env)
		}
		if env.Result.BeforeContext == nil || *env.Result.BeforeContext != 1 || env.Result.AfterContext == nil || *env.Result.AfterContext != 1 {
			t.Fatalf("context=%v %v", env.Result.BeforeContext, env.Result.AfterContext)
		}
		if env.Result.Scanned != 6 || env.Result.Matched != 1 || len(env.Result.Events) != 3 {
			t.Fatalf("scanned/matched/events=%d/%d/%d", env.Result.Scanned, env.Result.Matched, len(env.Result.Events))
		}
		wantMsg := []string{"connecting to db", "connection refused", "    at Worker.Run line 42"}
		wantRole := []string{core.RoleContext, core.RoleMatch, core.RoleContext}
		for i, ev := range env.Result.Events {
			if ev.Message != wantMsg[i] || ev.Role != wantRole[i] {
				t.Fatalf("events[%d]=%+v", i, ev)
			}
		}
		if strings.Contains(out, `"role":""`) {
			t.Fatal("role 不应为空串")
		}
	})

	t.Run("example12_follow_context", func(t *testing.T) {
		out, errb, exit := runCLIWith(time.Now(), steppedCtl(), nil, "-f", "-C", "1", "--contains", "connection refused", "--idle-timeout", "500ms", logPath)
		if exit != core.ExitOK || errb != "" {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
		want := [][2]string{
			{core.RoleContext, "connecting to db"},
			{core.RoleMatch, "connection refused"},
			{core.RoleContext, "    at Worker.Run line 42"},
		}
		if len(lines) != len(want) {
			t.Fatalf("stdout=%q", out)
		}
		for i, line := range lines {
			cols := strings.Split(line, "\t")
			if len(cols) != 4 || cols[0] != want[i][0] || cols[3] != want[i][1] {
				t.Fatalf("[%d] 应为 role<TAB>timestamp<TAB>level<TAB>message：%q", i, line)
			}
		}
	})
}
