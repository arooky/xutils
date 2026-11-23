// Package cli 是 waitx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli；不含探测算法（算法在 core）。
package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/signal"
	"strings"
	"time"

	"github.com/spf13/pflag"

	"github.com/xutils/xutils-go/internal/waitx/core"
	"github.com/xutils/xutils-go/internal/waitx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	Timeout      string
	Interval     string
	Once         bool
	Invert       bool
	Contains     string
	ExpectStatus string
	Insecure     bool
	Method       string
	Headers      []string
	User         string
	JSON         bool
	Quiet        bool
	Verbose      int
	NoColor      bool
	Help         bool
	Version      bool
	containsSet  bool
	methodSet    bool
	userSet      bool
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度等待，返回进程退出码。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) int {
	opts, kindStr, target, argv, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	kind, ok := core.ParseKind(kindStr)
	if !ok {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("非法 kind：%s（允许 file / tcp / http / pid / unix / name / udp）", kindStr),
		}, core.ExitUsage)
	}

	timeout, errObj := core.ParseDuration("--timeout", opts.Timeout)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	if timeout < 0 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--timeout 不能为负：%s", opts.Timeout),
		}, core.ExitUsage)
	}

	interval, errObj := core.ParseDuration("--interval", opts.Interval)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	if interval <= 0 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--interval 必须 > 0，得到 %s", opts.Interval),
		}, core.ExitUsage)
	}

	if opts.containsSet && opts.Contains == "" {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--contains 不能为空字符串",
		}, core.ExitUsage)
	}
	if opts.Contains != "" && (kind == core.KindTCP || kind == core.KindPid || kind == core.KindUnix || kind == core.KindName || kind == core.KindUDP) {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--contains 不能用于 " + string(kind),
		}, core.ExitUsage)
	}
	if opts.ExpectStatus != "" && kind != core.KindHTTP {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--expect-status 仅用于 http",
		}, core.ExitUsage)
	}
	if opts.Insecure && kind != core.KindHTTP {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--insecure 仅用于 https",
		}, core.ExitUsage)
	}

	method := ""
	if opts.methodSet {
		if kind != core.KindHTTP {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "--method 仅用于 http",
			}, core.ExitUsage)
		}
		m, e := core.ParseHTTPMethod(opts.Method)
		if e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitUsage)
		}
		method = m
	}
	if len(opts.Headers) > 0 && kind != core.KindHTTP {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--header 仅用于 http",
		}, core.ExitUsage)
	}
	var headers []core.HTTPHeader
	for _, raw := range opts.Headers {
		n, v, e := core.ParseHTTPHeader(raw)
		if e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
		headers = append(headers, core.HTTPHeader{Name: n, Value: v})
	}
	basicUser, basicPass := "", ""
	if opts.userSet {
		if kind != core.KindHTTP {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "--user 仅用于 http",
			}, core.ExitUsage)
		}
		u, p, e := core.ParseHTTPUser(opts.User)
		if e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
		basicUser, basicPass = u, p
	}

	switch kind {
	case core.KindTCP:
		if _, _, e := core.ParseTCPTarget(target); e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
	case core.KindHTTP:
		u, e := core.ParseHTTPTarget(target)
		if e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
		if opts.Insecure && strings.ToLower(u.Scheme) != "https" {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "--insecure 仅用于 https（当前 scheme 为 " + u.Scheme + "）",
			}, core.ExitUsage)
		}
	case core.KindPid:
		if _, e := core.ParsePID(target); e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
	case core.KindUnix:
		path, e := core.ParseUnixTarget(target)
		if e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
		if !core.AFUNIXSupported() {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUnsupportedPlatform,
				Message: "unix 探测需要操作系统支持 AF_UNIX",
			}, core.ExitInvalidInput)
		}
		target = path
	case core.KindName:
		name, e := core.ParseNameTarget(target)
		if e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
		target = name
	case core.KindUDP:
		canon, e := core.ParseUDPTarget([]string{target})
		if e != nil {
			return emitFatal(stdout, stderr, opts, e, core.ExitInvalidInput)
		}
		target = canon
	}

	expect, errObj := core.ParseStatusList(opts.ExpectStatus)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON
	var obs core.Observer
	if !quiet {
		obs = &progressObserver{w: stderr, color: color, verbose: opts.Verbose}
	}

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, core.InterruptSignals()...)
	defer signal.Stop(sigCh)

	outcome := core.Wait(context.Background(), core.Options{
		Kind:         kind,
		Target:       target,
		Timeout:      timeout,
		Interval:     interval,
		Once:         opts.Once,
		Invert:       opts.Invert,
		Contains:     opts.Contains,
		ExpectStatus: expect,
		Insecure:     opts.Insecure,
		Method:       method,
		Headers:      headers,
		BasicUser:    basicUser,
		BasicPass:    basicPass,
		Observer:     obs,
		Verbose:      opts.Verbose,
		Signals:      sigCh,
	})

	if outcome.ExitCode == core.ExitOK && len(argv) > 0 {
		cmdStdout := stdout
		if opts.JSON {
			cmdStdout = stderr
		}
		// 子进程不受探测 --timeout 约束（设计文档 §2.6）。
		outcome = core.ExecAfterWait(context.Background(), sigCh, outcome, argv, core.RealRunner{}, os.Stdin, cmdStdout, stderr)
	}

	_ = quiet
	return emitOutcome(stdout, stderr, opts, color, outcome)
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, kind, target string, argv []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.StringVarP(&opts.Timeout, "timeout", "t", "30s", "总等待墙钟；0 表示不限时")
	fs.StringVarP(&opts.Interval, "interval", "i", "1s", "失败探测之后的间隔（必须 > 0）")
	fs.BoolVar(&opts.Once, "once", false, "只探测一次，不等待")
	fs.BoolVar(&opts.Invert, "invert", false, "等到条件为否（file 不存在或为空；tcp/unix 连不上；http 非期望状态；pid 存在；name 零匹配；udp 无应答）")
	fs.StringVar(&opts.Contains, "contains", "", "file/http 内容须含该字面量子串")
	fs.StringVar(&opts.ExpectStatus, "expect-status", "", "http 精确状态码（逗号分隔）；空=任意 2xx")
	fs.BoolVarP(&opts.Insecure, "insecure", "k", false, "https 跳过 TLS 证书校验")
	fs.StringVar(&opts.Method, "method", "GET", "http 方法：GET 或 HEAD（缺省 GET）")
	fs.StringArrayVar(&opts.Headers, "header", nil, "http 自定义请求头 Name:Value（可重复）")
	fs.StringVar(&opts.User, "user", "", "http Basic 认证 name:password")
	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身，抑制进度")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	fs.Usage = func() {}

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, "", "", nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "waitx: %s\n", msg)
		fmt.Fprintf(stderr, "运行 'waitx --help' 查看用法。\n")
		if wantJSON {
			_ = output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return opts, "", "", nil, core.ExitUsage, true
	}

	if opts.Help {
		printHelp(stdout, fs)
		return opts, "", "", nil, core.ExitOK, true
	}
	if opts.Version {
		fmt.Fprintf(stdout, "%s %s\n", core.ToolName, core.Version)
		return opts, "", "", nil, core.ExitOK, true
	}

	opts.containsSet = fs.Changed("contains")
	opts.methodSet = fs.Changed("method")
	opts.userSet = fs.Changed("user")

	argv, hasDash := dashDashTail(args)
	rest := fs.Args()
	var pos []string
	if hasDash {
		if len(argv) == 0 {
			return opts, "", "", nil, emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "缺少要执行的命令",
			}, core.ExitUsage), true
		}
		if len(rest) < len(argv) {
			return opts, "", "", nil, emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: "需要 <kind> <target>（例如：waitx --once file .）",
			}, core.ExitUsage), true
		}
		pos = append([]string(nil), rest[:len(rest)-len(argv)]...)
	} else {
		pos = rest
		argv = nil
	}

	if len(pos) < 2 {
		return opts, "", "", nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "需要 <kind> <target>（例如：waitx --once file .）",
		}, core.ExitUsage), true
	}
	kindStr := pos[0]
	targs := pos[1:]
	if isUDPKind(kindStr) {
		if len(targs) > 2 {
			return opts, "", "", nil, emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeUsageError,
				Message: fmt.Sprintf("多余参数：%s", strings.Join(targs[2:], " ")),
			}, core.ExitUsage), true
		}
		canon, e := core.ParseUDPTarget(targs)
		if e != nil {
			code := core.ExitInvalidInput
			if e.Code == core.CodeUsageError {
				code = core.ExitUsage
			}
			return opts, "", "", nil, emitFatal(stdout, stderr, opts, e, code), true
		}
		return opts, kindStr, canon, argv, 0, false
	}
	if len(targs) > 1 {
		return opts, "", "", nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("多余参数：%s", strings.Join(targs[1:], " ")),
		}, core.ExitUsage), true
	}
	return opts, kindStr, targs[0], argv, 0, false
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader)
	fmt.Fprint(w, "选项：\n")
	fmt.Fprint(w, fs.FlagUsages())
	fmt.Fprint(w, "\n"+helpExamples)
	self := os.Getpid()
	fmt.Fprintf(w, "  # 一次检查：自身 PID 仍在（--once 立刻失败，不是 124）\n")
	fmt.Fprintf(w, "  waitx --once pid %d\n", self)
	fmt.Fprintf(w, "  #   waitx: pid %d not ready (alive)                             退出码 1\n\n", self)
	fmt.Fprint(w, helpExitCodes)
}

