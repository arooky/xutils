// Package cli 是 logx 的运行支撑层：pflag 装配、校验、颜色检测、调度 core、双轨渲染。
//
// 独立于 sizex 的 internal/cli 与 urlx 的 internal/urlx/cli；不含解析算法（算法在 core）。
package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

// Options 是解析后的 CLI 选项。
type Options struct {
	terminal       bool
	Input          core.Input
	Fields         []string
	Stats          bool
	Top            *int
	BucketSeconds  int64
	Comparison     *core.Comparison
	JSON           bool
	Quiet          bool
	Verbose        int
	NoColor        bool
	Help           bool
	Version        bool
	Filter         core.FilterOptions
	Follow         bool
	IdleTimeout    string
	IdleTimeoutSet bool
	Timeout        string
	TimeoutSet     bool
	Exclude        []string
	Contains       string
	ContainsSet    bool
	Regex          string
	RegexSet       bool
	ContextOps     []core.ContextOp
}

// StderrIsTTY 判定标准错误是否为终端（进度写 stderr，颜色跟随 stderr）。
func StderrIsTTY() bool {
	return isTerminal(os.Stderr)
}

func isTerminal(w io.Writer) bool {
	f, ok := w.(*os.File)
	if !ok {
		return false
	}
	fi, err := f.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 装配 flag、校验、调度一次抽取，返回进程退出码。墙钟在此冻结一次后注入 core。
func Run(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool) int {
	ctx, cancel := signal.NotifyContext(context.Background(), stopSignals()...)
	defer cancel()
	return RunWith(args, stdout, stderr, stdin, stderrIsTTY, time.Now(), core.FollowCtl{
		Now:   time.Now,
		Sleep: time.Sleep,
		Stop:  ctx.Done(),
		Poll:  50 * time.Millisecond,
	})
}

// RunAt 与 Run 相同，但使用注入的 now（测试相对窗；禁止把 time.Now 当纯函数）。
func RunAt(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool, now time.Time) int {
	return RunWith(args, stdout, stderr, stdin, stderrIsTTY, now, core.FollowCtl{
		Now:   time.Now,
		Sleep: time.Sleep,
		Poll:  50 * time.Millisecond,
	})
}

// RunWith 注入跟随时钟与停止条件（测试 -f 禁止挂死）。
func RunWith(args []string, stdout, stderr io.Writer, stdin io.Reader, stderrIsTTY bool, now time.Time, ctl core.FollowCtl) (exitCode int) {
	stdoutIsTTY := isTerminal(stdout)
	tracked := &resultOutput{ResultWriter: &cliio.ResultWriter{Writer: stdout}}
	diagnostics := &cliio.ResultWriter{Writer: stderr}
	stdout, stderr = tracked, diagnosticOutput{diagnostics, stderrIsTTY}
	defer tracked.finish(stderr, diagnostics, &exitCode)

	opts, rest, code, handled := parse(args, stdout, stderr)
	opts.terminal = stdoutIsTTY
	if handled {
		return code
	}

	if !opts.Follow && (opts.IdleTimeoutSet || opts.TimeoutSet) {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--idle-timeout / --timeout 只能与 -f / --follow 联用",
		}, core.ExitUsage)
	}
	if opts.IdleTimeoutSet {
		d, errObj := core.ParsePositiveDuration(opts.IdleTimeout, "--idle-timeout")
		if errObj != nil {
			return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
		}
		ctl.Idle = d
	}
	if opts.TimeoutSet {
		d, errObj := core.ParsePositiveDuration(opts.Timeout, "--timeout")
		if errObj != nil {
			return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
		}
		ctl.Timeout = d
	}

	filter, errObj := opts.Filter.Parse(now)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	for _, p := range opts.Exclude {
		if errObj := core.ValidateExclude(p); errObj != nil {
			return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
		}
	}
	filter, errObj = core.WithContains(filter, opts.Contains, opts.ContainsSet)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	filter, errObj = core.WithRegex(filter, opts.Regex, opts.RegexSet)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	filter, errObj = core.WithFields(filter, opts.Fields)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}
	window, errObj := core.ResolveContext(opts.ContextOps)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitInvalidInput)
	}

	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON

	files, errObj := core.Expand(rest, opts.Exclude)
	if errObj != nil {
		return emitFatal(stdout, stderr, opts, errObj, core.ExitFor(errObj))
	}

	var outcome core.Outcome
	var outputErr error
	if opts.Follow {
		// 输出端关闭后停止跟随；独立停止源保留调用方原有取消语义。
		outputStop := make(chan struct{})
		ctl.Abort = outputStop
		ctl.StreamOnly = true
		failed := func(err error) {
			if err != nil && outputErr == nil {
				outputErr = err
				close(outputStop)
			}
		}
		ctl.Input = opts.Input.ForFilter(filter)
		multi := len(files) > 1
		if opts.JSON {
			ctl.OnEvent = func(ev core.Event, scanned, matched int) {
				if outputErr != nil {
					return
				}
				rep := output.StreamEventReport(rest, filter, window, ev, scanned, matched, opts.Exclude)
				failed(output.WriteJSONLine(stdout, rep, true, nil))
			}
		} else {
			ctl.OnEvent = func(ev core.Event, _, _ int) {
				if outputErr != nil {
					return
				}
				_, err := fmt.Fprintln(stdout, output.FormatEvent(ev, multi, opts.Quiet, opts.terminal))
				failed(err)
			}
		}
		if len(rest) == 1 && rest[0] == "-" {
			outcome = core.ScanFollowExclude(rest, stdin, filter, ctl, opts.Exclude, window)
		} else {
			outcome = core.FollowFiles(rest, files, filter, ctl, opts.Exclude, window)
		}
	} else {
		return runStatic(rest, files, stdin, stdout, stderr, opts, filter, window, color)
	}
	if outputErr != nil {
		reportOutputError(stdout, stderr, outputErr)
		return outputFailureCode(outcome.ExitCode)
	}
	if outcome.ExitCode != core.ExitOK {
		return emitFatal(stdout, stderr, opts, outcome.Err, outcome.ExitCode)
	}

	if !quiet && opts.Verbose >= 1 && outcome.Report != nil {
		output.WriteProgress(stderr, diagnosticText(stderr, output.FormatSummary(outcome.Report)), output.KindInfo, color)
	}
	if !quiet && opts.Verbose >= 2 && outcome.Report != nil {
		fmt.Fprintln(stderr, diagnosticText(stderr, output.FormatFilter(outcome.Report)))
	}

	if opts.Follow {
		// 人类轨与 JSONL 均已按事件流式写出；成功结束不再写汇总 envelope
		return outcome.ExitCode
	}
	return emitOutcome(stdout, stderr, opts, outcome)
}

