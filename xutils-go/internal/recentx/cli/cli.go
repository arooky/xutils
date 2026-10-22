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

	"github.com/spf13/pflag"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	JSON        bool
	Quiet       bool
	Verbose     int
	NoColor     bool
	Help        bool
	Version     bool
	Within      string
	HasWithin   bool
	Top         int
	HasTop      bool
	MaxDepth    int
	HasMaxDepth bool
	Exclude     []string
	Group       bool
	HasGroup    bool
	GroupBy     string
	HasGroupBy  bool
	Time        string
	HasTime     bool
}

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
	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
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
		if terr := core.ParseTop(opts.Top); terr != nil {
			return emitFatal(stdout, stderr, opts, terr, core.ExitInvalidInput)
		}
		n := opts.Top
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
	signal.Notify(sigCh, core.InterruptSignals()...)
	defer signal.Stop(sigCh)
	go func() {
		select {
		case sig := <-sigCh:
			if !quiet {
				output.WriteProgress(stderr, output.FormatError("interrupted"), output.KindFatal, color)
			}
			_ = sig
			cancel()
		case <-ctx.Done():
		}
	}()

	outcome := core.Scan(ctx, req)
	if outcome.ExitCode == core.ExitInterrupted {
		return core.ExitCodeForSignal(os.Interrupt)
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

	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（每行一个路径）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.StringVar(&opts.Within, "within", "", "只保留 now 与选用时间戳之差不超过此时长的文件（整数+s/m/h/d）")
	fs.IntVar(&opts.Top, "top", 0, "排序后最多保留 N 条（1–10000）")
	fs.IntVar(&opts.MaxDepth, "max-depth", 0, "最大相对深度（0=仅顶层文件；省略则不限制）")
	fs.StringArrayVar(&opts.Exclude, "exclude", nil, "排除匹配 glob 的路径（可多次指定）")
	fs.BoolVar(&opts.Group, "group", false, "按父目录聚合已选出的文件")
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
		fmt.Fprintf(stderr, "recentx: %s\n", msg)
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
			fmt.Fprintf(stderr, "recentx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			fmt.Fprintf(stderr, "recentx: 输出错误：%v\n", werr)
		}
		return outcome.ExitCode
	}
	if outcome.Report != nil {
		if s := output.FormatResult(outcome.Report, opts.Quiet); s != "" {
			fmt.Fprintln(stdout, s)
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
