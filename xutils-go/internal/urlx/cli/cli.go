// Package cli 是 urlx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 exitx 的 internal/exitx/cli；不含解析算法（算法在 core）。
package cli

import (
	"errors"
	"fmt"
	"io"
	"os"
	"strings"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/urlx/core"
	"github.com/xutils/xutils-go/internal/urlx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	JSON      bool
	Quiet     bool
	Verbose   int
	NoColor   bool
	Help      bool
	Version   bool
	Normalize bool
	Set       []string
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度 parse（含 stdin 批处理）、encode/decode、join 或 set，返回进程退出码。
// stdin 由调用方注入；main 传 os.Stdin，测试注入 Reader。读 stdin 是 I/O。
func Run(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool) (exitCode int) {
	tracked := &resultOutput{ResultWriter: &cliio.ResultWriter{Writer: stdout}}
	diagnostics := &cliio.ResultWriter{Writer: stderr}
	stdout, stderr = tracked, diagnostics
	defer tracked.finish(stderr, diagnostics, &exitCode)

	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON

	switch rest[0] {
	case core.CommandEncode, core.CommandDecode, core.CommandJoin, core.CommandSet:
		if len(opts.Set) > 0 {
			return finish(stdout, stderr, opts, quiet, color, rejectSetFlag(rest[0]))
		}
		switch rest[0] {
		case core.CommandEncode, core.CommandDecode:
			return finish(stdout, stderr, opts, quiet, color, runCodec(rest))
		case core.CommandJoin:
			return finish(stdout, stderr, opts, quiet, color, runJoin(rest, opts.Normalize))
		default:
			return finish(stdout, stderr, opts, quiet, color, runSet(rest, opts.Normalize))
		}
	default:
		return runParseCLI(stdout, stderr, stdin, opts, rest, quiet, color)
	}
}

func rejectSetFlag(verb string) core.Outcome {
	return core.Outcome{
		Command:  verb,
		ExitCode: core.ExitUsage,
		Err: &core.Error{
			Code:    core.CodeUsageError,
			Message: "--set 只能用在默认 parse 入口，不能与 " + verb + " 动词混用",
		},
	}
}

func runParseCLI(stdout, stderr io.Writer, stdin io.Reader, opts Options, rest []string, quiet bool, color bool) int {
	if stdinMixed(rest) {
		return emitFatal(stdout, stderr, opts, core.CommandName, &core.Error{
			Code:    core.CodeUsageError,
			Message: "单独的 - 表示从 stdin 读 URL，不能与其他位置参数混用",
		}, core.ExitUsage)
	}
	if len(opts.Set) > 0 {
		if _, err := core.CollapseAssignments(opts.Set); err != nil {
			return emitFatal(stdout, stderr, opts, core.CommandSet, err, core.ExitUsage)
		}
		if stdinDash(rest) {
			return runStdinParse(stdout, stderr, stdin, opts, quiet, color)
		}
		if len(rest) > 1 {
			return finish(stdout, stderr, opts, quiet, color, core.Outcome{
				Command:  core.CommandSet,
				ExitCode: core.ExitUsage,
				Err: &core.Error{
					Code:    core.CodeUsageError,
					Message: fmt.Sprintf("多余参数：%s", redactJoined(rest[1:])),
				},
			})
		}
		return finish(stdout, stderr, opts, quiet, color, core.SetWith(rest[0], opts.Set, opts.Normalize))
	}
	if stdinDash(rest) {
		return runStdinParse(stdout, stderr, stdin, opts, quiet, color)
	}
	return finish(stdout, stderr, opts, quiet, color, runParse(rest, opts.Normalize))
}

func runStdinParse(stdout, stderr io.Writer, stdin io.Reader, opts Options, quiet bool, color bool) int {
	lines, err := readStdinURLs(stdin)
	if err != nil {
		return emitFatal(stdout, stderr, opts, core.CommandName, &core.Error{
			Code:    core.CodeIOError,
			Message: fmt.Sprintf("读取 stdin 失败：%v", err),
		}, core.ExitIO)
	}

	maxExit := core.ExitOK
	wroteHumanBlock := false
	useSet := len(opts.Set) > 0
	for _, line := range lines {
		var outcome core.Outcome
		if useSet {
			outcome = core.SetWith(line, opts.Set, opts.Normalize)
		} else {
			outcome = core.ParseWith(line, opts.Normalize)
		}
		if outcome.ExitCode > maxExit {
			maxExit = outcome.ExitCode
		}
		if opts.JSON {
			if outcome.ExitCode != core.ExitOK && outcome.Err != nil {
				fmt.Fprintf(stderr, "urlx: 错误：%s\n", output.DisplayField(core.RedactPassword(outcome.Err.Message)))
			}
			if outcome.Err != nil {
				outcome.Err.Message = core.RedactPassword(outcome.Err.Message)
			}
			if werr := output.WriteJSONL(stdout, outcome.Command, outcome.Result(), outcome.ExitCode == core.ExitOK, outcome.Err); werr != nil {
				reportOutputError(stdout, stderr, werr)
				return outputFailureCode(maxExit)
			}
			continue
		}
		if outcome.ExitCode != core.ExitOK {
			if outcome.Err != nil {
				fmt.Fprintf(stderr, "urlx: 错误：%s\n", output.DisplayField(core.RedactPassword(outcome.Err.Message)))
			}
			continue
		}
		if !quiet && opts.Verbose >= 1 {
			if outcome.Report != nil {
				output.WriteProgress(stderr, output.FormatSummary(outcome.Report), output.KindInfo, color)
			}
			if outcome.Set != nil {
				output.WriteProgress(stderr, output.FormatSetSummary(outcome.Set), output.KindInfo, color)
			}
		}
		if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
			fmt.Fprintln(stderr, output.FormatQueryCount(outcome.Report))
		}
		if useSet {
			if outcome.Set != nil {
				if _, werr := fmt.Fprintln(stdout, outcome.Set.Href); werr != nil {
					reportOutputError(stdout, stderr, werr)
					return outputFailureCode(maxExit)
				}
			}
			continue
		}
		if !opts.Quiet && wroteHumanBlock {
			if _, werr := fmt.Fprintln(stdout); werr != nil {
				reportOutputError(stdout, stderr, werr)
				return outputFailureCode(maxExit)
			}
		}
		if outcome.Report != nil {
			if s := output.FormatResult(outcome.Report, opts.Quiet); s != "" {
				if _, werr := fmt.Fprintln(stdout, s); werr != nil {
					reportOutputError(stdout, stderr, werr)
					return outputFailureCode(maxExit)
				}
			}
		}
		wroteHumanBlock = true
	}
	return maxExit
}