func runStatic(paths, files []string, stdin io.Reader, stdout, stderr io.Writer, opts Options, filter core.Filter, window core.Context, color bool) (code int) {
	store := core.NewEventStore(len(files) > 1)
	defer func() {
		if err := store.Close(); err != nil {
			fmt.Fprintf(stderr, "logx: 临时文件清理失败：%s\n", diagnosticText(stderr, err.Error()))
			code = core.ExitIOError
		}
	}()
	emit := store.Add
	var stats *core.Stats
	scanWindow := window
	if opts.Stats {
		// 统计只关心直接命中，保留参数回显即可，无需缓存前文。
		scanWindow = core.Context{}
		stats = opts.Input.ForFilter(filter).NewStats(opts.Top)
		stats.SetBucket(opts.BucketSeconds)
		stats.Comparison = opts.Comparison
		emit = stats.Add
	}
	out := core.ScanFilesTo(paths, files, stdin, filter, opts.Exclude, scanWindow, opts.Input, emit)
	if out.Err != nil {
		return emitFatal(stdout, stderr, opts, out.Err, out.ExitCode)
	}
	if opts.Stats {
		window.Stamp(out.Report)
		stats.Finish()
		out.Report.Stats = stats
	}
	if err := store.Prepare(); err != nil {
		return emitFatal(stdout, stderr, opts, err, core.ExitFor(err))
	}
	if !opts.JSON && !opts.Quiet && opts.Verbose >= 1 {
		output.WriteProgress(stderr, diagnosticText(stderr, output.FormatSummary(out.Report)), output.KindInfo, color)
	}
	if !opts.JSON && !opts.Quiet && opts.Verbose >= 2 {
		fmt.Fprintln(stderr, diagnosticText(stderr, output.FormatFilter(out.Report)))
	}
	var err error
	if opts.Stats && !opts.JSON {
		err = output.WriteStats(stdout, out.Report, opts.Quiet)
	} else if opts.JSON {
		err = output.WriteJSONEvents(stdout, out.Report, store.Replay)
	} else {
		multi := len(paths) > 1 || store.MultiplePaths()
		count, first := 0, ""
		err = store.Replay(func(ev core.Event) error {
			line := output.FormatEvent(ev, multi, opts.Quiet, opts.terminal)
			count++
			if count == 1 {
				first = line
				return nil
			}
			if count == 2 {
				if _, err := fmt.Fprintln(stdout, first); err != nil {
					return err
				}
			}
			_, err := fmt.Fprintln(stdout, line)
			return err
		})
		if err == nil && count == 1 && (first != "" || opts.Input.Format == "jsonl") {
			_, err = fmt.Fprintln(stdout, first)
		}
	}
	if err != nil {
		if w, ok := stdout.(*resultOutput); ok && w.Err() != nil {
			reportOutputError(stdout, stderr, w.Err())
		} else {
			fmt.Fprintf(stderr, "logx: 输出或临时结果读取失败：%s\n", diagnosticText(stderr, err.Error()))
		}
		return core.ExitIOError
	}
	return core.ExitOK
}

