// Package cli 是 portcheck 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 waitx 的 internal/waitx/cli；不含拨号算法（算法在 core）。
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
	"github.com/xutils/xutils-go/internal/portcheck/core"
	"github.com/xutils/xutils-go/internal/portcheck/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	Timeout string
	JSON    bool
	Quiet   bool
	Verbose int
	NoColor bool
	Help    bool
	Version bool
	IPv4    bool
	IPv6    bool
	UDP     bool
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// deps 是 CLI 的可注入 I/O：拨号、时钟、信号源。零值即生产行为。
type deps struct {
	dial core.DialFunc
	now  func() time.Time
	// signals 非 nil 时代替 signal.Notify，测试用它模拟 SIGINT / SIGTERM。
	signals <-chan os.Signal
}

// Run 装配 flag、校验、调度探测，返回进程退出码。
// 唯一位置参数恰好为 - 时从 os.Stdin 逐行读取目标（设计文档 §2.5）。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
	return run(args, stdout, stderr, os.Stdin, stderrIsTTY, deps{})
}

func run(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool, d deps) (code int) {
	if containsDash(args) {
		stopPipe := armPipeSignals()
		defer stopPipe()
	}
	results := &cliio.ResultWriter{Writer: stdout}
	diagnostics := &cliio.ResultWriter{Writer: stderr}
	stdout, stderr = results, diagnostics
	// 汇总首错必须先于批处理 SIGPIPE 恢复；已产生的非零码保留。
	defer func() {
		if err := results.Err(); err != nil {
			fmt.Fprintf(stderr, "portcheck: 输出错误（io_error）：%v\n", err)
		}
		if code == core.ExitOK && (results.Err() != nil || diagnostics.Err() != nil) {
			code = core.ExitUnreachable
		}
	}()
	opts, rest, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	batch := len(rest) == 1 && rest[0] == "-"
	fatal := emitFatal
	if batch {
		fatal = emitBatchFatal
	}

	timeout, errObj := core.ParseDuration("--timeout", opts.Timeout)
	if errObj != nil {
		return fatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	if timeout <= 0 {
		return fatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--timeout 必须 > 0，得到 %s", opts.Timeout),
		}, core.ExitUsage)
	}

	if batch {
		return runBatch(stdout, stderr, stdin, opts, timeout, stderrIsTTY, d)
	}

	target, errObj := core.ParseArgs(rest)
	if errObj != nil {
		code := core.ExitInvalidInput
		if errObj.Code == core.CodeUsageError {
			code = core.ExitUsage
		}
		return emitFatal(stdout, stderr, opts, errObj, code)
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	stop, taken := armSignals(ctx, cancel, d.signals)
	defer stop()

	network := dialNetwork(opts.IPv4, opts.IPv6, opts.UDP)
	if !quiet && opts.Verbose >= 1 {
		output.WriteProgress(stderr, output.FormatDial(network, target.Address()), output.KindInfo, color)
	}

	outcome := core.Check(ctx, core.Options{
		Target:  target,
		Timeout: timeout,
		Network: network,
		Dial:    d.dial,
		Now:     d.now,
	})
	if ctx.Err() != nil && !quiet {
		output.WriteProgress(stderr, output.FormatError("interrupted"), output.KindFatal, color)
	}
	if outcome.ExitCode == core.ExitInterrupted {
		return core.ExitCodeForSignal(taken())
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		fmt.Fprintf(stderr, "portcheck: %s elapsed_ms=%.3f\n", outcome.Report.LastMessage, outcome.Report.ElapsedMs)
	}
	return emitOutcome(stdout, stderr, opts, outcome)
}

// runBatch 读完并校验全部目标后才逐个串行探测（设计文档 §2.5）。
// 调用方已在批处理期间接管 SIGPIPE。
func runBatch(stdout, stderr io.Writer, stdin io.Reader, opts Options, timeout time.Duration, stderrIsTTY bool, d deps) int {
	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	stop, taken := armSignals(ctx, cancel, d.signals)
	defer stop()
	defer func() {
		if ctx.Err() != nil && !quiet {
			output.WriteProgress(stderr, output.FormatError("interrupted"), output.KindFatal, color)
		}
	}()

	targets, errObj := readBatchTargets(ctx, stdin)
	if ctx.Err() != nil {
		return core.ExitCodeForSignal(taken())
	}
	if errObj != nil {
		code := core.ExitInvalidInput
		if errObj.Code == core.CodeIOError {
			code = core.ExitUnreachable
		}
		return emitBatchFatal(stdout, stderr, opts, errObj, code)
	}

	network := dialNetwork(opts.IPv4, opts.IPv6, opts.UDP)
	width := output.TargetWidth(targets)
	agg := core.ExitOK
	for _, target := range targets {
		if ctx.Err() != nil {
			return core.ExitCodeForSignal(taken())
		}
		if !quiet && opts.Verbose >= 1 {
			output.WriteProgress(stderr, output.FormatDial(network, target.Address()), output.KindInfo, color)
		}
		outcome := core.Check(ctx, core.Options{
			Target:  target,
			Timeout: timeout,
			Network: network,
			Dial:    d.dial,
			Now:     d.now,
		})
		// 探测返回时已取消（含探测被打断）：该目标不写，后项不再探测。
		if outcome.ExitCode == core.ExitInterrupted || ctx.Err() != nil {
			return core.ExitCodeForSignal(taken())
		}
		if werr := emitBatchLine(stdout, opts, outcome, width); werr != nil {
			return core.ExitUnreachable
		}
		if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
			fmt.Fprintf(stderr, "portcheck: %s elapsed_ms=%.3f\n", outcome.Report.LastMessage, outcome.Report.ElapsedMs)
		}
		if outcome.ExitCode != core.ExitOK {
			agg = core.ExitUnreachable
		}
	}
	if ctx.Err() != nil {
		return core.ExitCodeForSignal(taken())
	}
	return agg
}

