// Package cli 是 retryx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli；不含退避算法（算法在 core）。
package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"math"
	"os"
	"os/signal"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/retryx/core"
	"github.com/xutils/xutils-go/internal/retryx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	MaxAttempts   int
	Delay         string
	Backoff       string
	BackoffFactor float64
	MaxDelay      string
	Jitter        bool
	Timeout       string
	TimeoutTotal  string
	RetryOnExit   string
	FailOnExit    string
	RetryOnStderr string
	JSON          bool
	Quiet         bool
	Verbose       int
	NoColor       bool
	Help          bool
	Version       bool
	Seed          uint64
	SeedSet       bool
	Completion    string
}

// seedValue 只接受十进制 uint64。0 有效。重复指定直接失败，避免静默采用最后一次。
type seedValue struct {
	set bool
	n   uint64
}

func (s *seedValue) String() string {
	if s == nil || !s.set {
		return ""
	}
	return strconv.FormatUint(s.n, 10)
}

func (s *seedValue) Set(raw string) error {
	if s.set {
		return fmt.Errorf("--seed 重复指定")
	}
	if raw == "" || strings.TrimSpace(raw) != raw {
		return fmt.Errorf("--seed 非法：%q", raw)
	}
	n, err := strconv.ParseUint(raw, 10, 64)
	if err != nil {
		var ne *strconv.NumError
		if errors.As(err, &ne) && errors.Is(ne.Err, strconv.ErrRange) {
			return fmt.Errorf("--seed 溢出：%s", raw)
		}
		return fmt.Errorf("--seed 非法：%s", raw)
	}
	s.set = true
	s.n = n
	return nil
}

