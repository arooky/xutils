// Package cli 是 driftx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 urlx 的 internal/urlx/cli；不含采集/比较算法（算法在 core）。
package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/signal"
	"strings"
	"time"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/driftx/core"
	"github.com/xutils/xutils-go/internal/driftx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	UseSnapshotScope bool
	NativePath       bool
	EnvStateOnly     bool
	EnvValues        bool
	Diagnostics      *core.Diagnostics
	JSON             bool
	Quiet            bool
	Verbose          int
	NoColor          bool
	DryRun           bool
	Help             bool
	Version          bool
	ScopeRaw         []string
	Scope            core.Scope
	ProbeVersion     bool
	ToolsFile        string
	ToolsFileSet     bool
	VarsFile         string
	VarsFileSet      bool
	Completion       string
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 使用 DefaultProbe 执行一次命令。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	signals := make(chan os.Signal, 1)
	signal.Notify(signals, interruptSignals()...)
	defer signal.Stop(signals)
	caught := make(chan os.Signal, 1)
	go func() {
		select {
		case sig := <-signals:
			caught <- sig
			cancel()
		case <-ctx.Done():
		}
	}()
	p := core.DefaultProbe()
	p.Context = ctx
	p.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		return core.ProbeToolVersionContext(ctx, path, args, timeout)
	}
	code := RunWith(args, stdout, stderr, stderrIsTTY, p)
	select {
	case sig := <-caught:
		return exitForSignal(sig)
	default:
		return code
	}
}

// RunWith 允许测试注入 Probe（环境块 / LookPath / 时钟是 I/O）。
func RunWith(args []string, stdout, stderr io.Writer, stderrIsTTY bool, probe core.Probe) (code int) {
	tracked := &cliio.ResultWriter{Writer: stdout}
	stdout = tracked
	defer func() {
		if err := tracked.Err(); err != nil {
			fmt.Fprintf(stderr, "driftx: 无法写入输出：%v\n", err)
			code = 1
		}
	}()
	opts, cmd, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	_ = color
	quiet := opts.Quiet || opts.JSON

	var outcome core.Outcome
	switch cmd {
	case "verify":
		outcome = core.Verify(rest[0], probe, opts.ProbeVersion)
	case "snapshot":
		outcome = runSnapshot(opts, rest, probe)
	case "diff":
		outcome = runDiff(opts, rest)
	case "check":
		outcome = runCheck(opts, rest, probe)
	default:
		outcome = core.Outcome{
			Command:  core.ToolName,
			ExitCode: core.ExitUsage,
			Err:      &core.Error{Code: core.CodeUsageError, Message: "需要子命令 snapshot、diff、check 或 verify"},
		}
	}

	if probe.Context != nil && probe.Context.Err() != nil {
		fmt.Fprintln(stderr, "driftx: 已取消，未发布采集结果")
		return 130
	}
	if !quiet && opts.Diagnostics == nil && outcome.Snapshot != nil {
		for _, w := range outcome.Snapshot.Warnings {
			fmt.Fprintf(stderr, "driftx: %s\n", w)
		}
	}
	if !quiet && opts.Diagnostics == nil && outcome.Check != nil {
		for _, w := range outcome.Check.Warnings {
			fmt.Fprintf(stderr, "driftx: %s\n", w)
		}
	}

	if !quiet && opts.Diagnostics != nil && outcome.Result() != nil {
		for _, n := range opts.Diagnostics.Notes {
			name := ""
			if n.Name != "" {
				name = fmt.Sprintf(" %q", n.Name)
			}
			fmt.Fprintf(stderr, "driftx: %s/%s%s %s\n", n.Side, n.Scope, name, n.Message)
		}
	}

	if !quiet && opts.Verbose >= 1 {
		switch {
		case outcome.Verify != nil:
			output.WriteProgress(stderr, fmt.Sprintf("已检查 %d 项项目环境要求", len(outcome.Verify.Checks)), output.KindInfo, color)
		case outcome.Snapshot != nil:
			output.WriteProgress(stderr, output.FormatSnapshotVerbose(outcome.Snapshot), output.KindInfo, color)
		case outcome.Check != nil:
			output.WriteProgress(stderr, output.FormatCheckVerbose(outcome.Check), output.KindInfo, color)
		case outcome.Diff != nil:
			output.WriteProgress(stderr, output.FormatDiffVerbose(outcome.Diff), output.KindInfo, color)
		}
	}

	return emit(stdout, stderr, opts, outcome)
}

