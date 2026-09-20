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

	"github.com/spf13/pflag"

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
	JSON          bool
	Quiet         bool
	Verbose       int
	NoColor       bool
	Help          bool
	Version       bool
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度一次查找，返回进程退出码。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
	return run(args, stdout, stderr, stderrIsTTY, core.Lookups{})
}

func run(args []string, stdout, stderr io.Writer, stderrIsTTY bool, lookups core.Lookups) int {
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

	name, errObj := core.ParseName(rest[0])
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

	if !quiet && opts.Verbose >= 1 {
		output.WriteProgress(stderr, output.FormatLookup(core.LookupKind(types), name, server, timeout), output.KindInfo, color)
	}

	outcome := core.Lookup(ctx, core.Options{
		Name:        name,
		Types:       types,
		Timeout:     timeout,
		Server:      server,
		Compare:     opts.CompareSystem,
		ShowCNAME:   opts.ShowCNAME,
		Repeat:      repeat,
		ShowTTL:     opts.ShowTTL,
		Lookup:      lookups.IP,
		LookupMX:    lookups.MX,
		LookupTXT:   lookups.TXT,
		LookupNS:    lookups.NS,
		LookupCNAME: lookups.CNAME,
		LookupAddr:  lookups.Addr,
		LookupSOA:   lookups.SOA,
		Exchange:    lookups.Exchange,
	})
	if outcome.ExitCode == core.ExitInterrupted {
		return core.ExitCodeForSignal(os.Interrupt)
	}
	if !quiet && opts.Verbose >= 2 && outcome.Err != nil {
		fmt.Fprintf(stderr, "dnsx: %s\n", outcome.Err.Message)
	}
	_ = color
	return emitOutcome(stdout, stderr, opts, outcome)
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.StringVarP(&opts.Timeout, "timeout", "t", "5s", "单次查找墙钟（必须 > 0）")
	fs.StringVar(&opts.Type, "type", "A,AAAA", "查询类型（A、AAAA、MX、TXT、NS、CNAME、PTR、SOA；默认 A,AAAA）")
	fs.StringVar(&opts.Server, "server", "", "指定 DNS 服务器（host 或 IP，默认端口 53）")
	fs.BoolVar(&opts.CompareSystem, "compare-system", false, "比较系统解析器与 --server 的 RDATA 集合（必须同时给 --server）")
	fs.BoolVar(&opts.ShowCNAME, "cname", false, "查询 A/AAAA 时列出 --server Answer 中的 CNAME 链（缺省关）")
	fs.StringVar(&opts.Repeat, "repeat", "", "连续查询次数并比较 RDATA（≥2；缺省不加）")
	fs.BoolVar(&opts.ShowTTL, "ttl", false, "在 --server 通道把每条 RR 的 TTL（秒）写入输出（缺省不加）")
	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（每行一个记录值）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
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
		fmt.Fprintf(stderr, "dnsx: %s\n", msg)
		fmt.Fprintf(stderr, "运行 'dnsx --help' 查看用法。\n")
		if wantJSON {
			_ = output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return opts, nil, core.ExitUsage, true
	}

	opts.ServerPresent = fs.Changed("server")
	opts.RepeatPresent = fs.Changed("repeat")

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
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			fmt.Fprintf(stderr, "dnsx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			fmt.Fprintf(stderr, "dnsx: 输出错误：%v\n", werr)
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