// readBatchTargets 始终在调用方同步读取，取消时唤醒管道并等待关闭完成。
// 正常读完后撤销回调，后续探测取消不再影响输入流。
func readBatchTargets(ctx context.Context, stdin io.Reader) ([]core.Target, *core.Error) {
	if f, ok := stdin.(*os.File); ok {
		stdin = batchFileReader(ctx, f)
	}
	if closer, ok := stdin.(io.Closer); ok {
		done := make(chan struct{})
		stop := context.AfterFunc(ctx, func() {
			defer close(done)
			_ = closer.Close()
		})
		defer func() {
			if !stop() {
				<-done
			}
		}()
	}
	return core.ReadTargets(stdin)
}

func emitBatchLine(stdout io.Writer, opts Options, outcome core.Outcome, width int) error {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		return output.WriteJSONCompact(stdout, outcome.Report, ok, outcome.Err)
	}
	_, err := fmt.Fprintln(stdout, output.FormatBatchResult(outcome.Report, width, opts.Quiet))
	return err
}

// armSignals 监听中断并取消 ctx。taken 返回已收到的信号；未收到时回退为 os.Interrupt（130）。
func armSignals(ctx context.Context, cancel context.CancelFunc, injected <-chan os.Signal) (stop func(), taken func() os.Signal) {
	src := injected
	stop = func() {}
	if src == nil {
		ch := make(chan os.Signal, 1)
		signal.Notify(ch, core.InterruptSignals()...)
		src = ch
		stop = func() { signal.Stop(ch) }
	}
	var mu sync.Mutex
	var got os.Signal
	go func() {
		select {
		case sig := <-src:
			mu.Lock()
			got = sig
			mu.Unlock()
			cancel()
		case <-ctx.Done():
		}
	}()
	taken = func() os.Signal {
		mu.Lock()
		defer mu.Unlock()
		if got == nil {
			return os.Interrupt
		}
		return got
	}
	return stop, taken
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.StringVarP(&opts.Timeout, "timeout", "t", "3s", "单次探测墙钟（必须 > 0）")
	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（open 或 closed）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVar(&opts.IPv4, "ipv4", false, "仅使用 IPv4（tcp4 / udp4）拨号")
	fs.BoolVar(&opts.IPv6, "ipv6", false, "仅使用 IPv6（tcp6 / udp6）拨号")
	fs.BoolVar(&opts.UDP, "udp", false, "发一次空 UDP 数据报探测（缺省仍是 TCP）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	fs.Usage = func() {}
	fatal := emitFatal
	if containsDash(args) {
		fatal = emitBatchFatal
	}

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "portcheck: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'portcheck --help' 查看用法。\n")
		if wantJSON {
			werr := output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
			if werr != nil && containsDash(args) {
				return opts, nil, core.ExitUnreachable, true
			}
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

	if opts.IPv4 && opts.IPv6 {
		return opts, nil, fatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "不能同时指定 --ipv4 与 --ipv6",
		}, core.ExitUsage), true
	}

	rest = fs.Args()
	if len(rest) == 0 {
		return opts, nil, fatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "需要 <host:port> 或 <host> <port>（例如：portcheck 127.0.0.1:1）",
		}, core.ExitUsage), true
	}
	if len(rest) > 1 && containsDash(rest) {
		return opts, nil, fatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "- 只能作为唯一位置参数（从 stdin 逐行读取目标）",
		}, core.ExitUsage), true
	}
	if len(rest) > 2 {
		return opts, nil, fatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("多余参数：%s", strings.Join(rest[2:], " ")),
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
	fmt.Fprintf(stderr, "portcheck: 错误：%s\n", e.Message)
	if opts.JSON {
		_ = output.WriteJSON(stdout, nil, false, e)
	}
	return code
}

// emitBatchFatal 是批处理模式下尚未探测就出错的输出：与单目标相同的缩进错误 envelope。
// 需要写入 stdout 而 stdout 已断开时改为 io_error / 退出码 1；人类轨只写 stderr，不改退出码。
func emitBatchFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	fmt.Fprintf(stderr, "portcheck: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			return core.ExitUnreachable
		}
	}
	return code
}

func containsDash(rest []string) bool {
	for _, a := range rest {
		if a == "-" {
			return true
		}
	}
	return false
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		_ = output.WriteJSON(stdout, outcome.Report, ok, outcome.Err)
		return outcome.ExitCode
	}
	if outcome.Report != nil {
		fmt.Fprintln(stdout, output.FormatResult(outcome.Report, opts.Quiet))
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

func dialNetwork(ipv4, ipv6, udp bool) string {
	switch {
	case udp && ipv4:
		return "udp4"
	case udp && ipv6:
		return "udp6"
	case udp:
		return "udp"
	case ipv4:
		return "tcp4"
	case ipv6:
		return "tcp6"
	default:
		return "tcp"
	}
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