func runSnapshot(opts Options, rest []string, probe core.Probe) core.Outcome {
	out := core.Outcome{Command: "snapshot"}
	if len(rest) == 0 {
		out.ExitCode = core.ExitUsage
		out.Err = &core.Error{Code: core.CodeUsageError, Message: "snapshot 需要 <file>（例如：driftx snapshot env.json）"}
		return out
	}
	if len(rest) > 1 {
		out.ExitCode = core.ExitUsage
		out.Err = &core.Error{Code: core.CodeUsageError, Message: fmt.Sprintf("多余参数：%s", strings.Join(rest[1:], " "))}
		return out
	}
	file := rest[0]
	if e := core.CheckUserPath(file); e != nil {
		out.ExitCode = core.ExitCodeFor(e)
		out.Err = e
		return out
	}
	var extra []string
	if opts.ToolsFileSet {
		names, e := core.ReadToolsFile(opts.ToolsFile)
		if e != nil {
			out.ExitCode = core.ExitCodeFor(e)
			out.Err = e
			return out
		}
		extra = names
	}
	var extraVars []string
	if opts.VarsFileSet {
		names, e := core.ReadVarsFile(opts.VarsFile)
		if e != nil {
			out.ExitCode = core.ExitCodeFor(e)
			out.Err = e
			return out
		}
		extraVars = names
	}
	if e := core.CheckSnapshotDestination(file); e != nil {
		out.ExitCode = core.ExitCodeFor(e)
		out.Err = e
		return out
	}
	doc, warns := core.CaptureEx(probe, core.CaptureConfig{
		// 只改变新快照。check 和 diff 仍由已有基线决定比较语义。
		EnvStateOnly: opts.Scope.Env && !opts.EnvValues,
		Scope:        opts.Scope,
		ProbeVersion: opts.ProbeVersion,
		ExtraTools:   extra,
		ExtraVars:    extraVars,
		Diagnostics:  opts.Diagnostics,
		NativePath:   opts.NativePath,
	})
	if doc == nil || (probe.Context != nil && probe.Context.Err() != nil) {
		return out
	}
	rep := core.NewSnapshotReport(file, opts.DryRun, doc, opts.Scope)
	rep.Diagnostics = opts.Diagnostics
	rep.Warnings = warns
	if !opts.DryRun {
		if e := core.WriteDocumentContext(probe.Context, file, doc); e != nil {
			out.ExitCode = core.ExitCodeFor(e)
			out.Err = e
			return out
		}
		rep.Written = true
	}
	out.Snapshot = rep
	out.ExitCode = core.ExitOK
	return out
}

func runDiff(opts Options, rest []string) core.Outcome {
	out := core.Outcome{Command: "diff"}
	if len(rest) < 2 {
		out.ExitCode = core.ExitUsage
		out.Err = &core.Error{Code: core.CodeUsageError, Message: "diff 需要 <left> <right>（例如：driftx diff before.json after.json）"}
		return out
	}
	if len(rest) > 2 {
		out.ExitCode = core.ExitUsage
		out.Err = &core.Error{Code: core.CodeUsageError, Message: fmt.Sprintf("多余参数：%s", strings.Join(rest[2:], " "))}
		return out
	}
	leftPath, rightPath := rest[0], rest[1]
	left, e := core.ReadDocument(leftPath)
	if e != nil {
		out.ExitCode = core.ExitCodeFor(e)
		out.Err = e
		return out
	}
	right, e := core.ReadDocument(rightPath)
	if e != nil {
		out.ExitCode = core.ExitCodeFor(e)
		out.Err = e
		return out
	}
	if opts.Scope.Env && (opts.EnvStateOnly || left.Schema == core.StateSchema || right.Schema == core.StateSchema) {
		for _, doc := range []*core.Document{left, right} {
			if e := doc.ValidateStateSource(); e != nil {
				out.ExitCode, out.Err = core.ExitCodeFor(e), e
				return out
			}
		}
	}
	rep := core.CompareDocuments(leftPath, rightPath, left, right, opts.Scope, opts.NativePath, opts.EnvStateOnly)
	opts.Diagnostics.Compare(left, right, opts.Scope, false)
	rep.Diagnostics = opts.Diagnostics
	out.Diff = rep
	if rep.Identical {
		out.ExitCode = core.ExitOK
		return out
	}
	out.ExitCode = core.ExitDiffer
	out.Err = &core.Error{Code: core.CodeNotIdentical, Message: "snapshots differ"}
	return out
}

