// Package cli 是 driftx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 urlx 的 internal/urlx/cli；不含采集/比较算法（算法在 core）。
package cli

import (
	"errors"
	"fmt"
	"io"
	"os"
	"strings"

	"github.com/spf13/pflag"

	"github.com/xutils/xutils-go/internal/driftx/core"
	"github.com/xutils/xutils-go/internal/driftx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	JSON         bool
	Quiet        bool
	Verbose      int
	NoColor      bool
	DryRun       bool
	Help         bool
	Version      bool
	ScopeRaw     []string
	Scope        core.Scope
	ProbeVersion bool
	ToolsFile    string
	VarsFile     string
	VarsFileSet  bool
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
	return RunWith(args, stdout, stderr, stderrIsTTY, core.DefaultProbe())
}

// RunWith 允许测试注入 Probe（环境块 / LookPath / 时钟是 I/O）。
func RunWith(args []string, stdout, stderr io.Writer, stderrIsTTY bool, probe core.Probe) int {
	opts, cmd, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	_ = color
	quiet := opts.Quiet || opts.JSON

	var outcome core.Outcome
	switch cmd {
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
			Err:      &core.Error{Code: core.CodeUsageError, Message: "需要子命令 snapshot、diff 或 check"},
		}
	}

	if !quiet && outcome.Snapshot != nil {
		for _, w := range outcome.Snapshot.Warnings {
			fmt.Fprintf(stderr, "driftx: %s\n", w)
		}
	}
	if !quiet && outcome.Check != nil {
		for _, w := range outcome.Check.Warnings {
			fmt.Fprintf(stderr, "driftx: %s\n", w)
		}
	}

	if !quiet && opts.Verbose >= 1 {
		switch {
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
	if opts.ToolsFile != "" {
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
	doc, warns := core.CaptureEx(probe, core.CaptureConfig{Scope: opts.Scope, ProbeVersion: opts.ProbeVersion, ExtraTools: extra, ExtraVars: extraVars})
	rep := core.NewSnapshotReport(file, opts.DryRun, doc, opts.Scope)
	rep.Warnings = warns
	if !opts.DryRun {
		if e := core.WriteDocument(file, doc); e != nil {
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
	_ = opts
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
	rep := core.DiffDocumentsWithScope(leftPath, rightPath, left, right, opts.Scope)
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
	var extra []string
	if opts.ToolsFile != "" {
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
		Scope:        opts.Scope,
		ProbeVersion: opts.ProbeVersion,
		ExtraTools:   extra,
		ExtraVars:    extraVars,
	})
	diff := core.DiffDocumentsWithScope(baseline, core.CurrentSide, doc, current, opts.Scope)
	rep := &core.CheckReport{
		Baseline:     baseline,
		Scope:        opts.Scope.Names(),
		ProbeVersion: opts.ProbeVersion,
		CapturedAt:   current.CapturedAt,
		Diff:         diff,
		Warnings:     warns,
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
	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVar(&opts.DryRun, "dry-run", false, "snapshot 采集但不写文件；diff 与 check 上忽略")
	fs.StringArrayVar(&opts.ScopeRaw, "scope", nil, "采集/比较范围：path / tools / env（可重复或逗号分隔；缺省全开）")
	fs.BoolVar(&opts.ProbeVersion, "probe-version", false, "snapshot 与 check 对已找到的工具只读探测版本（缺省关；diff 上忽略）")
	fs.StringVar(&opts.ToolsFile, "tools-file", "", "snapshot 与 check 的额外工具名清单（一行一个；缺省不加；diff 上忽略）")
	fs.StringVar(&opts.VarsFile, "vars-file", "", "snapshot 与 check 的额外变量名清单（一行一个；缺省不加；diff 上忽略）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")
	fs.Usage = func() {}

	if err := fs.Parse(passthrough); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, cmd, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "driftx: %s\n", msg)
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

	if opts.Help {
		printHelp(stdout, fs)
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
	opts.VarsFileSet = fs.Changed("vars-file")

	rest = fs.Args()
	if cmd == "" {
		msg := "需要子命令 snapshot、diff 或 check"
		if len(rest) > 0 {
			msg = fmt.Sprintf("未知子命令 %q（需要 snapshot、diff 或 check）", rest[0])
		}
		return opts, core.ToolName, nil, emitFatal(stdout, stderr, opts, core.ToolName, &core.Error{
			Code:    core.CodeUsageError,
			Message: msg,
		}, core.ExitUsage), true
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
			if a == "snapshot" || a == "diff" || a == "check" {
				cmd = a
				continue
			}
		}
		rest = append(rest, a)
		if (a == "--scope" || a == "--tools-file" || a == "--vars-file") && i+1 < len(args) {
			i++
			rest = append(rest, args[i])
		}
	}
	return cmd, rest
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader)
	fmt.Fprint(w, "选项：\n")
	fmt.Fprint(w, fs.FlagUsages())
	fmt.Fprint(w, "\n"+helpExamples)
}

func emitFatal(stdout, stderr io.Writer, opts Options, command string, e *core.Error, code int) int {
	if e == nil {
		e = &core.Error{Code: core.CodeUsageError, Message: "未知错误"}
	}
	fmt.Fprintf(stderr, "driftx: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, command, nil, false, e); werr != nil {
			fmt.Fprintf(stderr, "driftx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emit(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Command, outcome.Result(), ok, outcome.Err); werr != nil {
			fmt.Fprintf(stderr, "driftx: 输出错误：%v\n", werr)
		}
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
