// Package cli 是 emptyx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 dnsx 的 internal/dnsx/cli；不含遍历算法（算法在 core）。
package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/signal"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/emptyx/core"
	"github.com/xutils/xutils-go/internal/emptyx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	JSON        bool
	Zero        bool
	Quiet       bool
	Verbose     int
	NoColor     bool
	Help        bool
	Version     bool
	KindRaw     []string
	Kinds       core.KindSet
	MaxDepth    int
	HasMaxDepth bool
	Exclude     []string
	Follow      bool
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
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) (exitCode int) {
	tracked := &resultOutput{ResultWriter: &cliio.ResultWriter{Writer: stdout}}
	diagnostics := &cliio.ResultWriter{Writer: stderr}
	stdout, stderr = tracked, diagnostics
	defer tracked.finish(stderr, diagnostics, &exitCode)

	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	roots, errObj := core.ParseRoots(rest)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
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

	outcome := core.Scan(ctx, core.ScanRequest{
		Roots:    roots,
		Kinds:    opts.Kinds,
		MaxDepth: maxDepthPtr(opts),
		Exclude:  excludeOrNil(opts.Exclude),
		Follow:   opts.Follow,
	})
	if outcome.ExitCode == core.ExitInterrupted {
		return core.ExitCodeForSignal(os.Interrupt)
	}

	if !quiet && opts.Verbose >= 1 && outcome.Report != nil {
		output.WriteProgress(stderr, output.FormatSummary(outcome.Report), output.KindInfo, color)
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		for _, p := range outcome.Report.SkippedPaths {
			fmt.Fprintf(stderr, "emptyx: skipped link %s\n", p)
		}
	}

	return emitOutcome(stdout, stderr, opts, outcome)
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Zero, "zero", "0", false, "只输出路径，每条以 NUL 结束（可与 -q 同用，与 --json 互斥）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出路径，默认每行一条，抑制遍历摘要")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.StringArrayVar(&opts.KindRaw, "kind", nil, "只列出指定种类：file / dir（可重复或逗号分隔；缺省两者都列出）")
	fs.IntVar(&opts.MaxDepth, "max-depth", 0, "最大相对深度（0=仅顶层；省略则不限制）")
	fs.StringArrayVar(&opts.Exclude, "exclude", nil, "排除匹配 glob 的路径（可多次指定）")
	fs.BoolVarP(&opts.Follow, "follow", "L", false, "跟随目录符号链接与 Windows junction 进入目标（默认不跟随）")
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
		fmt.Fprintf(stderr, "emptyx: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'emptyx --help' 查看用法。\n")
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

	if opts.Zero && opts.JSON {
		e := &core.Error{Code: core.CodeUsageError, Message: "--zero 与 --json 不能同时使用"}
		return opts, nil, emitFatal(stdout, stderr, opts, e, core.ExitUsage), true
	}

	kinds, ke := core.ParseKindTokens(opts.KindRaw)
	if ke != nil {
		return opts, nil, emitFatal(stdout, stderr, opts, ke, core.ExitUsage), true
	}
	opts.Kinds = kinds
	opts.HasMaxDepth = fs.Changed("max-depth")
	if opts.HasMaxDepth {
		if derr := core.ParseMaxDepth(opts.MaxDepth); derr != nil {
			return opts, nil, emitFatal(stdout, stderr, opts, derr, core.ExitInvalidInput), true
		}
	}
	for _, p := range opts.Exclude {
		if eerr := core.ValidateExclude(p); eerr != nil {
			return opts, nil, emitFatal(stdout, stderr, opts, eerr, core.ExitInvalidInput), true
		}
	}

	return opts, fs.Args(), 0, false
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader)
	fmt.Fprint(w, "选项：\n")
	fmt.Fprint(w, fs.FlagUsages())
	fmt.Fprint(w, "\n"+helpExamples)
}

func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	fmt.Fprintf(stderr, "emptyx: 错误：%s\n", e.Message)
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
		fmt.Fprintf(stderr, "emptyx: 错误：%s\n", outcome.Err.Message)
	}
	if !ok && outcome.Err != nil && outcome.Report != nil && !opts.Quiet {
		fmt.Fprintf(stderr, "emptyx: 错误：%s\n", outcome.Err.Message)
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

func maxDepthPtr(opts Options) *int {
	if !opts.HasMaxDepth {
		return nil
	}
	n := opts.MaxDepth
	return &n
}

func excludeOrNil(patterns []string) []string {
	if len(patterns) == 0 {
		return nil
	}
	return patterns
}