// 基线必须先于清单验证，不据基线扩大采集或执行历史路径。
func runCheck(opts Options, rest []string, probe core.Probe) core.Outcome {
	out := core.Outcome{Command: "check"}
	if len(rest) == 0 {
		out.ExitCode = core.ExitUsage
		out.Err = &core.Error{Code: core.CodeUsageError, Message: "check 需要 <baseline>（例如：driftx check env.json）"}
		return out
	}
	if len(rest) > 1 {
		out.ExitCode = core.ExitUsage
		out.Err = &core.Error{Code: core.CodeUsageError, Message: fmt.Sprintf("多余参数：%s", strings.Join(rest[1:], " "))}
		return out
	}
	baseline := rest[0]
	if e := core.CheckUserPath(baseline); e != nil {
		out.ExitCode = core.ExitCodeFor(e)
		out.Err = e
		return out
	}
	doc, e := core.ReadDocument(baseline)
	if e != nil {
		out.ExitCode = core.ExitCodeFor(e)
		out.Err = e
		return out
	}
	var recorded *core.Document
	if opts.UseSnapshotScope {
		scope, e := doc.SnapshotScope()
		if e != nil {
			out.ExitCode, out.Err = core.ExitCodeFor(e), e
			return out
		}
		recorded = doc
		opts.Scope = scope
		opts.NativePath = doc.NativePath != nil && *doc.NativePath
		if opts.Diagnostics != nil {
			opts.Diagnostics.NativePath = opts.NativePath
		}
	}
	stateOnly := opts.Scope.Env && (opts.EnvStateOnly || doc.Schema == core.StateSchema)
	if stateOnly {
		if e := doc.ValidateStateSource(); e != nil {
			out.ExitCode, out.Err = core.ExitCodeFor(e), e
			return out
		}
	}
	var extra []string
	if opts.ToolsFileSet {
		names, te := core.ReadToolsFile(opts.ToolsFile)
		if te != nil {
			out.ExitCode = core.ExitCodeFor(te)
			out.Err = te
			return out
		}
		extra = names
	}
	var extraVars []string
	if opts.VarsFileSet {
		names, ve := core.ReadVarsFile(opts.VarsFile)
		if ve != nil {
			out.ExitCode = core.ExitCodeFor(ve)
			out.Err = ve
			return out
		}
		extraVars = names
	}
	current, warns := core.CaptureEx(probe, core.CaptureConfig{
		Recorded:     recorded,
		EnvStateOnly: stateOnly,
		Diagnostics:  opts.Diagnostics,
		NativePath:   opts.NativePath,
		Scope:        opts.Scope,
		ProbeVersion: opts.ProbeVersion,
		ExtraTools:   extra,
		ExtraVars:    extraVars,
	})
	if current == nil || (probe.Context != nil && probe.Context.Err() != nil) {
		return out
	}
	base := doc
	if recorded != nil && opts.Scope.Tools {
		base = doc.LocationOnly()
	}
	diff := core.CompareDocuments(baseline, core.CurrentSide, base, current, opts.Scope, opts.NativePath, stateOnly)
	opts.Diagnostics.Compare(doc, current, opts.Scope, true)
	rep := &core.CheckReport{
		Diagnostics:  opts.Diagnostics,
		Baseline:     baseline,
		Scope:        opts.Scope.Names(),
		ProbeVersion: opts.ProbeVersion,
		CapturedAt:   current.CapturedAt,
		Diff:         diff,
		Warnings:     warns,
	}
	rep.UseSnapshotScope = opts.UseSnapshotScope
	if opts.UseSnapshotScope && opts.Scope.Tools {
		rep.ToolsComparison = "location_only"
	}
	out.Check = rep
	if diff.Identical {
		out.ExitCode = core.ExitOK
		return out
	}
	out.ExitCode = core.ExitDiffer
	out.Err = &core.Error{Code: core.CodeNotIdentical, Message: "snapshots differ"}
	return out
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, cmd string, rest []string, code int, handled bool) {
	cmd, passthrough := extractCommand(args)

	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false
	fs.BoolVar(&opts.JSON, "json", false, "输出 JSON 结果")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVar(&opts.DryRun, "dry-run", false, "只采集与预览，不写快照")
	fs.StringArrayVar(&opts.ScopeRaw, "scope", nil, "采集/比较范围：path / tools / env（可重复或逗号分隔；缺省全开）")
	diagnostics := fs.Bool("diagnostics", false, "说明未采集、未知与失败原因，JSON 增加 diagnostics")
	fs.BoolVar(&opts.UseSnapshotScope, "use-snapshot-scope", false, "check 复用 v2 采集范围和名单，不执行版本探测")
	fs.BoolVar(&opts.EnvStateOnly, "env-state-only", false, "环境变量只记录或比较未设置、空、非空三种状态（范围须包含 env）")
	fs.BoolVar(&opts.EnvValues, "env-values", false, "仅 snapshot，显式采集环境变量原值（范围须包含 env）")
	fs.BoolVar(&opts.NativePath, "native-path", false, "按系统规则拆分 PATH 并保留有效空白，比较时请使用相同模式")
	fs.BoolVar(&opts.ProbeVersion, "probe-version", false, "查询已找到工具的版本（每项最多1秒）")
	fs.StringVar(&opts.ToolsFile, "tools-file", "", "追加工具名清单（UTF-8，每行一个）")
	fs.StringVar(&opts.VarsFile, "vars-file", "", "追加变量名清单（UTF-8，每行一个）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")
	fs.StringVar(&opts.Completion, "completion", "", "生成 shell 补全：bash / zsh / pwsh（独立使用）")
	fs.Usage = func() {}

	if err := fs.Parse(passthrough); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs, cmd)
			return opts, cmd, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "driftx: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'driftx --help' 查看用法。\n")
		command := cmd
		if command == "" {
			command = core.ToolName
		}
		if wantJSON {
			_ = output.WriteJSON(stdout, command, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return opts, cmd, nil, core.ExitUsage, true
	}

	if code, handled := handleCompletion(args, cmd, fs, opts.Completion, stdout, stderr); handled {
		return opts, cmd, nil, code, true
	}
	if opts.Help {
		printHelp(stdout, fs, cmd)
		return opts, cmd, nil, core.ExitOK, true
	}
	if opts.Version {
		fmt.Fprintf(stdout, "%s %s\n", core.ToolName, core.Version)
		return opts, cmd, nil, core.ExitOK, true
	}

	scope, se := core.ParseScopeTokens(opts.ScopeRaw)
	if se != nil {
		return opts, cmd, nil, emitFatal(stdout, stderr, opts, commandOrTool(cmd), se, core.ExitUsage), true
	}
	opts.Scope = scope
	opts.ToolsFileSet = fs.Changed("tools-file")
	opts.VarsFileSet = fs.Changed("vars-file")

	rest = fs.Args()
	if cmd == "" {
		msg := "需要子命令 snapshot、diff、check 或 verify"
		if len(rest) > 0 {
			msg = fmt.Sprintf("未知子命令 %q（需要 snapshot、diff、check 或 verify）", rest[0])
		}
		return opts, core.ToolName, nil, emitFatal(stdout, stderr, opts, core.ToolName, &core.Error{
			Code:    core.CodeUsageError,
			Message: msg,
		}, core.ExitUsage), true
	}
	if cmd == "verify" {
		invalid := false
		fs.Visit(func(f *pflag.Flag) {
			if !verifyFlag(f.Name) {
				invalid = true
			}
		})
		if len(rest) != 1 || invalid {
			e := &core.Error{Code: core.CodeUsageError, Message: "verify 需要一份要求文件，仅支持通用选项与 --probe-version"}
			return opts, cmd, nil, emitFatal(stdout, stderr, opts, cmd, e, core.ExitUsage), true
		}
	}
	if fs.Changed("use-snapshot-scope") && cmd != "check" {
		e := &core.Error{Code: core.CodeUsageError, Message: "--use-snapshot-scope 仅适用于 check"}
		return opts, cmd, nil, emitFatal(stdout, stderr, opts, cmd, e, core.ExitUsage), true
	}
	if fs.Changed("env-values") && (cmd != "snapshot" || !opts.Scope.Env || fs.Changed("env-state-only")) {
		e := &core.Error{Code: core.CodeUsageError, Message: "--env-values 仅适用于包含 env 的 snapshot，不能与 --env-state-only 同用"}
		return opts, cmd, nil, emitFatal(stdout, stderr, opts, cmd, e, core.ExitUsage), true
	}
	if opts.UseSnapshotScope && (fs.Changed("scope") || opts.ToolsFileSet || opts.VarsFileSet ||
		fs.Changed("native-path") || fs.Changed("probe-version") || fs.Changed("env-state-only") && !opts.EnvStateOnly) {
		e := &core.Error{Code: core.CodeUsageError, Message: "复用快照范围时不能另选范围、清单、PATH 模式、变量原值或版本探测"}
		return opts, cmd, nil, emitFatal(stdout, stderr, opts, cmd, e, core.ExitUsage), true
	}
	if opts.EnvStateOnly && !opts.Scope.Env {
		e := &core.Error{Code: core.CodeUsageError, Message: "--env-state-only 需要 --scope 包含 env"}
		return opts, cmd, nil, emitFatal(stdout, stderr, opts, cmd, e, core.ExitUsage), true
	}
	if *diagnostics {
		opts.Diagnostics = &core.Diagnostics{NativePath: opts.NativePath, Notes: []core.Note{}}
	}
	return opts, cmd, rest, 0, false
}

