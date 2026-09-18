// Package cli 是 logx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 urlx 的 internal/urlx/cli；不含解析算法（算法在 core）。
package cli

import (
	"errors"
	"fmt"
	"io"
	"os"
	"strings"
	"time"

	"github.com/spf13/pflag"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	JSON    bool
	Quiet   bool
	Verbose int
	NoColor bool
	Help    bool
	Version bool
	Level   string
	Since   string
	Until   string
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度一次抽取，返回进程退出码。墙钟在此冻结一次后注入 core。
func Run(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool) int {
	return RunAt(args, stdout, stderr, stdin, stderrIsTTY, time.Now())
}

// RunAt 与 Run 相同，但使用注入的 now（测试相对窗；禁止把 time.Now 当纯函数）。
func RunAt(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool, now time.Time) int {
	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	filter, errObj := core.ParseFilter(opts.Level, opts.Since, opts.Until, now)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON

	outcome := core.Scan(rest, stdin, filter)
	if outcome.ExitCode != core.ExitOK {
		return emitFatal(stdout, stderr, opts, outcome.Err, outcome.ExitCode)
	}

	if !quiet && opts.Verbose >= 1 && outcome.Report != nil {
		output.WriteProgress(stderr, output.FormatSummary(outcome.Report), output.KindInfo, color)
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		fmt.Fprintln(stderr, output.FormatFilter(outcome.Report))
	}

	return emitOutcome(stdout, stderr, opts, outcome)
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（每行一条 message）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.StringVar(&opts.Level, "level", "", "最低严重度（trace/debug/info/warn/error/fatal）")
	fs.StringVar(&opts.Since, "since", "", "时间窗下界（含），RFC3339 / YYYY-MM-DD 或相对窗 10m / 1h30m / 500ms")
	fs.StringVar(&opts.Until, "until", "", "时间窗上界（含），RFC3339 / YYYY-MM-DD 或相对窗 10m / 1h30m / 500ms")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	fs.Usage = func() {}

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "logx: %s\n", msg)
		fmt.Fprintf(stderr, "运行 'logx --help' 查看用法。\n")
		if wantJSON {
			_ = output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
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
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "需要 <file>（例如：logx samples/fixtures/logx/app.log）",
		}, core.ExitUsage), true
	}
	dashCount := 0
	for _, p := range rest {
		if p == "-" {
			dashCount++
		}
		if strings.TrimSpace(p) == "" {
			return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeInvalidInput,
				Message: "路径为空",
			}, core.ExitInvalidInput), true
		}
	}
	if dashCount > 0 && (len(rest) != 1 || dashCount != 1) {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "要么全是路径，要么单独一个 -，禁止混用",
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

func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	if e == nil {
		e = &core.Error{Code: core.CodeUsageError, Message: "未知错误"}
	}
	fmt.Fprintf(stderr, "logx: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			fmt.Fprintf(stderr, "logx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			fmt.Fprintf(stderr, "logx: 输出错误：%v\n", werr)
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
