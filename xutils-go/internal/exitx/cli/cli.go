// Package cli 是 exitx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 emptyx 的 internal/emptyx/cli；不含查表（查表在 core）。
package cli

import (
	"errors"
	"fmt"
	"io"
	"os"
	"strings"

	"github.com/spf13/pflag"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"github.com/xutils/xutils-go/internal/exitx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	JSON    bool
	Quiet   bool
	Verbose int
	NoColor bool
	Help    bool
	Version bool
	Domain  []string
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度一次解释，返回进程退出码。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON

	domains, errObj := core.ParseDomainTokens(opts.Domain)
	if errObj != nil {
		cmd := commandOf(rest)
		return emitFatal(stdout, stderr, opts, cmd, errObj, core.ExitInvalidInput)
	}

	var outcome core.Outcome
	if rest[0] == core.CommandLast {
		if len(rest) > 1 {
			return emitFatal(stdout, stderr, opts, core.CommandLast, &core.Error{
				Code:    core.CodeUsageError,
				Message: fmt.Sprintf("多余参数：%s", strings.Join(rest[1:], " ")),
			}, core.ExitUsage)
		}
		raw, present := os.LookupEnv(core.EnvLastExit)
		outcome = core.ExplainLast(raw, present, domains)
	} else {
		if len(rest) > 1 {
			return emitFatal(stdout, stderr, opts, core.CommandName, &core.Error{
				Code:    core.CodeUsageError,
				Message: fmt.Sprintf("多余参数：%s", strings.Join(rest[1:], " ")),
			}, core.ExitUsage)
		}
		outcome = core.ExplainWithDomains(rest[0], domains)
	}
	if outcome.ExitCode != core.ExitOK {
		return emitFatal(stdout, stderr, opts, outcome.Command, outcome.Err, outcome.ExitCode)
	}

	if !quiet && opts.Verbose >= 1 && outcome.Report != nil {
		output.WriteProgress(stderr, output.FormatSummary(outcome.Report), output.KindInfo, color)
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		for _, m := range outcome.Report.Matches {
			fmt.Fprintln(stderr, output.FormatMatchLine(m))
		}
	}

	_ = color
	return emitOutcome(stdout, stderr, opts, outcome)
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（每行一个符号名）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.StringArrayVar(&opts.Domain, "domain", nil, "只列出指定域（posix / win32 / ntstatus / errno；可重复）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	fs.Usage = func() {}

	if err := fs.Parse(protectNegativeCodes(args)); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "exitx: %s\n", msg)
		fmt.Fprintf(stderr, "运行 'exitx --help' 查看用法。\n")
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
			Message: "需要 <code> 或 last（例如：exitx 127）",
		}, core.ExitUsage), true
	}
	return opts, rest, 0, false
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
	if command == "" {
		command = core.CommandName
	}
	fmt.Fprintf(stderr, "exitx: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, command, nil, false, e); werr != nil {
			fmt.Fprintf(stderr, "exitx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Command, outcome.Report, ok, outcome.Err); werr != nil {
			fmt.Fprintf(stderr, "exitx: 输出错误：%v\n", werr)
		}
		return outcome.ExitCode
	}
	if outcome.Report != nil {
		if s := output.FormatResult(outcome.Report, opts.Quiet); s != "" {
			fmt.Fprintln(stdout, s)
		}
	}
	return outcome.ExitCode
}

// protectNegativeCodes 让「-1073741819」这类有符号十进制不被 pflag 当成未知 flag。
func protectNegativeCodes(args []string) []string {
	for i, a := range args {
		if a == "--" {
			return args
		}
		if len(a) > 1 && a[0] == '-' && a[1] >= '0' && a[1] <= '9' {
			out := make([]string, 0, len(args)+1)
			out = append(out, args[:i]...)
			out = append(out, "--")
			out = append(out, args[i:]...)
			return out
		}
	}
	return args
}

func commandOf(rest []string) string {
	if len(rest) > 0 && rest[0] == core.CommandLast {
		return core.CommandLast
	}
	return core.CommandName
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