func extractCommand(args []string) (cmd string, rest []string) {
	rest = make([]string, 0, len(args))
	seenPositional := false
	for i := 0; i < len(args); i++ {
		a := args[i]
		if a == "--" {
			rest = append(rest, args[i:]...)
			break
		}
		if !seenPositional && !strings.HasPrefix(a, "-") {
			seenPositional = true
			if a == "snapshot" || a == "diff" || a == "check" || a == "verify" {
				cmd = a
				continue
			}
		}
		rest = append(rest, a)
		if (a == "--scope" || a == "--tools-file" || a == "--vars-file" || a == "--completion") && i+1 < len(args) {
			i++
			rest = append(rest, args[i])
		}
	}
	return cmd, rest
}

func verifyFlag(name string) bool {
	switch name {
	case "help", "version", "json", "quiet", "verbose", "no-color", "probe-version":
		return true
	}
	return false
}

func printHelp(w io.Writer, fs *pflag.FlagSet, command string) {
	header, examples := helpForCommand(command)
	fmt.Fprint(w, header)
	fmt.Fprint(w, "选项：\n")
	filtered := pflag.NewFlagSet("help", pflag.ContinueOnError)
	filtered.SortFlags = false
	fs.VisitAll(func(f *pflag.Flag) {
		if command == "verify" && !verifyFlag(f.Name) {
			return
		}
		if command == "diff" && (f.Name == "dry-run" || f.Name == "probe-version" || f.Name == "tools-file" || f.Name == "vars-file") {
			return
		}
		if command != "" && command != "check" && f.Name == "use-snapshot-scope" {
			return
		}
		if command != "" && command != "snapshot" && f.Name == "env-values" {
			return
		}
		if command == "check" && f.Name == "dry-run" {
			return
		}
		filtered.AddFlag(f)
	})
	fmt.Fprint(w, filtered.FlagUsages())
	fmt.Fprint(w, "\n"+examples)
}