func parse(args []string, stdout, stderr io.Writer) (opts Options, rest []string, code int, handled bool) {
	if (len(args) == 1 && args[0] == "-h") ||
		(len(args) == 2 && ((args[0] == "-h" && args[1] == "--no-color") ||
			(args[0] == "--no-color" && args[1] == "-h"))) {
		fmt.Fprint(stdout, shortHelp)
		return opts, nil, core.ExitOK, true
	}
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.SortFlags = false

	fs.StringVar(&opts.Input.Format, "input-format", "text", "输入格式 text 或 jsonl；--json 独立选择输出格式")
	fs.StringVar(&opts.Input.TimeField, "time-field", "time", "JSONL 时间字段的顶层字面键")
	fs.StringVar(&opts.Input.LevelField, "level-field", "level", "JSONL 级别字段的顶层字面键")
	fs.StringVar(&opts.Input.MessageField, "message-field", "msg", "JSONL 消息字段的顶层字面键")
	fs.BoolVar(&opts.JSON, "json", false, "输出 JSON（静态一个对象；-f 时每条事件一行对象）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出结果本身（每行一条 message）")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.StringVar(&opts.Filter.Level, "level", "", "最低严重度（trace/debug/info/warn/error/fatal）")
	fs.StringVar(&opts.Filter.Since, "since", "", "时间窗下界（含），RFC3339 / YYYY-MM-DD 或相对窗 10m / 1h30m / 500ms")
	fs.StringVar(&opts.Filter.Until, "until", "", "时间窗上界（含），RFC3339 / YYYY-MM-DD 或相对窗 10m / 1h30m / 500ms")
	fs.StringVar(&opts.Contains, "contains", "", "按已提取 message 做区分大小写的字面子串过滤")
	fs.StringVar(&opts.Regex, "regex", "", "按已提取 message 做 Go 正则（RE2）搜索匹配；可用 (?i) 等内联标志")
	fs.VarP(newContextFlag(core.ContextAfter, &opts.ContextOps), "after-context", "A", "每条直接命中后再带上其后 n 条事件（非负整数；可与 -f 同用）")
	fs.VarP(newContextFlag(core.ContextBefore, &opts.ContextOps), "before-context", "B", "每条直接命中前再带上其前 n 条事件（非负整数；可与 -f 同用）")
	fs.VarP(newContextFlag(core.ContextBoth, &opts.ContextOps), "context", "C", "同时设置前后各 n 条事件（非负整数；可与 -f 同用）")
	fs.BoolVarP(&opts.Follow, "follow", "f", false, "先输出当前已匹配事件，再跟随文件增长")
	fs.StringVar(&opts.IdleTimeout, "idle-timeout", "", "仅与 -f 联用：EOF 后空闲该 duration 则成功结束")
	fs.StringVar(&opts.Timeout, "timeout", "", "仅与 -f 联用：总墙钟到期退出 124")
	fs.StringArrayVar(&opts.Exclude, "exclude", nil, "排除匹配 glob 的路径（可多次指定；仅目录递归子项）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "单独用 -h 查看短帮助，--help 查看完整参考")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	fs.StringArrayVar(&opts.Fields, "field", nil, "JSONL 顶层字段 KEY=VALUE，可重复，全部满足才命中")
	fs.BoolVar(&opts.Stats, "stats", false, "只统计直接命中的级别与来源（静态查询）")
	windows := fs.StringArray("compare-window", nil, "比较两个时间段的次数和每秒速率，按先后两次传入 START/END")
	buckets := fs.StringArray("bucket", nil, "静态统计的时间间隔，1s 到 24h 的整秒值，例如 5m")
	groups := fs.StringArray("group-by", nil, "JSONL 静态统计按顶层字面键分组")
	partners := fs.StringArray("group-with", nil, "与 --group-by 一起按两个顶层键的组合统计")
	ratios := fs.StringArray("ratio-field", nil, "按组计算符合 KEY=VALUE 的比例，分母为筛选后的组内命中数")
	tops := fs.StringArray("top", nil, "仅展示前 N 个字段组，1..65536，默认全部")
	shell := fs.String("completion", "", "单独输出静态补全脚本（bash、zsh 或 pwsh）")
	fs.Usage = func() {}

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, pflag.ErrHelp) {
			printHelp(stdout, fs)
			return opts, nil, core.ExitOK, true
		}
		wantJSON := opts.JSON || containsArg(args, "--json")
		msg := err.Error()
		fmt.Fprintf(stderr, "logx: %s\n", diagnosticText(stderr, cliio.FlagError(err)))
		fmt.Fprintf(stderr, "运行 'logx --help' 查看用法。\n")
		if wantJSON {
			_ = writeEnvelope(stdout, opts, nil, false, &core.Error{Code: core.CodeUsageError, Message: msg})
		}
		return opts, nil, core.ExitUsage, true
	}

	if fs.Changed("completion") {
		return opts, nil, writeCompletion(args, fs, *shell, stdout, stderr), true
	}
	opts.IdleTimeoutSet = fs.Changed("idle-timeout")
	opts.TimeoutSet = fs.Changed("timeout")
	opts.Filter.LevelSet = fs.Changed("level")
	opts.Filter.SinceSet = fs.Changed("since")
	opts.Filter.UntilSet = fs.Changed("until")
	opts.ContainsSet = fs.Changed("contains")
	opts.RegexSet = fs.Changed("regex")

	if opts.Help {
		printHelp(stdout, fs)
		return opts, nil, core.ExitOK, true
	}
	if opts.Version {
		fmt.Fprintf(stdout, "%s %s\n", core.ToolName, core.Version)
		return opts, nil, core.ExitOK, true
	}

	if errObj := opts.Input.Validate(fs.Changed("time-field") || fs.Changed("level-field") || fs.Changed("message-field")); errObj != nil {
		return opts, nil, emitFatal(stdout, stderr, opts, errObj, core.ExitFor(errObj)), true
	}
	if len(opts.Fields) > 0 && opts.Input.Format != "jsonl" {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--field 需要 --input-format jsonl"}, core.ExitUsage), true
	}
	if opts.Stats && opts.Follow {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--stats 不能与 -f / --follow 同用"}, core.ExitUsage), true
	}
	if len(*ratios) != 0 {
		if len(*ratios) != 1 || !opts.Stats || opts.Input.Format != "jsonl" || len(*groups) != 1 ||
			len(*partners) != 0 || len(*windows) != 0 || len(*buckets) != 0 {
			return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--ratio-field 仅可指定一次，需要 --input-format jsonl --stats --group-by KEY，不能与 --group-with、--bucket 或 --compare-window 同用"}, core.ExitUsage), true
		}
		if errObj := opts.Input.SetRatioField((*ratios)[0]); errObj != nil {
			return opts, nil, emitFatal(stdout, stderr, opts, errObj, core.ExitFor(errObj)), true
		}
	}
	if len(*partners) > 0 && (len(*windows) > 0 || len(*buckets) > 0) {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--group-with 不能与 --bucket 或 --compare-window 同用"}, core.ExitUsage), true
	}
	if len(*windows) > 0 {
		if !opts.Stats || fs.Changed("since") || fs.Changed("until") || fs.Changed("bucket") || fs.Changed("top") {
			return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--compare-window 需要 --stats，不能与 --since、--until、--bucket 或 --top 同用"}, core.ExitUsage), true
		}
		comparison, errObj := core.ParseComparison(*windows)
		if errObj != nil {
			return opts, nil, emitFatal(stdout, stderr, opts, errObj, core.ExitFor(errObj)), true
		}
		opts.Comparison = comparison
	}
	seconds, bucketErr := core.ParseBucket(*buckets, opts.Stats)
	if bucketErr != nil {
		return opts, nil, emitFatal(stdout, stderr, opts, bucketErr, core.ExitFor(bucketErr)), true
	}
	opts.BucketSeconds = seconds
	top, groupErr := opts.Input.ParseGrouping(*groups, *partners, *tops, opts.Stats)
	if groupErr != nil {
		return opts, nil, emitFatal(stdout, stderr, opts, groupErr, core.ExitFor(groupErr)), true
	}
	opts.Top = top
	rest = fs.Args()
	if len(rest) == 0 {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "需要 <file>（例如：logx app.log）",
		}, core.ExitUsage), true
	}
	dashCount := 0
	for _, p := range rest {
		if p == "-" {
			dashCount++
		}
		if strings.TrimSpace(p) == "" {
			return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeInvalidInput,
				Message: "路径为空",
			}, core.ExitInvalidInput), true
		}
	}
	if dashCount > 0 && (len(rest) != 1 || dashCount != 1) {
		return opts, nil, emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "要么全是路径，要么单独一个 -，禁止混用",
		}, core.ExitUsage), true
	}
	return opts, rest, 0, false
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader)
	fmt.Fprint(w, helpExamples)
	for _, group := range helpOptionGroups {
		flags := pflag.NewFlagSet(group.title, pflag.ContinueOnError)
		flags.SortFlags = false
		for _, name := range group.names {
			flags.AddFlag(fs.Lookup(name))
		}
		fmt.Fprintf(w, "%s：\n%s\n", group.title, flags.FlagUsages())
	}
	fmt.Fprint(w, helpDetails)
}

