// Package cli 是 dnsx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 portcheck 的 internal/portcheck/cli；不含查找算法（算法在 core）。
package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/signal"
	"strings"
	"sync"
	"time"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	Timeout       string
	Type          string
	Server        string
	ServerPresent bool
	CompareSystem bool
	ShowCNAME     bool
	Repeat        string
	RepeatPresent bool
	ShowTTL       bool
	Jobs          string
	JobsPresent   bool
	JSON          bool
	Quiet         bool
	Verbose       int
	NoColor       bool
	Help          bool
	Version       bool
	Completion    string
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度查找，返回进程退出码。
// 位置参数恰好为 - 时从 os.Stdin 逐行读取名字。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
	return run(args, stdout, stderr, os.Stdin, stderrIsTTY, core.Lookups{}, nil)
}

func run(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool, lookups core.Lookups, base context.Context) (code int) {
	baseDiagnostic := stderr
	tracked := &resultOutput{ResultWriter: &cliio.ResultWriter{Writer: stdout}}
	stdout = tracked
	defer func() {
		if err := tracked.Err(); err != nil && !tracked.cancelled.Load() {
			if !tracked.diagnosed {
				stop := armPipeSignals()
				fmt.Fprintf(baseDiagnostic, "dnsx: 输出错误（io_error）：%v\n", err)
				stop()
			}
			code = core.ExitNo
		}
	}()
	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	timeout, errObj := core.ParseDuration("--timeout", opts.Timeout)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	if timeout <= 0 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--timeout 必须 > 0，得到 %s", opts.Timeout),
		}, core.ExitUsage)
	}

	types, errObj := core.ParseTypes(opts.Type)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}

	if opts.CompareSystem && !opts.ServerPresent {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--compare-system 需要同时给出 --server",
		}, core.ExitUsage)
	}
	if opts.ShowTTL && !opts.ServerPresent {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--ttl 需要同时给出 --server",
		}, core.ExitUsage)
	}
	if opts.RepeatPresent && opts.CompareSystem {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--repeat 不能与 --compare-system 同用",
		}, core.ExitUsage)
	}

	repeat := 0
	if opts.RepeatPresent {
		repeat, errObj = core.ParseRepeat(opts.Repeat)
		if errObj != nil {
			return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
		}
	}

	server := ""
	if opts.ServerPresent {
		server, errObj = core.ParseServer(opts.Server)
		if errObj != nil {
			return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
		}
	}

	jobs := 1
	if opts.JobsPresent {
		jobs, errObj = core.ParseJobs(opts.Jobs)
		if errObj != nil {
			return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
		}
		if len(rest) != 1 || rest[0] != "-" {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "--jobs 只能与 stdin 批量（位置参数 -）同用",
			}, core.ExitUsage)
		}
	}

	if len(rest) == 1 && rest[0] == "-" {
		if opts.RepeatPresent || opts.CompareSystem {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "stdin 批量不能与显式 --repeat 或 --compare-system 同用",
			}, core.ExitUsage)
		}
		return runBatch(stdout, stderr, stdin, opts, types, timeout, server, jobs, stderrIsTTY, lookups, base)
	}

	name, errObj := core.ParseName(rest[0])
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON
	if base == nil {
		base = context.Background()
	}
	ctx, cancel := context.WithCancel(base)
	defer cancel()
	stderr, stopDiagnostic := armDiagnosticCancellation(ctx, stderr)
	defer stopDiagnostic()
	stopPipe := armPipeSignals()
	defer stopPipe()
	stop, taken := armSignals(ctx, cancel, quiet, stderr, color)
	defer stop()
	defer func() {
		if ctx.Err() != nil {
			code = core.ExitCodeForSignal(taken())
		}
	}()
	stopOutput := armOutputCancellation(ctx, stdout)
	defer stopOutput()

	if !quiet && opts.Verbose >= 1 {
		output.WriteProgress(stderr, output.FormatLookup(core.LookupKind(types), name, server, timeout), output.KindInfo, color)
	}

	outcome := core.Lookup(ctx, lookupOptions(name, types, timeout, server, repeat, opts, lookups))
	if outcome.Report != nil {
		defer func() {
			if e := outcome.Report.CloseHistory(); e != nil {
				fmt.Fprintf(stderr, "dnsx: 无法清理私有暂存：%v\n", e)
				code = core.ExitNo
			}
		}()
	}
	if outcome.ExitCode == core.ExitInterrupted || ctx.Err() != nil {
		return core.ExitCodeForSignal(taken())
	}
	if !quiet && opts.Verbose >= 2 && outcome.Err != nil {
		fmt.Fprintf(stderr, "dnsx: %s\n", outcome.Err.Message)
	}
	code = emitOutcome(stdout, stderr, opts, outcome)
	if ctx.Err() != nil {
		return core.ExitCodeForSignal(taken())
	}
	return code
}