func finish(stdout, stderr io.Writer, opts Options, quiet bool, color bool, outcome core.Outcome) int {
	if outcome.ExitCode != core.ExitOK {
		cmd := outcome.Command
		if cmd == "" {
			cmd = core.CommandName
		}
		return emitFatal(stdout, stderr, opts, cmd, outcome.Err, outcome.ExitCode)
	}

	if !quiet && opts.Verbose >= 1 {
		if outcome.Report != nil {
			output.WriteProgress(stderr, output.FormatSummary(outcome.Report), output.KindInfo, color)
		}
		if outcome.Codec != nil {
			output.WriteProgress(stderr, output.FormatCodecSummary(outcome.Command, outcome.Codec), output.KindInfo, color)
		}
		if outcome.Join != nil {
			output.WriteProgress(stderr, output.FormatJoinSummary(outcome.Join), output.KindInfo, color)
		}
		if outcome.Set != nil {
			output.WriteProgress(stderr, output.FormatSetSummary(outcome.Set), output.KindInfo, color)
		}
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		fmt.Fprintln(stderr, output.FormatQueryCount(outcome.Report))
	}

	return emitOutcome(stdout, stderr, opts, outcome)
}

func runParse(rest []string, normalize bool) core.Outcome {
	if len(rest) > 1 {
		return core.Outcome{
			Command:  core.CommandName,
			ExitCode: core.ExitUsage,
			Err: &core.Error{
				Code:    core.CodeUsageError,
				Message: fmt.Sprintf("多余参数：%s", redactJoined(rest[1:])),
			},
		}
	}
	return core.ParseWith(rest[0], normalize)
}

func runCodec(rest []string) core.Outcome {
	cmd := rest[0]
	if len(rest) == 1 {
		return core.Outcome{
			Command:  cmd,
			ExitCode: core.ExitUsage,
			Err: &core.Error{
				Code:    core.CodeUsageError,
				Message: fmt.Sprintf("%s 需要 <s>（例如：urlx %s \"中文 文件.txt\"）", cmd, cmd),
			},
		}
	}
	if len(rest) > 2 {
		return core.Outcome{
			Command:  cmd,
			ExitCode: core.ExitUsage,
			Err: &core.Error{
				Code:    core.CodeUsageError,
				Message: fmt.Sprintf("多余参数：%s", redactJoined(rest[2:])),
			},
		}
	}
	if cmd == core.CommandEncode {
		return core.Encode(rest[1])
	}
	return core.Decode(rest[1])
}

func runJoin(rest []string, normalize bool) core.Outcome {
	if len(rest) < 3 {
		return core.Outcome{
			Command:  core.CommandJoin,
			ExitCode: core.ExitUsage,
			Err: &core.Error{
				Code:    core.CodeUsageError,
				Message: "join 需要 <base> <ref>（例如：urlx join \"https://example.com/api/\" \"../users\"）",
			},
		}
	}
	if len(rest) > 3 {
		return core.Outcome{
			Command:  core.CommandJoin,
			ExitCode: core.ExitUsage,
			Err: &core.Error{
				Code:    core.CodeUsageError,
				Message: fmt.Sprintf("多余参数：%s", redactJoined(rest[3:])),
			},
		}
	}
	return core.JoinWith(rest[1], rest[2], normalize)
}

