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
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/waitx/core"
	"github.com/xutils/xutils-go/internal/waitx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	Timeout      string
	Interval     string
	StableFor    string
	stableSet    bool
	Once         bool
	Invert       bool
	NonEmpty     bool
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
	Completion   string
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
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) (exitCode int) {
	commandStdout := stdout
	tracked := &resultWriter{Writer: stdout}
	stdout = tracked
	defer func() {
		if tracked.err != nil {
			if !tracked.reported {
				fmt.Fprintf(stderr, "waitx: 输出错误：%v\n", tracked.err)
			}
			exitCode = 1
		}
	}()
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

	if opts.NonEmpty && (kind != core.KindFile || opts.containsSet) {
		return emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--non-empty 只用于 file，不能与 --contains 合用"}, core.ExitUsage)
	}
	var stable time.Duration
	if opts.stableSet {
		if kind != core.KindFile || opts.Once || opts.Invert {
			return emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--stable-for 只用于 file，不能与 --once 或 --invert 合用"}, core.ExitUsage)
		}
		stable, errObj = core.ParseDuration("--stable-for", opts.StableFor)
		if errObj != nil || stable <= 0 {
			return emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeInvalidInput, Message: "--stable-for 需要正时长，例如 500ms"}, core.ExitInvalidInput)
		}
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
		obs = &progressObserver{w: stderr, color: color, verbose: opts.Verbose, invert: opts.Invert}
	}

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, core.InterruptSignals()...)
	defer signal.Stop(sigCh)

	outcome := core.Wait(context.Background(), core.Options{
		Kind:         kind,
		Target:       target,
		Timeout:      timeout,
		Interval:     interval,
		StableFor:    stable,
		Once:         opts.Once,
		Invert:       opts.Invert,
		NonEmpty:     opts.NonEmpty,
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
		cmdStdout := commandStdout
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
	fs.StringVar(&opts.Completion, "completion", "", "生成bash、zsh或pwsh补全脚本（须独立使用）")

	fs.StringVarP(&opts.Timeout, "timeout", "t", "30s", "最长等待时间；0表示不限时")
	fs.StringVarP(&opts.Interval, "interval", "i", "1s", "未就绪时的检查间隔（必须大于0）")
	fs.BoolVar(&opts.Once, "once", false, "只探测一次，不等待")
	fs.BoolVar(&opts.Invert, "invert", false, "等待相反条件；各类型含义见类型帮助")
	fs.BoolVar(&opts.NonEmpty, "non-empty", false, "file 要求可打开的普通文件大小大于 0，不能与 --contains 合用")
	fs.StringVar(&opts.StableFor, "stable-for", "", "file 同一普通文件大小和修改时间持续不变的时长，不与 --once、--invert 合用")
	fs.StringVar(&opts.Contains, "contains", "", "file/http 内容须含该字面量子串")
	fs.StringVar(&opts.ExpectStatus, "expect-status", "", "http 精确状态码（逗号分隔）；空=任意 2xx")
	fs.BoolVarP(&opts.Insecure, "insecure", "k", false, "https 跳过 TLS 证书校验")
	fs.StringVar(&opts.Method, "method", "GET", "http 方法：GET 或 HEAD（缺省 GET）")
	fs.StringArrayVar(&opts.Headers, "header", nil, "http 自定义请求头 Name:Value（可重复）")
	fs.StringVar(&opts.User, "user", "", "http Basic 认证 name:password")
	fs.BoolVar(&opts.JSON, "json", false, "以JSON返回检查和命令结果")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身，抑制进度")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "显示进度；-vv显示每次检查")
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
		fmt.Fprintf(stderr, "waitx: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'waitx --help' 查看用法。\n")
		if wantJSON {
			_ = output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return opts, "", "", nil, core.ExitUsage, true
	}

	if result, done := handleCompletion(args, fs, opts.Completion, stdout, stderr); done {
		return opts, "", "", nil, result, true
	}
	if opts.Help {
		if len(fs.Args()) > 0 && fs.ArgsLenAtDash() != 0 {
			if kind, ok := core.ParseKind(fs.Args()[0]); ok {
				printTargetHelp(stdout, fs, kind)
				return opts, "", "", nil, core.ExitOK, true
			}
		}
		printHelp(stdout, fs)
		return opts, "", "", nil, core.ExitOK, true
	}
	if opts.Version {
		fmt.Fprintf(stdout, "%s %s\n", core.ToolName, core.Version)
		return opts, "", "", nil, core.ExitOK, true
	}

	opts.stableSet = fs.Changed("stable-for")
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
	printFlagGroup(w, fs, "等待与执行", []string{"timeout", "interval", "once", "invert", "non-empty", "stable-for"})
	printFlagGroup(w, fs, "输出", []string{"json", "quiet", "verbose", "no-color"})
	fmt.Fprintln(w, "内容与HTTP筛选：使用 waitx file --help 或 waitx http --help 查看。")
	printFlagGroup(w, fs, "帮助与补全", []string{"help", "version", "completion"})
	fmt.Fprint(w, "\n"+helpExamples)
}

func printFlagGroup(w io.Writer, fs *pflag.FlagSet, label string, names []string) {
	selected := pflag.NewFlagSet(label, pflag.ContinueOnError)
	selected.SortFlags = false
	for _, name := range names {
		selected.AddFlag(fs.Lookup(name))
	}
	fmt.Fprintf(w, "%s：\n%s\n", label, selected.FlagUsages())
}

func printTargetHelp(w io.Writer, fs *pflag.FlagSet, kind core.Kind) {
	texts := map[core.Kind]string{
		core.KindFile: "等待路径出现，空文件也算存在。--invert 等待路径消失。",
		core.KindTCP:  "等待TCP连接成功；目标写作主机:端口，IPv6地址用方括号。",
		core.KindHTTP: "等待HTTP返回2xx；可指定方法、状态码、请求头和内容文本。",
		core.KindPid:  "等待指定PID退出；--invert改为等待该PID出现。",
		core.KindName: "等待至少一个同名进程出现；--invert等待该名进程全部退出。",
		core.KindUnix: "等待本地流套接字可连接；路径由当前操作系统解释。",
		core.KindUDP:  "发送一次空UDP数据报并等待应答；无应答不算就绪。",
	}
	fmt.Fprintf(w, "waitx %s — %s\n\n用法：waitx [选项] %s <目标> [-- 命令 [参数...]]\n\n", kind, texts[kind], kind)
	printFlagGroup(w, fs, "等待与输出", []string{"timeout", "interval", "once", "invert", "json", "quiet", "verbose", "no-color"})
	if kind == core.KindPid {
		fmt.Fprintln(w, "PID 只接受正十进制整数，Unix 最大 2147483647，Windows 最大 4294967295。越界返回 3。")
		fmt.Fprintln(w, "Windows 无权查询时，--once 返回 5。无法确认状态时，即使加 --invert 也不执行后续命令。")
	}
	if kind == core.KindFile {
		printFlagGroup(w, fs, "文件条件", []string{"non-empty", "contains", "stable-for"})
		fmt.Fprintln(w, "--non-empty 可配合 --stable-for 等到文件非空且稳定。配合 --invert 时等待路径消失或文件清空。")
		fmt.Fprintln(w, "目录、特殊文件或无法完成采样时，--non-empty 和 --contains 正反向均不放行。")
	}
	if kind == core.KindTCP || kind == core.KindUnix || kind == core.KindUDP || kind == core.KindHTTP {
		fmt.Fprintln(w, "--invert 表示探测条件未满足，不能据此确认服务已停止。")
	}
	if kind == core.KindHTTP {
		printFlagGroup(w, fs, "HTTP筛选", []string{"contains", "expect-status", "method", "header", "user", "insecure"})
		fmt.Fprintln(w, "状态符合时 GET 要读完正文，--contains 只检查末尾 1 MiB。只查响应头可用 --method HEAD。")
		fmt.Fprintln(w, "正文读取失败时，--invert 也不会启动后续命令。")
		fmt.Fprintln(w, "账号密码仅用于请求，不写入结果；--insecure会跳过证书校验。")
	}
	fmt.Fprintln(w, "\n示例（--once只检查一次，不持续等待）：")
	for _, example := range targetHelpExamples(kind) {
		fmt.Fprintln(w, "  "+example)
	}
	fmt.Fprintln(w, "\n就绪为0；--once条件未满足为1。使用 waitx --help 查看执行命令与补全安装。")
}

func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	fmt.Fprintf(stderr, "waitx: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			markOutputError(stdout)
			fmt.Fprintf(stderr, "waitx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func emitOutcome(stdout, stderr io.Writer, opts Options, color bool, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, ok, outcome.Err); werr != nil {
			markOutputError(stdout)
			fmt.Fprintf(stderr, "waitx: 输出错误：%v\n", werr)
		}
		return outcome.ExitCode
	}
	if ok && outcome.Report != nil {
		if outcome.Report.Exec == nil {
			elapsed := time.Duration(outcome.Report.ElapsedMs * float64(time.Millisecond))
			fmt.Fprintln(stdout, output.FormatReady(outcome.Report.Kind, outcome.Report.DisplayTarget(), elapsed))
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
	invert  bool
}

func (o *progressObserver) Waiting(kind, target string, timeout, interval time.Duration) {
	output.WriteProgress(o.w, output.FormatWaiting(kind, target, timeout, interval, o.invert), output.KindWait, o.color)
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