// runBatch 在参数已经校验通过之后读取全部名字，再逐名查询。
// 读取或名字预校验失败时，错误输出与后面的查询输出一样，只在本次写出期间接管 SIGPIPE，返回前恢复默认处置。
func runBatch(stdout, stderr io.Writer, stdin io.Reader, opts Options, types []string, timeout time.Duration, server string, jobs int, stderrIsTTY bool, lookups core.Lookups, base context.Context) (code int) {
	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON
	if base == nil {
		base = context.Background()
	}
	ctx, cancel := context.WithCancel(base)
	defer cancel()
	stderr, stopDiagnostic := armDiagnosticCancellation(ctx, stderr)
	defer stopDiagnostic()
	stopPipe := armPipeSignals()
	defer stopPipe()
	stop, taken := armSignals(ctx, cancel, quiet, stderr, color)
	defer stop()
	defer func() {
		if ctx.Err() != nil {
			code = core.ExitCodeForSignal(taken())
		}
	}()
	stopOutput := armOutputCancellation(ctx, stdout)
	defer stopOutput()
	names, e := core.ReadNameStore(ctx, stdin)
	if e != nil {
		if ctx.Err() != nil {
			return core.ExitCodeForSignal(taken())
		}
		code := core.ExitInvalidInput
		if e.Code == core.CodeIOError {
			code = core.ExitNo
		}
		return emitFatal(stdout, stderr, opts, e, code)
	}
	defer func() {
		if e := names.Close(); e != nil {
			fmt.Fprintf(stderr, "dnsx: 无法清理输入暂存：%v\n", e)
			code = core.ExitNo
		}
	}()
	if jobs > 1 {
		code := runBatchJobs(stdout, stderr, opts, names, types, timeout, server, jobs, stderrIsTTY, lookups, ctx)
		if ctx.Err() != nil {
			return core.ExitCodeForSignal(taken())
		}
		return code
	}
	agg := core.ExitOK
	wrote := false
	err := names.Each(func(name string) error {
		if ctx.Err() != nil {
			return ctx.Err()
		}
		if !quiet && opts.Verbose >= 1 {
			output.WriteProgress(stderr, output.FormatLookup(core.LookupKind(types), name, server, timeout), output.KindInfo, color)
		}
		outcome := core.Lookup(ctx, lookupOptions(name, types, timeout, server, 0, opts, lookups))
		if outcome.ExitCode == core.ExitInterrupted || ctx.Err() != nil {
			return context.Canceled
		}
		writeLookupDiagnostic(stderr, opts, outcome)
		if e := emitBatch(stdout, opts, outcome, quiet, &wrote); e != nil {
			return e
		}
		if !quiet && opts.Verbose >= 2 && outcome.Err != nil {
			fmt.Fprintf(stderr, "dnsx: %s\n", outcome.Err.Message)
		}
		agg = core.MergeQueryExit(agg, outcome.ExitCode)
		return nil
	})
	if ctx.Err() != nil {
		return core.ExitCodeForSignal(taken())
	}
	if err != nil {
		markOutputError(stdout)
		fmt.Fprintf(stderr, "dnsx: 输入/输出错误（io_error）：%v\n", err)
		return core.ExitNo
	}
	return agg
}

func lookupOptions(name string, types []string, timeout time.Duration, server string, repeat int, opts Options, lookups core.Lookups) core.Options {
	return core.Options{
		Name:        name,
		Types:       types,
		Timeout:     timeout,
		Server:      server,
		Compare:     opts.CompareSystem,
		ShowCNAME:   opts.ShowCNAME,
		Repeat:      repeat,
		ShowTTL:     opts.ShowTTL,
		Now:         lookups.Now,
		Lookup:      lookups.IP,
		LookupMX:    lookups.MX,
		LookupTXT:   lookups.TXT,
		LookupNS:    lookups.NS,
		LookupCNAME: lookups.CNAME,
		LookupAddr:  lookups.Addr,
		LookupSOA:   lookups.SOA,
		Exchange:    lookups.Exchange,
	}
}