func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	fmt.Fprintf(stderr, "waitx: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			fmt.Fprintf(stderr, "waitx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, color bool, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			fmt.Fprintf(stderr, "waitx: 输出错误：%v\n", werr)
		}
		return outcome.ExitCode
	}
	if ok && outcome.Report != nil {
		if outcome.Report.Exec == nil {
			elapsed := time.Duration(outcome.Report.ElapsedMs * float64(time.Millisecond))
			fmt.Fprintln(stdout, output.FormatReady(outcome.Report.Kind, outcome.Report.Target, elapsed))
		}
		return outcome.ExitCode
	}
	if outcome.Err != nil {
		// 命令非 0 已透传子进程输出，人类轨不再额外打印（设计文档 §4.4）。
		if outcome.Err.Code == core.CodeCommandFailed {
			return outcome.ExitCode
		}
		kind := output.KindFatal
		if outcome.ExitCode == core.ExitNotReady {
			kind = output.KindWait
		}
		output.WriteProgress(stderr, output.FormatError(outcome.Err.Message), kind, color)
		return outcome.ExitCode
	}
	if outcome.ExitCode == core.ExitInterrupted || outcome.ExitCode == core.ExitSigTerm {
		fmt.Fprintf(stderr, "waitx: interrupted\n")
	}
	return outcome.ExitCode
}

func dashDashTail(args []string) (argv []string, found bool) {
	for i, a := range args {
		if a == "--" {
			return append([]string(nil), args[i+1:]...), true
		}
	}
	return nil, false
}

func isUDPKind(s string) bool {
	return strings.EqualFold(strings.TrimSpace(s), string(core.KindUDP))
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

type progressObserver struct {
	w       io.Writer
	color   bool
	verbose int
}

func (o *progressObserver) Waiting(kind, target string, timeout, interval time.Duration) {
	output.WriteProgress(o.w, output.FormatWaiting(kind, target, timeout, interval), output.KindWait, o.color)
}

func (o *progressObserver) Probe(attempt int, kind, target, message string, ok bool) {
	_ = kind
	_ = target
	k := output.KindWait
	if ok {
		k = output.KindOK
	}
	output.WriteProgress(o.w, output.FormatProbe(attempt, message), k, o.color)
}

func (o *progressObserver) Verbose(msg string) {
	if o.verbose < 1 {
		return
	}
	fmt.Fprintln(o.w, "waitx: "+msg)
}

func (o *progressObserver) Detail(msg string) {
	if o.verbose < 2 {
		return
	}
	fmt.Fprintln(o.w, "waitx: "+msg)
}
