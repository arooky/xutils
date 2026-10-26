package core

import (
	"math"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func intPtr(n int) *int { return &n }

func bothCtx(n int) Context {
	return Context{Before: intPtr(n), After: intPtr(n)}
}

func rolesOf(events []Event) []string {
	out := make([]string, len(events))
	for i, ev := range events {
		out[i] = ev.Role
	}
	return out
}

func msgsOf(events []Event) []string {
	out := make([]string, len(events))
	for i, ev := range events {
		out[i] = ev.Message
	}
	return out
}

func assertSelection(t *testing.T, events []Event, f Filter, c Context, wantDirect int, wantRoles, wantMsg []string) {
	t.Helper()
	chosen, direct := SelectContext(events, f, c)
	if direct != wantDirect || len(chosen) != len(wantRoles) {
		t.Fatalf("direct=%d len=%d roles=%v msgs=%v", direct, len(chosen), rolesOf(chosen), msgsOf(chosen))
	}
	for i := range chosen {
		if chosen[i].Role != wantRoles[i] || chosen[i].Message != wantMsg[i] {
			t.Fatalf("[%d] role=%s msg=%q want role=%s msg=%q", i, chosen[i].Role, chosen[i].Message, wantRoles[i], wantMsg[i])
		}
		alone := Apply([]Event{chosen[i]}, f)
		switch chosen[i].Role {
		case RoleMatch:
			if len(alone) != 1 {
				t.Fatalf("match 未通过 Apply：%q", chosen[i].Message)
			}
		case RoleContext:
			if len(alone) != 0 {
				t.Fatalf("context 竟通过 Apply：%q", chosen[i].Message)
			}
		default:
			t.Fatalf("未知 role %q", chosen[i].Role)
		}
	}
}

func TestParseAndResolveContext(t *testing.T) {
	if _, err := ParseContextCount("--after-context", ""); err == nil || err.Code != CodeInvalidInput || !strings.Contains(err.Message, "不能为空") {
		t.Fatalf("空值：%v", err)
	}
	for _, raw := range []string{"-1", "-0", "1.5", "foo", "0x10", " 1", "1 "} {
		if _, err := ParseContextCount("--before-context", raw); err == nil || err.Code != CodeInvalidInput || !strings.Contains(err.Message, "非负整数") {
			t.Fatalf("%q：%v", raw, err)
		}
	}
	huge := strings.Repeat("9", 40)
	if _, err := ParseContextCount("--context", huge); err == nil || !strings.Contains(err.Message, "超出整数范围") {
		t.Fatalf("溢出：%v", err)
	}
	if n, err := ParseContextCount("--after-context", "+2"); err != nil || n != 2 {
		t.Fatalf("+2：%d %v", n, err)
	}
	if n, err := ParseContextCount("--after-context", "08"); err != nil || n != 8 {
		t.Fatalf("08 按十进制：%d %v", n, err)
	}
	if n, err := ParseContextCount("--context", "0"); err != nil || n != 0 {
		t.Fatalf("显式 0：%d %v", n, err)
	}

	c, err := ResolveContext([]ContextOp{
		{Kind: ContextBoth, Raw: "2"},
		{Kind: ContextAfter, Raw: "0"},
		{Kind: ContextBefore, Raw: "3"},
	})
	if err != nil || c.BeforeN() != 3 || c.AfterN() != 0 || !c.Enabled() {
		t.Fatalf("后赋值覆盖：%+v %v", c, err)
	}
	c, err = ResolveContext([]ContextOp{{Kind: ContextAfter, Raw: "5"}, {Kind: ContextBoth, Raw: "1"}})
	if err != nil || c.BeforeN() != 1 || c.AfterN() != 1 {
		t.Fatalf("-C 覆盖 -A：%+v %v", c, err)
	}
	c, err = ResolveContext([]ContextOp{{Kind: ContextBefore, Raw: "2"}, {Kind: ContextAfter, Raw: "4"}, {Kind: ContextBefore, Raw: "0"}})
	if err != nil || c.BeforeN() != 0 || c.AfterN() != 4 || c.Before == nil || c.After == nil {
		t.Fatalf("-B 0 必须仍算已指定：%+v %v", c, err)
	}
	onlyAfter, err := ResolveContext([]ContextOp{{Kind: ContextAfter, Raw: "0"}})
	if err != nil || onlyAfter.Before != nil || onlyAfter.After == nil || *onlyAfter.After != 0 {
		t.Fatalf("只指定 -A 0：%+v %v", onlyAfter, err)
	}
	if _, err := ResolveContext([]ContextOp{{Kind: "nope", Raw: "1"}}); err == nil {
		t.Fatal("未知方向应失败")
	}
	zero, err := ResolveContext(nil)
	if err != nil || zero.Enabled() {
		t.Fatalf("未指定：%+v %v", zero, err)
	}
}

func TestSelectContextWindows(t *testing.T) {
	body := "" +
		"2026-01-01T00:00:00Z INFO a\n" +
		"2026-01-01T00:00:01Z INFO hit\n" +
		"2026-01-01T00:00:02Z INFO b\n" +
		"2026-01-01T00:00:03Z INFO hit\n" +
		"2026-01-01T00:00:04Z INFO c\n"
	ev := Extract(body)
	f := mustContains(t, "hit")

	assertSelection(t, ev, f, bothCtx(1), 2,
		[]string{RoleContext, RoleMatch, RoleContext, RoleMatch, RoleContext},
		[]string{"a", "hit", "b", "hit", "c"})

	// 相接：-A 1 且命中在 0 与 2，窗口 [0,1] 与 [2,3] 相接但不重复。
	touch := Extract("" +
		"2026-01-01T00:00:00Z INFO hit\n" +
		"2026-01-01T00:00:01Z INFO mid\n" +
		"2026-01-01T00:00:02Z INFO hit\n" +
		"2026-01-01T00:00:03Z INFO tail\n")
	assertSelection(t, touch, f, Context{After: intPtr(1)}, 2,
		[]string{RoleMatch, RoleContext, RoleMatch, RoleContext},
		[]string{"hit", "mid", "hit", "tail"})

	// 命中落入另一命中窗口时角色仍是 match。
	adj := Extract("2026-01-01T00:00:00Z INFO hit\n2026-01-01T00:00:01Z INFO hit\n2026-01-01T00:00:02Z INFO tail\n")
	assertSelection(t, adj, f, Context{After: intPtr(1)}, 2,
		[]string{RoleMatch, RoleMatch, RoleContext},
		[]string{"hit", "hit", "tail"})

	// 显式 0 只保留直接命中，但仍标 role。
	assertSelection(t, ev, f, bothCtx(0), 2,
		[]string{RoleMatch, RoleMatch},
		[]string{"hit", "hit"})

	// 首尾截断。
	assertSelection(t, ev[:1], f, Context{Before: intPtr(10)}, 0, nil, nil)
	first := Extract("2026-01-01T00:00:00Z INFO hit\n2026-01-01T00:00:01Z INFO after\n")
	assertSelection(t, first, f, Context{Before: intPtr(10)}, 1,
		[]string{RoleMatch}, []string{"hit"})
	last := Extract("2026-01-01T00:00:00Z INFO before\n2026-01-01T00:00:01Z INFO hit\n")
	assertSelection(t, last, f, Context{After: intPtr(10)}, 1,
		[]string{RoleMatch}, []string{"hit"})

	// 大窗口不溢出。
	wide := math.MaxInt
	assertSelection(t, ev, f, Context{Before: &wide, After: &wide}, 2,
		[]string{RoleContext, RoleMatch, RoleContext, RoleMatch, RoleContext},
		[]string{"a", "hit", "b", "hit", "c"})

	chosen, direct := SelectContext(nil, f, bothCtx(1))
	if direct != 0 || len(chosen) != 0 {
		t.Fatalf("空输入：%d %+v", direct, chosen)
	}
	chosen, direct = SelectContext(ev, mustContains(t, "nope"), bothCtx(5))
	if direct != 0 || len(chosen) != 0 {
		t.Fatalf("零命中不得带上下文：%d %+v", direct, chosen)
	}

	all, direct := SelectContext(ev, Filter{}, bothCtx(3))
	if direct != len(ev) || len(all) != len(ev) {
		t.Fatalf("无过滤应全部直接命中：direct=%d len=%d", direct, len(all))
	}
	for _, ev := range all {
		if ev.Role != RoleMatch {
			t.Fatalf("无过滤时角色应全是 match：%s", ev.Role)
		}
	}

	plain, direct := SelectContext(ev, f, Context{})
	if direct != 2 || len(plain) != 2 || plain[0].Role != "" || plain[1].Role != "" {
		t.Fatalf("未指定上下文不得写 role：direct=%d %+v", direct, plain)
	}
}

func TestSelectContextIgnoresBlankLinesAndKeepsContinuation(t *testing.T) {
	body := "2026-01-01T00:00:00Z INFO a\n\n2026-01-01T00:00:02Z ERROR hit\n\n2026-01-01T00:00:04Z INFO b\n"
	ev := Extract(body)
	if len(ev) != 3 || ev[0].Line != 1 || ev[1].Line != 3 || ev[2].Line != 5 {
		t.Fatalf("空行不应变成事件：%+v", ev)
	}
	assertSelection(t, ev, mustContains(t, "hit"), bothCtx(1), 1,
		[]string{RoleContext, RoleMatch, RoleContext},
		[]string{"a", "hit", "b"})

	cont := "2026-01-01T00:00:00Z ERROR needle\n    stack  \n2026-01-01T00:00:02Z INFO next\n"
	ev = Extract(cont)
	if len(ev) != 3 || ev[1].Message != "    stack  " || ev[1].Level != LevelError || !ev[1].HasTime {
		t.Fatalf("续行提取被改变：%+v", ev)
	}
	chosen, direct := SelectContext(ev, mustContains(t, "needle"), Context{After: intPtr(1)})
	if direct != 1 || len(chosen) != 2 || chosen[0].Role != RoleMatch || chosen[1].Role != RoleContext {
		t.Fatalf("续行上下文：direct=%d %+v", direct, chosen)
	}
	if chosen[1].Message != ev[1].Message || chosen[1].Raw != ev[1].Raw || chosen[1].Level != ev[1].Level || !chosen[1].Instant.Equal(ev[1].Instant) {
		t.Fatalf("上下文应保留续行继承与尾部空白：got=%+v src=%+v", chosen[1], ev[1])
	}
	if chosen[1].Message != "    stack  " || !strings.HasSuffix(chosen[1].Message, "  ") {
		t.Fatalf("尾部空白：%q", chosen[1].Message)
	}

	asHit := "2026-01-01T00:00:00Z INFO parent\n    needle  \n2026-01-01T00:00:02Z INFO after\n"
	ev = Extract(asHit)
	if ev[1].Message != "    needle  " || ev[1].Level != LevelInfo {
		t.Fatalf("续行命中的提取：%+v", ev[1])
	}
	assertSelection(t, ev, mustContains(t, "needle"), bothCtx(1), 1,
		[]string{RoleContext, RoleMatch, RoleContext},
		[]string{"parent", "    needle  ", "after"})
	chosen, _ = SelectContext(ev, mustContains(t, "needle"), bothCtx(1))
	if chosen[1].Message != ev[1].Message || chosen[0].Level != LevelInfo || !chosen[1].Instant.Equal(ev[0].Instant) {
		t.Fatalf("续行命中应保持继承：%+v", chosen)
	}
}

func TestSelectContextKeepsNeighborsThatFailFilters(t *testing.T) {
	levelBody := "" +
		"2026-01-01T00:00:00Z INFO low\n" +
		"2026-01-01T00:00:01Z ERROR hit\n" +
		"2026-01-01T00:00:02Z DEBUG lower\n"
	lvl, err := ParseFilter("error", "", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	assertSelection(t, Extract(levelBody), lvl, bothCtx(1), 1,
		[]string{RoleContext, RoleMatch, RoleContext},
		[]string{"low", "hit", "lower"})

	timeBody := "" +
		"2020-01-01T00:00:00Z INFO old\n" +
		"2026-06-01T00:00:00Z ERROR hit\n" +
		"2020-06-01T00:00:00Z INFO also\n"
	tw, err := ParseFilter("", "2026-01-01T00:00:00Z", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	assertSelection(t, Extract(timeBody), tw, bothCtx(1), 1,
		[]string{RoleContext, RoleMatch, RoleContext},
		[]string{"old", "hit", "also"})

	text := "" +
		"2026-01-01T00:00:00Z INFO alpha\n" +
		"2026-01-01T00:00:01Z INFO hit-me\n" +
		"2026-01-01T00:00:02Z INFO omega\n"
	assertSelection(t, Extract(text), mustContains(t, "hit-me"), Context{Before: intPtr(1)}, 1,
		[]string{RoleContext, RoleMatch},
		[]string{"alpha", "hit-me"})
	re, err := WithRegex(Filter{}, "^hit", true)
	if err != nil {
		t.Fatal(err)
	}
	assertSelection(t, Extract(text), re, Context{After: intPtr(1)}, 1,
		[]string{RoleMatch, RoleContext},
		[]string{"hit-me", "omega"})
}

func TestSelectContextFileOrderBeforeMerge(t *testing.T) {
	// 单文件不按时间重排：窗口按抽取下标，late 在 hit 前面仍是上下文。
	body := "" +
		"2026-01-01T00:00:03Z INFO late\n" +
		"2026-01-01T00:00:01Z ERROR hit\n" +
		"2026-01-01T00:00:02Z INFO mid\n"
	ev := Extract(body)
	assertSelection(t, ev, mustContains(t, "hit"), bothCtx(1), 1,
		[]string{RoleContext, RoleMatch, RoleContext},
		[]string{"late", "hit", "mid"})

	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	if err := os.WriteFile(a, []byte("INFO preface\n2026-01-01T00:00:02Z ERROR hit\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte("2026-01-01T00:00:01Z INFO other\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	one := ScanWithContext([]string{a}, nil, mustContains(t, "hit"), nil, Context{Before: intPtr(1)})
	if one.ExitCode != ExitOK || one.Report.Matched != 1 || len(one.Report.Events) != 2 {
		t.Fatalf("单文件：%+v", one.Report)
	}
	if one.Report.Events[0].Message != "preface" || one.Report.Events[1].Message != "hit" {
		t.Fatalf("单文件应保持文件序：%v", msgsOf(one.Report.Events))
	}
	two := ScanWithContext([]string{a, b}, nil, mustContains(t, "hit"), nil, Context{Before: intPtr(1)})
	if two.Report.Scanned != 3 || two.Report.Matched != 1 || len(two.Report.Events) != 2 {
		t.Fatalf("多文件计数：scanned=%d matched=%d events=%v", two.Report.Scanned, two.Report.Matched, msgsOf(two.Report.Events))
	}
	if msgsOf(two.Report.Events)[0] != "hit" || msgsOf(two.Report.Events)[1] != "preface" {
		t.Fatalf("先选择再合并，无时间戳的上下文排在有戳事件之后：%v", msgsOf(two.Report.Events))
	}
	for _, ev := range two.Report.Events {
		if ev.Message == "other" || ev.Path == b {
			t.Fatalf("上下文不得串到另一个文件：%+v", two.Report.Events)
		}
	}
}

func TestScanContextIsolation(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	skip := filepath.Join(dir, "skip.log")
	write := func(path, body string) {
		t.Helper()
		if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	write(a, "2026-01-01T00:00:01Z INFO before\n2026-01-01T00:00:03Z ERROR hit\n")
	write(b, "2026-01-01T00:00:02Z INFO from-b\n2026-01-01T00:00:04Z INFO tail-b\n")
	write(skip, "2026-01-01T00:00:02Z INFO from-skip\n")

	got := ScanWithContext([]string{dir}, nil, mustContains(t, "hit"), []string{"skip.log"}, Context{After: intPtr(1), Before: intPtr(1)})
	if got.ExitCode != ExitOK {
		t.Fatal(got.Err)
	}
	if got.Report.Scanned != 4 || got.Report.Matched != 1 || len(got.Report.Events) != 2 {
		t.Fatalf("目录+exclude：scanned=%d matched=%d %v", got.Report.Scanned, got.Report.Matched, msgsOf(got.Report.Events))
	}
	if got.Report.Events[0].Message != "before" || got.Report.Events[0].Role != RoleContext || got.Report.Events[1].Role != RoleMatch {
		t.Fatalf("%+v", got.Report.Events)
	}
	for _, ev := range got.Report.Events {
		if strings.Contains(ev.Message, "from-") || strings.Contains(ev.Path, "skip") || strings.Contains(ev.Path, "b.log") {
			t.Fatalf("不得跨目录展开项：%+v", ev)
		}
	}

	// 重复 argv：第一份的 after 不得吃进第二份的 head。
	dup := filepath.Join(dir, "dup.log")
	write(dup, "2026-01-01T00:00:00Z INFO head\n2026-01-01T00:00:01Z ERROR hit\n")
	again := ScanWithContext([]string{dup, dup}, nil, mustContains(t, "hit"), nil, Context{After: intPtr(1)})
	if again.Report.Scanned != 4 || again.Report.Matched != 2 || len(again.Report.Events) != 2 {
		t.Fatalf("重复路径：scanned=%d matched=%d %v", again.Report.Scanned, again.Report.Matched, msgsOf(again.Report.Events))
	}
	for _, ev := range again.Report.Events {
		if ev.Message != "hit" || ev.Role != RoleMatch {
			t.Fatalf("两次读取的窗口应各自截断：%+v", again.Report.Events)
		}
	}
	if again.Report.Events[0].FileIndex == again.Report.Events[1].FileIndex {
		t.Fatal("重复路径应是两次读取")
	}

	in := "2026-01-01T00:00:00Z INFO a\n2026-01-01T00:00:01Z ERROR hit\n2026-01-01T00:00:02Z INFO b\n"
	stdin := ScanWithContext([]string{"-"}, strings.NewReader(in), mustContains(t, "hit"), nil, bothCtx(1))
	if stdin.Report.Path != "-" || stdin.Report.Scanned != 3 || stdin.Report.Matched != 1 || len(stdin.Report.Events) != 3 {
		t.Fatalf("stdin：%+v", stdin.Report)
	}
	if stdin.Report.Events[0].Path != "-" || stdin.Report.Events[1].Role != RoleMatch || stdin.Report.Events[2].Role != RoleContext {
		t.Fatalf("%+v", stdin.Report.Events)
	}

	emptyPath := filepath.Join(dir, "empty.log")
	write(emptyPath, "")
	empty := ScanWithContext([]string{emptyPath}, nil, mustContains(t, "hit"), nil, bothCtx(1))
	if empty.ExitCode != ExitOK || empty.Report.Scanned != 0 || empty.Report.Matched != 0 || len(empty.Report.Events) != 0 {
		t.Fatalf("空文件：%+v", empty.Report)
	}
	if empty.Report.BeforeContext == nil || *empty.Report.BeforeContext != 1 || empty.Report.AfterContext == nil {
		t.Fatalf("空结果仍回显窗口：%+v", empty.Report)
	}

	blankDir := t.TempDir()
	none := ScanWithContext([]string{blankDir}, nil, Filter{}, nil, bothCtx(0))
	if none.ExitCode != ExitOK || none.Report.Scanned != 0 || none.Report.Matched != 0 || len(none.Report.Events) != 0 {
		t.Fatalf("空目录：%+v", none.Report)
	}
	if none.Report.BeforeContext == nil || *none.Report.BeforeContext != 0 || none.Report.AfterContext == nil || *none.Report.AfterContext != 0 {
		t.Fatalf("显式 0 应出现在空目录结果：%+v", none.Report)
	}

	zeroHit := ScanWithContext([]string{"-"}, strings.NewReader(in), mustContains(t, "nope"), nil, bothCtx(2))
	if zeroHit.ExitCode != ExitOK || zeroHit.Report.Scanned != 3 || zeroHit.Report.Matched != 0 || len(zeroHit.Report.Events) != 0 {
		t.Fatalf("零命中：%+v", zeroHit.Report)
	}
}

func TestScanContextDefaultMatchesApplyAndKeepsEncoding(t *testing.T) {
	body := "2026-01-01T00:00:00Z INFO 完成\n2026-01-01T00:00:01Z ERROR hit\n"
	dir := t.TempDir()
	p := filepath.Join(dir, "a.log")
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	got := ScanWithContext([]string{p}, nil, mustContains(t, "hit"), nil, Context{})
	if got.Report.Matched != len(got.Report.Events) || got.Report.BeforeContext != nil || got.Report.AfterContext != nil {
		t.Fatalf("缺省不得出现上下文字段：%+v", got.Report)
	}
	for _, ev := range got.Report.Events {
		if ev.Role != "" {
			t.Fatalf("缺省不得出现 role：%+v", ev)
		}
	}
	if got.Report.Events[0].Message != "hit" {
		t.Fatalf("%v", msgsOf(got.Report.Events))
	}

	crlf := "2026-01-01T00:00:00Z INFO 完成\r\n2026-01-01T00:00:01Z ERROR hit\r\n2026-01-01T00:00:02Z INFO tail\r\n"
	cp := filepath.Join(dir, "crlf.log")
	if err := os.WriteFile(cp, []byte(crlf), 0o644); err != nil {
		t.Fatal(err)
	}
	with := ScanWithContext([]string{cp}, nil, mustContains(t, "hit"), nil, bothCtx(1))
	if msgsOf(with.Report.Events)[0] != "完成" || with.Report.Events[1].Message != "hit" || with.Report.Events[2].Message != "tail" {
		t.Fatalf("CRLF 上下文：%v", msgsOf(with.Report.Events))
	}

	bom := append([]byte("\uFEFF"), []byte(body)...)
	bp := filepath.Join(dir, "bom.log")
	if err := os.WriteFile(bp, bom, 0o644); err != nil {
		t.Fatal(err)
	}
	bgot := ScanWithContext([]string{bp}, nil, mustContains(t, "hit"), nil, Context{Before: intPtr(1)})
	if len(bgot.Report.Events) != 2 || bgot.Report.Events[0].Message != "完成" || strings.Contains(bgot.Report.Events[0].Raw, "\uFEFF") {
		t.Fatalf("BOM：%+v", bgot.Report.Events)
	}
}