func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error, code int) int {
	if e == nil {
		e = &core.Error{Code: core.CodeUsageError, Message: "未知错误"}
	}
	fmt.Fprintf(stderr, "logx: 错误：%s\n", diagnosticText(stderr, e.Message))
	if opts.JSON {
		if werr := writeEnvelope(stdout, opts, nil, false, e); werr != nil {
			reportOutputError(stdout, stderr, werr)
		}
	}
	return code
}

func writeEnvelope(stdout io.Writer, opts Options, report *core.LogReport, ok bool, errObj *core.Error) error {
	if opts.Follow {
		return output.WriteJSONLine(stdout, report, ok, errObj)
	}
	return output.WriteJSON(stdout, report, ok, errObj)
}

func emitOutcome(stdout, stderr io.Writer, opts Options, outcome core.Outcome) int {
	ok := outcome.ExitCode == core.ExitOK
	if opts.JSON {
		if werr := writeEnvelope(stdout, opts, outcome.Report, ok, outcome.Err); werr != nil {
			reportOutputError(stdout, stderr, werr)
		}
		return outcome.ExitCode
	}
	if outcome.Report != nil {
		if s := output.FormatResult(outcome.Report, opts.Quiet, opts.terminal); s != "" || (opts.Input.Format == "jsonl" && len(outcome.Report.Events) > 0) {
			fmt.Fprintln(stdout, s)
		}
	}
	return outcome.ExitCode
}

// contextFlag 把 -A/-B/-C 按 argv 顺序追加到同一切片。非法取值留到 ResolveContext，避免 pflag 把它们当成用法错误。
type contextFlag struct {
	kind string
	ops  *[]core.ContextOp
}

func newContextFlag(kind string, ops *[]core.ContextOp) *contextFlag {
	return &contextFlag{kind: kind, ops: ops}
}

func (c *contextFlag) String() string { return "" }
func (c *contextFlag) Type() string   { return "n" }
func (c *contextFlag) Set(raw string) error {
	*c.ops = append(*c.ops, core.ContextOp{Kind: c.kind, Raw: raw})
	return nil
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

// stopSignals 是 -f 交互停止信号。交付时未向本进程发送 SIGINT/SIGTERM。
func stopSignals() []os.Signal {
	return []os.Signal{os.Interrupt, syscall.SIGTERM}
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