func emitFatal(stdout, stderr io.Writer, opts Options, command string, e *core.Error, code int) int {
	if e == nil {
		e = &core.Error{Code: core.CodeUsageError, Message: "未知错误"}
	}
	fmt.Fprintf(stderr, "driftx: 错误：%s\n", e.Message)
	if opts.JSON {
		_ = output.WriteJSON(stdout, command, nil, false, e)
	}
	return code
}

func emit(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		_ = output.WriteJSON(stdout, outcome.Command, outcome.Result(), ok, outcome.Err)
		return outcome.ExitCode
	}
	if outcome.Verify != nil {
		_, _ = io.WriteString(stdout, output.FormatVerify(outcome.Verify, opts.Quiet))
		return outcome.ExitCode
	}
	if outcome.Snapshot != nil {
		if s := output.FormatSnapshot(outcome.Snapshot, opts.Quiet); s != "" {
			fmt.Fprintln(stdout, s)
		}
		return outcome.ExitCode
	}
	if outcome.Check != nil {
		if s := output.FormatCheck(outcome.Check, opts.Quiet); s != "" {
			fmt.Fprintln(stdout, s)
		}
		return outcome.ExitCode
	}
	if outcome.Diff != nil {
		if s := output.FormatDiff(outcome.Diff, opts.Quiet); s != "" {
			fmt.Fprintln(stdout, s)
		}
		return outcome.ExitCode
	}
	if outcome.Err != nil {
		fmt.Fprintf(stderr, "driftx: 错误：%s\n", outcome.Err.Message)
	}
	return outcome.ExitCode
}

func commandOrTool(cmd string) string {
	if cmd == "" {
		return core.ToolName
	}
	return cmd
}

func containsArg(args []string, want string) bool {
	for _, a := range args {
		if a == "--" {
			return false
		}
		if a == want {
			return true
		}
	}
	return false
}

func colorFrom(noColorFlag, tty bool) bool {
	if noColorFlag {
		return false
	}
	if os.Getenv("NO_COLOR") != "" {
		return false
	}
	return tty
}