func runSet(rest []string, normalize bool) core.Outcome {
	if len(rest) < 3 {
		return core.Outcome{
			Command:  core.CommandSet,
			ExitCode: core.ExitUsage,
			Err: &core.Error{
				Code:    core.CodeUsageError,
				Message: "set 需要 <url> <key>=<value>...（例如：urlx set \"https://example.com/search?q=old\" \"q=xutils\"）",
			},
		}
	}
	return core.SetWith(rest[1], rest[2:], normalize)
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope；stdin 批处理为 JSONL）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（parse 一行 normalized；parse --set / set 一行 href；encode/decode 一行 output；join 一行 resolved）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVar(&opts.Normalize, "normalize", false, "parse/join/set：剥 http:80 与 https:443，scheme 小写；缺省关")
	fs.StringArrayVar(&opts.Set, "set", nil, "可重复。仅 parse 入口：覆盖 query（key=value），与动词 set 同源；encode/decode/join/set 动词禁用")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	var shell string
	fs.StringVar(&shell, "completion", "", "单独输出补全脚本，可选 bash、zsh 或 pwsh")
	fs.Usage = func() {}

	err := fs.Parse(args)
	if fs.Changed("completion") || (err != nil && completionRequested(args)) {
		return opts, nil, writeCompletion(args, shell, stdout, stderr), true
	}
	if err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := core.RedactPassword(err.Error())
		fmt.Fprintln(stderr, output.FormatError(core.RedactPassword(cliio.FlagError(err))))
		fmt.Fprintf(stderr, "运行 'urlx --help' 查看用法。\n")
		if wantJSON {
			_ = output.WriteJSON(stdout, core.CommandName, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return opts, nil, core.ExitUsage, true
	}

	if opts.Help {
		printHelp(stdout, fs)
		return opts, nil, core.ExitOK, true
	}
	if opts.Version {
		fmt.Fprintf(stdout, "%s %s\n", core.ToolName, core.Version)
		return opts, nil, core.ExitOK, true
	}

	rest = fs.Args()
	if len(rest) == 0 {
		return opts, nil, emitFatal(stdout, stderr, opts, core.CommandName, &core.Error{
			Code:    core.CodeUsageError,
			Message: "需要 <url>（例如：urlx \"https://example.com/\"）",
		}, core.ExitUsage), true
	}
	return opts, rest, 0, false
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	_, _ = io.WriteString(w, helpHeader)
	_, _ = io.WriteString(w, "选项：\n")
	_, _ = io.WriteString(w, fs.FlagUsages())
	_, _ = io.WriteString(w, "\n"+helpExamples)
}

func emitFatal(stdout, stderr io.Writer, opts Options, command string, e *core.Error, code int) int {
	if e == nil {
		e = &core.Error{Code: core.CodeUsageError, Message: "未知错误"}
	}
	e.Message = core.RedactPassword(e.Message)
	fmt.Fprintf(stderr, "urlx: 错误：%s\n", output.DisplayField(e.Message))
	if opts.JSON {
		if werr := output.WriteJSON(stdout, command, nil, false, e); werr != nil {
			reportOutputError(stdout, stderr, werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Command, outcome.Result(), ok, outcome.Err); werr != nil {
			reportOutputError(stdout, stderr, werr)
			return outputFailureCode(outcome.ExitCode)
		}
		return outcome.ExitCode
	}
	if outcome.Codec != nil {
		if _, werr := fmt.Fprintln(stdout, outcome.Codec.Output); werr != nil {
			reportOutputError(stdout, stderr, werr)
			return outputFailureCode(outcome.ExitCode)
		}
		return outcome.ExitCode
	}
	if outcome.Join != nil {
		if _, werr := fmt.Fprintln(stdout, outcome.Join.Resolved); werr != nil {
			reportOutputError(stdout, stderr, werr)
			return outputFailureCode(outcome.ExitCode)
		}
		return outcome.ExitCode
	}
	if outcome.Set != nil {
		if _, werr := fmt.Fprintln(stdout, outcome.Set.Href); werr != nil {
			reportOutputError(stdout, stderr, werr)
			return outputFailureCode(outcome.ExitCode)
		}
		return outcome.ExitCode
	}
	if outcome.Report != nil {
		if s := output.FormatResult(outcome.Report, opts.Quiet); s != "" {
			if _, werr := fmt.Fprintln(stdout, s); werr != nil {
				reportOutputError(stdout, stderr, werr)
				return outputFailureCode(outcome.ExitCode)
			}
		}
	}
	return outcome.ExitCode
}

func redactJoined(parts []string) string {
	redacted := make([]string, len(parts))
	for i, p := range parts {
		redacted[i] = core.RedactPassword(p)
	}
	return strings.Join(redacted, " ")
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