func (s *seedValue) Type() string { return "uint64" }

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度重试，返回进程退出码。
func Run(args []string, stdout, stderr io.Writer, stderrIsTTY bool) (exitCode int) {
	commandStdout := stdout
	tracked := &resultWriter{Writer: stdout}
	stdout = tracked
	defer func() {
		if tracked.err != nil {
			if !tracked.reported {
				fmt.Fprintf(stderr, "retryx: 输出错误：%v\n", tracked.err)
			}
			exitCode = 1
		}
	}()
	opts, argv, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}
	if opts.SeedSet && !opts.Jitter {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--seed 必须与 --jitter 同时使用",
		}, core.ExitUsage)
	}

	delay, errObj := parseDurationFlag("--delay", opts.Delay)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	maxDelay, errObj := parseDurationFlag("--max-delay", opts.MaxDelay)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	timeout, errObj := parseDurationFlag("--timeout", opts.Timeout)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	timeoutTotal, errObj := parseDurationFlag("--timeout-total", opts.TimeoutTotal)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}

	if opts.MaxAttempts < 1 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--max-attempts 必须 ≥ 1，得到 %d", opts.MaxAttempts),
		}, core.ExitUsage)
	}
	strategy, ok := core.ParseStrategy(opts.Backoff)
	if !ok {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--backoff 非法：%s（允许 constant / linear / exponential）", opts.Backoff),
		}, core.ExitUsage)
	}
	if opts.BackoffFactor < 1.0 || math.IsNaN(opts.BackoffFactor) || math.IsInf(opts.BackoffFactor, 0) {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--backoff-factor 必须是 ≥ 1.0 的有限数值，得到 %g", opts.BackoffFactor),
		}, core.ExitUsage)
	}

	retryOn, err := parseExitList("--retry-on-exit", opts.RetryOnExit)
	if err != nil {
		return emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: err.Error()}, core.ExitUsage)
	}
	failOn, err := parseExitList("--fail-on-exit", opts.FailOnExit)
	if err != nil {
		return emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: err.Error()}, core.ExitUsage)
	}

	var stderrRe *regexp.Regexp
	if opts.RetryOnStderr != "" {
		re, rerr := regexp.Compile(opts.RetryOnStderr)
		if rerr != nil {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeInvalidInput,
				Message: fmt.Sprintf("--retry-on-stderr 正则编译失败：%v", rerr),
			}, core.ExitInvalidInput)
		}
		stderrRe = re
	}

	cmdStdout := commandStdout
	if opts.JSON {
		cmdStdout = stderr
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON
	var obs core.Observer
	if !quiet {
		obs = &progressObserver{w: stderr, color: color, verbose: opts.Verbose}
	}
	var randFloat func() float64
	if opts.SeedSet {
		randFloat = core.NewJitterSource(opts.Seed)
	}

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, core.InterruptSignals()...)
	defer signal.Stop(sigCh)

	ctx := context.Background()
	outcome := core.Retry(ctx, core.Options{
		MaxAttempts:   opts.MaxAttempts,
		Delay:         delay,
		Backoff:       strategy,
		BackoffFactor: opts.BackoffFactor,
		MaxDelay:      maxDelay,
		Jitter:        opts.Jitter,
		Timeout:       timeout,
		TimeoutTotal:  timeoutTotal,
		RetryOnExit:   retryOn,
		FailOnExit:    failOn,
		RetryOnStderr: stderrRe,
		Argv:          argv,
		Stdin:         os.Stdin,
		Stdout:        cmdStdout,
		Stderr:        stderr,
		Observer:      obs,
		Signals:       sigCh,
		RandFloat:     randFloat,
	})

	okRun := outcome.Err == nil && outcome.ExitCode == 0
	if opts.JSON {
		if werr := output.WriteJSON(stdout, outcome.Report, okRun, outcome.Err); werr != nil {
			_ = outcome.Report.Close()
			markOutputError(stdout)
			fmt.Fprintf(stderr, "retryx: 输出错误：%v\n", werr)
			var preparation *output.PreparationError
			if errors.As(werr, &preparation) {
				_ = output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeResourceError, Message: preparation.Error()})
			}
			return 1
		}
	} else if outcome.Err != nil && outcome.Report == nil {
		fmt.Fprintf(stderr, "retryx: 错误：%s\n", outcome.Err.Message)
	}
	if err := outcome.Report.Close(); err != nil {
		fmt.Fprintf(stderr, "retryx: 清理临时历史失败：%v\n", err)
		return 1
	}
	return outcome.ExitCode
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, argv []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false
	fs.StringVar(&opts.Completion, "completion", "", "生成bash、zsh或pwsh补全脚本（须独立使用）")

	fs.IntVarP(&opts.MaxAttempts, "max-attempts", "n", 3, "最大尝试次数（含首次执行）")
	fs.StringVarP(&opts.Delay, "delay", "d", "1s", "基础延迟（如 500ms、2s，0 表示立即重试）")
	fs.StringVarP(&opts.Backoff, "backoff", "b", "constant", "退避策略：constant / linear / exponential")
	fs.Float64Var(&opts.BackoffFactor, "backoff-factor", 2.0, "指数退避因子（仅 --backoff exponential 时有效）")
	fs.StringVarP(&opts.MaxDelay, "max-delay", "m", "0s", "单次延迟封顶；0 表示不封顶")
	fs.BoolVarP(&opts.Jitter, "jitter", "j", false, "开启 ±25% 均匀抖动")
	var seedFlag seedValue
	fs.Var(&seedFlag, "seed", "诊断用十进制 uint64 种子（0 有效）；必须与 --jitter 同用。默认随机；同一种子多实例会削弱并发打散")
	fs.StringVarP(&opts.Timeout, "timeout", "t", "0s", "单次尝试超时；0 表示不超时")
	fs.StringVar(&opts.TimeoutTotal, "timeout-total", "0s", "全局超时（尝试+延迟）；0 表示不超时")
	fs.StringVar(&opts.RetryOnExit, "retry-on-exit", "", "筛选可重试的非零退出码（逗号分隔），默认全部非零码")
	fs.StringVar(&opts.FailOnExit, "fail-on-exit", "", "遇到这些退出码立即判失败（逗号分隔），优先于其他重试规则")
	fs.StringVar(&opts.RetryOnStderr, "retry-on-stderr", "", "不超过 1 MiB 的 stderr 完整行匹配该 RE2 正则时触发重试")
	fs.BoolVar(&opts.JSON, "json", false, "以JSON返回重试结果；命令输出改走stderr")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "抑制 retryx: 进度；命令自身输出仍透传")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	fs.Usage = func() {}

	// 保留 pflag 对合法重复值的覆盖规则，但不能用后面的值掩盖非法时长。
	// 最后一次赋值由 Run 校验，等输出选项解析完再报告错误。
	var durationErr *core.Error
	dash := slices.Index(args, "--")
	set := func(flag *pflag.Flag, value string) error {
		switch flag.Name {
		case "delay", "max-delay", "timeout", "timeout-total":
			// pflag 会把紧随选项的分隔符当成值。显式 --timeout=-- 仍是非法时长。
			if value == "--" && dash > 0 {
				prev := args[dash-1]
				short := flag.Shorthand != "" && strings.HasPrefix(prev, "-") && !strings.HasPrefix(prev, "--") && strings.HasSuffix(prev, flag.Shorthand)
				if prev == "--"+flag.Name || short {
					return fmt.Errorf("选项 --%s 需要一个值", flag.Name)
				}
			}
			if flag.Changed && durationErr == nil {
				_, durationErr = parseDurationFlag("--"+flag.Name, flag.Value.String())
			}
		}
		return fs.Set(flag.Name, value)
	}
	if err := fs.ParseAll(args, set); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "retryx: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'retryx --help' 查看用法。\n")
		if wantJSON {
			_ = output.WriteJSON(stdout, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return opts, nil, core.ExitUsage, true
	}

	if result, done := handleCompletion(args, fs, opts.Completion, stdout, stderr); done {
		return opts, nil, result, true
	}
	if opts.Help {
		printHelp(stdout, fs)
		return opts, nil, core.ExitOK, true
	}
	if opts.Version {
		fmt.Fprintf(stdout, "%s %s\n", core.ToolName, core.Version)
		return opts, nil, core.ExitOK, true
	}

	if dash < 0 {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "必须使用 -- 分隔 retryx 选项与外部命令",
		}, core.ExitUsage), true
	}
	argv = fs.Args()
	if len(argv) == 0 {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "缺少要执行的命令",
		}, core.ExitUsage), true
	}
	if durationErr != nil {
		return opts, nil, emitFatal(stdout, stderr, opts, durationErr, core.ExitInvalidInput), true
	}
	opts.Seed = seedFlag.n
	opts.SeedSet = seedFlag.set
	return opts, argv, 0, false
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader)
	printFlagGroup(w, fs, "尝试次数与间隔", []string{"max-attempts", "delay", "backoff", "backoff-factor", "max-delay", "jitter", "seed"})
	printFlagGroup(w, fs, "超时与重试条件", []string{"timeout", "timeout-total", "retry-on-exit", "fail-on-exit", "retry-on-stderr"})
	printFlagGroup(w, fs, "输出", []string{"json", "quiet", "verbose", "no-color"})
	printFlagGroup(w, fs, "帮助与补全", []string{"help", "version", "completion"})
	fmt.Fprint(w, "\n"+helpExamples())
}

