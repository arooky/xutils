// Package cli 是 recentx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 emptyx 的 internal/emptyx/cli；不含遍历算法（算法在 core）。
package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/signal"
	"strconv"
	"time"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	JSON               bool
	Zero               bool
	Quiet              bool
	Verbose            int
	NoColor            bool
	Help               bool
	Version            bool
	Since, Until, Kind string
	HasSince, HasUntil bool
	Within             string
	HasWithin          bool
	Top                topLiteral
	HasTop             bool
	MaxDepth           int
	HasMaxDepth        bool
	Exclude            []string
	Group              bool
	HasGroup           bool
	GroupBy            string
	HasGroupBy         bool
	Time               string
	HasTime            bool
}

// topLiteral 延后数值校验，确保坏字面量走 invalid_top，同时保留 help 的 int 类型。
type topLiteral string

func (v *topLiteral) String() string     { return string(*v) }
func (v *topLiteral) Set(s string) error { *v = topLiteral(s); return nil }
func (*topLiteral) Type() string         { return "int" }

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度一次扫描，返回进程退出码。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
	return run(args, stdout, stderr, stderrIsTTY, core.Scan)
}

// run 允许信号回归在扫描已进入后发送真实信号，避免依赖大树或sleep碰时序。
func run(args []string, stdout, stderr io.Writer, stderrIsTTY bool, scan func(context.Context, core.ScanRequest) core.Outcome) (exitCode int) {
	tracked := &resultOutput{ResultWriter: &cliio.ResultWriter{Writer: stdout}}
	diagnostics := &cliio.ResultWriter{Writer: stderr}
	stdout, stderr = tracked, diagnostics
	defer tracked.finish(stderr, diagnostics, &exitCode)

	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	if opts.Zero && (opts.JSON || opts.Group || opts.HasGroupBy) {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--zero 不能与 --json、--group 或 --group-by 同用",
		}, core.ExitUsage)
	}

	if len(rest) > 1 {
		msg := "多余的路径参数"
		fmt.Fprintf(stderr, "recentx: %s\n", msg)
		fmt.Fprintf(stderr, "运行 'recentx --help' 查看用法。\n")
		if opts.JSON {
			_ = output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return core.ExitUsage
	}

	root, errObj := core.ParseRoot(rest)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}

	req := core.ScanRequest{Root: root}
	if opts.Kind != "file" {
		return emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeInvalidInput, Message: "--type 只接受 file（普通文件）"}, core.ExitInvalidInput)
	}
	if opts.HasSince || opts.HasUntil {
		req.Now = time.Now()
		bounds, err := core.ParseBounds(opts.Since, opts.Until, opts.HasSince, opts.HasUntil, req.Now)
		if err != nil {
			return emitFatal(stdout, stderr, opts, err, core.ExitInvalidInput)
		}
		req.Bounds = bounds
	}
	if opts.HasWithin {
		dur, werr := core.ParseWithin(opts.Within)
		if werr != nil {
			return emitFatal(stdout, stderr, opts, werr, core.ExitInvalidInput)
		}
		w := opts.Within
		req.Within = &w
		req.WithinDur = dur
	}
	if opts.HasTop {
		rawTop, parseErr := strconv.ParseInt(string(opts.Top), 0, strconv.IntSize)
		if parseErr != nil {
			return emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeInvalidTop, Message: "--top 须为 1–10000 之间的整数。十进制不要补零，例如用 8 代替 08"}, core.ExitInvalidInput)
		}
		n := int(rawTop)
		if terr := core.ParseTop(n); terr != nil {
			return emitFatal(stdout, stderr, opts, terr, core.ExitInvalidInput)
		}
		req.Top = &n
	}
	if opts.HasMaxDepth {
		if derr := core.ParseMaxDepth(opts.MaxDepth); derr != nil {
			return emitFatal(stdout, stderr, opts, derr, core.ExitInvalidInput)
		}
		n := opts.MaxDepth
		req.MaxDepth = &n
	}
	if len(opts.Exclude) > 0 {
		for _, p := range opts.Exclude {
			if eerr := core.ValidateExclude(p); eerr != nil {
				return emitFatal(stdout, stderr, opts, eerr, core.ExitInvalidInput)
			}
		}
		req.Exclude = opts.Exclude
	}
	req.TimeField = core.TimeMtime
	if opts.HasTime {
		tf, terr := core.ParseTimeField(opts.Time)
		if terr != nil {
			return emitFatal(stdout, stderr, opts, terr, core.ExitUsage)
		}
		req.TimeField = tf
	}
	if opts.HasGroupBy {
		by, gerr := core.ParseGroupBy(opts.GroupBy)
		if gerr != nil {
			return emitFatal(stdout, stderr, opts, gerr, core.ExitInvalidInput)
		}
		if opts.HasGroup && !opts.Group {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "--group=false 与 --group-by 冲突",
			}, core.ExitUsage)
		}
		req.Group = true
		req.GroupBy = by
		req.ExplicitGroupBy = true
	} else {
		req.Group = opts.Group
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	sigCh := make(chan os.Signal, 1)
	caughtSignal := make(chan os.Signal, 1)
	signal.Notify(sigCh, core.InterruptSignals()...)
	defer signal.Stop(sigCh)
	go func() {
		select {
		case sig := <-sigCh:
			if !quiet {
				output.WriteProgress(stderr, output.FormatError("interrupted"), output.KindFatal, color)
			}
			caughtSignal <- sig
			cancel()
		case <-ctx.Done():
		}
	}()

	outcome := scan(ctx, req)
	if outcome.ExitCode == core.ExitInterrupted {
		select {
		case sig := <-caughtSignal:
			return core.ExitCodeForSignal(sig)
		default:
			return core.ExitInterrupted
		}
	}

	if !quiet && opts.Verbose >= 1 && outcome.Report != nil {
		output.WriteProgress(stderr, output.FormatSummary(outcome.Report), output.KindInfo, color)
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		for _, p := range outcome.Report.SkippedPaths {
			fmt.Fprintf(stderr, "recentx: skipped link %s\n", p)
		}
	}

	return emitOutcome(stdout, stderr, opts, outcome)
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.BoolVar(&opts.JSON, "json", false, "输出 JSON 报告")
	fs.BoolVarP(&opts.Zero, "zero", "0", false, "仅输出完整路径，每条以 NUL 结尾；可配合 -q，不能与 --json 或分组同用")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（每行一个路径）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.StringVar(&opts.Since, "since", "", "含起点（本地日期、今天的时分或时分秒、带时区的 RFC3339）")
	fs.StringVar(&opts.Until, "until", "", "日期含全天，时刻不含终点；与 --within 取交集")
	fs.StringVar(&opts.Kind, "type", "file", "只支持 file，默认可省略")
	fs.StringVar(&opts.Within, "within", "", "只保留 now 与选用时间戳之差不超过此时长的文件（整数+s/m/h/d）")
	fs.Var(&opts.Top, "top", "排序后最多保留 N 条（1–10000），省略时列出全部")
	fs.IntVar(&opts.MaxDepth, "max-depth", 0, "最大相对深度（0=仅顶层文件；省略则不限制）")
	fs.StringArrayVar(&opts.Exclude, "exclude", nil, "排除匹配 glob 的路径（可多次指定）")
	fs.BoolVar(&opts.Group, "group", false, "兼容写法，等同于 --group-by directory")
	fs.StringVar(&opts.GroupBy, "group-by", "", "分组键：directory 或 extension（指定后启用分组）")
	fs.StringVar(&opts.Time, "time", core.TimeMtime, "选用时间戳：mtime（缺省）/ atime / ctime")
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
		fmt.Fprintf(stderr, "recentx: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'recentx --help' 查看用法。\n")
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

	opts.HasSince = fs.Changed("since")
	opts.HasUntil = fs.Changed("until")
	opts.HasWithin = fs.Changed("within")
	opts.HasTop = fs.Changed("top")
	opts.HasMaxDepth = fs.Changed("max-depth")
	opts.HasGroup = fs.Changed("group")
	opts.HasGroupBy = fs.Changed("group-by")
	opts.HasTime = fs.Changed("time")
	return opts, fs.Args(), 0, false
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader)
	fmt.Fprint(w, "选项：\n")
	fmt.Fprint(w, fs.FlagUsages())
	fmt.Fprint(w, "\n"+helpExamples)
}

func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	fmt.Fprintf(stderr, "recentx: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			reportOutputError(stdout, stderr, werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			reportOutputError(stdout, stderr, werr)
			return outputFailureCode(outcome.ExitCode)
		}
		return outcome.ExitCode
	}
	if outcome.Report != nil {
		var werr error
		if opts.Zero {
			werr = output.WriteZero(stdout, outcome.Report)
		} else if s := output.FormatResult(outcome.Report, opts.Quiet); s != "" {
			_, werr = fmt.Fprintln(stdout, s)
		}
		if werr != nil {
			reportOutputError(stdout, stderr, werr)
			return outputFailureCode(outcome.ExitCode)
		}
	}
	if !ok && outcome.Err != nil && outcome.Report == nil {
		fmt.Fprintf(stderr, "recentx: 错误：%s\n", outcome.Err.Message)
	}
	if !ok && outcome.Err != nil && outcome.Report != nil && !opts.Quiet {
		fmt.Fprintf(stderr, "recentx: 错误：%s\n", outcome.Err.Message)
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