// armSignals 监听中断并取消 ctx。taken 返回已收到的信号；测试取消上下文时回退为 os.Interrupt（130）。
func armSignals(ctx context.Context, cancel context.CancelFunc, quiet bool, stderr io.Writer, color bool) (stop func(), taken func() os.Signal) {
	sigCh := make(chan os.Signal, 1)
	got := make(chan os.Signal, 1)
	signal.Notify(sigCh, core.InterruptSignals()...)
	go func() {
		select {
		case sig := <-sigCh:
			got <- sig
			if !quiet {
				if diagnostic, ok := stderr.(*diagnosticWriter); ok {
					diagnostic.tryCancelDiagnostic([]byte(output.Colorize(output.FormatError("interrupted"), output.KindFatal, color) + "\n"))
				} else {
					output.WriteProgress(stderr, output.FormatError("interrupted"), output.KindFatal, color)
				}
			}
			cancel()
		case <-ctx.Done():
		}
	}()
	stop = func() { signal.Stop(sigCh) }
	var once sync.Once
	var captured os.Signal
	taken = func() os.Signal {
		once.Do(func() {
			select {
			case captured = <-got:
			default:
				captured = os.Interrupt
			}
		})
		return captured
	}
	return stop, taken
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.StringVarP(&opts.Timeout, "timeout", "t", "5s", "单次查找墙钟（批量时每个名字各自一份；必须 > 0）")
	fs.StringVar(&opts.Type, "type", "A,AAAA", "查询类型（A、AAAA、MX、TXT、NS、CNAME、PTR、SOA；默认 A,AAAA）")
	fs.StringVar(&opts.Server, "server", "", "指定 DNS 服务器（host 或 IP，默认端口 53）")
	fs.BoolVar(&opts.CompareSystem, "compare-system", false, "比较系统解析器与指定服务器的记录（需 --server）")
	fs.BoolVar(&opts.ShowCNAME, "cname", false, "查询A/AAAA时显示所选服务器返回的别名链")
	fs.StringVar(&opts.Repeat, "repeat", "", "连续查询并检查记录是否一致（次数≥2）")
	fs.BoolVar(&opts.ShowTTL, "ttl", false, "显示所选服务器记录的TTL秒数（需 --server）")
	fs.StringVar(&opts.Jobs, "jobs", "", "stdin 批量同时查询的名字数（1–64，默认 1）")
	fs.BoolVar(&opts.JSON, "json", false, "输出JSON结果；stdin批量每个名字一行")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只显示记录值或比较判断")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")
	fs.StringVar(&opts.Completion, "completion", "", "生成shell补全：bash / zsh / pwsh（独立使用）")

	fs.Usage = func() {}

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "dnsx: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'dnsx --help' 查看用法。\n")
		if wantJSON {
			return opts, nil, emitErrorJSON(stdout, stderr, &core.Error{Code: core.CodeUsageError, Message: msg}, core.ExitUsage), true
		}
		return opts, nil, core.ExitUsage, true
	}

	if code, handled := handleCompletion(args, fs, opts.Completion, stdout, stderr); handled {
		return opts, nil, code, true
	}
	opts.ServerPresent = fs.Changed("server")
	opts.RepeatPresent = fs.Changed("repeat")
	opts.JobsPresent = fs.Changed("jobs")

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
			Message: "需要 <name>（例如：dnsx localhost）",
		}, core.ExitUsage), true
	}
	if len(rest) > 1 {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("多余参数：%s", strings.Join(rest[1:], " ")),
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
	fmt.Fprintf(stderr, "dnsx: 错误：%s\n", e.Message)
	if opts.JSON {
		return emitErrorJSON(stdout, stderr, e, code)
	}
	return code
}

// 首次 JSON 写前保护 SIGPIPE，返回前恢复原处置，调用方不再重复接管。
func emitErrorJSON(stdout, stderr io.Writer, e *core.Error, code int) int {
	stopPipe := armPipeSignals()
	defer stopPipe()
	if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
		markOutputError(stdout)
		fmt.Fprintf(stderr, "dnsx: 输出错误（io_error）：%v\n", werr)
		return core.ExitNo
	}
	return code
}

func emitBatch(stdout io.Writer, opts Options, outcome core.Outcome, quiet bool, wrote *bool) error {
	if opts.JSON {
		return output.WriteJSONCompact(stdout, outcome.Report, outcome.ExitCode == core.ExitOK, outcome.Err)
	}
	if outcome.Report == nil {
		return nil
	}
	if quiet {
		s := output.FormatResult(outcome.Report, true)
		if s == "" {
			return nil
		}
		_, err := fmt.Fprintln(stdout, s)
		return err
	}
	var b strings.Builder
	if *wrote {
		b.WriteByte('\n')
	}
	b.WriteString(outcome.Report.Name)
	b.WriteByte('\n')
	b.WriteString(output.FormatResult(outcome.Report, false))
	*wrote = true
	_, err := fmt.Fprintln(stdout, b.String())
	return err
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	writeLookupDiagnostic(stderr, opts, outcome)
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			if outputCancelled(stdout) || (outcome.Report != nil && outcome.Report.OutputContext().Err() != nil) {
				return core.ExitInterrupted
			}
			markOutputError(stdout)
			fmt.Fprintf(stderr, "dnsx: 输出错误（io_error）：%v\n", werr)
			return core.ExitNo
		}
		return outcome.ExitCode
	}
	if outcome.Report != nil {
		if werr := output.WriteResult(stdout, outcome.Report, opts.Quiet); werr != nil {
			if outputCancelled(stdout) || outcome.Report.OutputContext().Err() != nil {
				return core.ExitInterrupted
			}
			markOutputError(stdout)
			fmt.Fprintf(stderr, "dnsx: 输出错误（io_error）：%v\n", werr)
			return core.ExitNo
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