func printFlagGroup(w io.Writer, fs *pflag.FlagSet, label string, names []string) {
	selected := pflag.NewFlagSet(label, pflag.ContinueOnError)
	selected.SortFlags = false
	for _, name := range names {
		selected.AddFlag(fs.Lookup(name))
	}
	fmt.Fprintf(w, "%s：\n%s\n", label, selected.FlagUsages())
}

func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	fmt.Fprintf(stderr, "retryx: 错误：%s\n", e.Message)
	if opts.JSON {
		if werr := output.WriteJSON(stdout, nil, false, e); werr != nil {
			markOutputError(stdout)
			fmt.Fprintf(stderr, "retryx: 输出错误：%v\n", werr)
		}
	}
	return code
}

func parseDurationFlag(name, s string) (time.Duration, *core.Error) {
	d, err := time.ParseDuration(s)
	if err != nil {
		return 0, &core.Error{
			Code:    core.CodeInvalidInput,
			Message: fmt.Sprintf("%s 时长无效 %q，请填写 0 或带单位的时长，如 500ms", name, s),
		}
	}
	if d < 0 {
		return 0, &core.Error{
			Code:    core.CodeInvalidInput,
			Message: fmt.Sprintf("%s 不能为负：%s", name, s),
		}
	}
	return d, nil
}

func parseExitList(name, s string) ([]int, error) {
	s = strings.TrimSpace(s)
	if s == "" {
		return nil, nil
	}
	parts := strings.Split(s, ",")
	out := make([]int, 0, len(parts))
	for _, p := range parts {
		p = strings.TrimSpace(p)
		if p == "" {
			return nil, fmt.Errorf("%s 格式非法：空段", name)
		}
		n, err := strconv.Atoi(p)
		if err != nil {
			return nil, fmt.Errorf("%s 格式非法：%s", name, p)
		}
		if n < 0 || n > 255 {
			return nil, fmt.Errorf("%s 退出码越界：%d（允许 0-255）", name, n)
		}
		out = append(out, n)
	}
	return out, nil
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

func (o *progressObserver) AttemptFailed(attempt, max, exitCode int, timedOut, willRetry bool, nextDelay time.Duration) {
	kind := output.KindFail
	if timedOut {
		kind = output.KindFatal
	}
	output.WriteProgress(o.w, output.FormatAttemptFailed(attempt, max, exitCode, timedOut, willRetry, nextDelay), kind, o.color)
}

func (o *progressObserver) AttemptSucceeded(attempt, max int) {
	output.WriteProgress(o.w, output.FormatAttemptOK(attempt, max), output.KindOK, o.color)
}

func (o *progressObserver) VerboseBackoff(d core.DelayBreakdown) {
	if o.verbose < 1 {
		return
	}
	fmt.Fprintln(o.w, output.FormatBackoff(d.N, d.Factor, d.Computed, d.Jitter, d.Actual))
}

func (o *progressObserver) VerboseProcess(pid, attempt, max int) {
	if o.verbose < 2 {
		return
	}
	fmt.Fprintln(o.w, output.FormatProcess(pid, attempt, max))
}

func (o *progressObserver) Info(msg string) {
	output.WriteProgress(o.w, output.FormatInfo(msg), output.KindFatal, o.color)
}
