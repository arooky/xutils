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

	"github.com/spf13/pflag"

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

// Run 装配 flag、校验、调度一次探测，返回进程退出码。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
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
	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, core.InterruptSignals()...)
	defer signal.Stop(sigCh)
	var sigMu sync.Mutex
	var gotSig os.Signal
	go func() {
		select {
		case sig := <-sigCh:
			sigMu.Lock()
			gotSig = sig
			sigMu.Unlock()
			if !quiet {
				output.WriteProgress(stderr, output.FormatError("interrupted"), output.KindFatal, color)
			}
			cancel()
		case <-ctx.Done():
		}
	}()

	network := dialNetwork(opts.IPv4, opts.IPv6, opts.UDP)
	if !quiet && opts.Verbose >= 1 {
		output.WriteProgress(stderr, output.FormatDial(network, target.Address()), output.KindInfo, color)
	}

	outcome := core.Check(ctx, core.Options{
		Target:  target,
		Timeout: timeout,
		Network: network,
	})
	if outcome.ExitCode == core.ExitInterrupted {
		sigMu.Lock()
		sig := gotSig
		sigMu.Unlock()
		if sig == nil {
			sig = os.Interrupt
		}
		return core.ExitCodeForSignal(sig)
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		fmt.Fprintf(stderr, "portcheck: %s elapsed_ms=%.3f\n", outcome.Report.LastMessage, outcome.Report.ElapsedMs)
	}
	_ = color
	return emitOutcome(stdout, stderr, opts, outcome)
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

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "portcheck: %s\n", msg)
		fmt.Fprintf(stderr, "运行 'portcheck --help' 查看用法。\n")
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

	if opts.IPv4 && opts.IPv6 {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "不能同时指定 --ipv4 与 --ipv6",
		}, core.ExitUsage), true
	}

	rest = fs.Args()
	if len(rest) == 0 {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "需要 <host:port> 或 <host> <port>（例如：portcheck 127.0.0.1:1）",
		}, core.ExitUsage), true
	}
	if len(rest) > 2 {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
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
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			fmt.Fprintf(stderr, "portcheck: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			fmt.Fprintf(stderr, "portcheck: 输出错误：%v\n", werr)
		}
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
