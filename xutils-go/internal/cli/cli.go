// Package cli 是 sizex 的运行支撑层（对应设计文档 §7.2 的 Cli 层）。
//
// 职责：pflag 装配与解析、全局选项、参数校验、颜色/TTY 检测、退出码映射、--help/--version。
// 只做流程编排与 I/O 装配，不含领域算法（算法一律下沉 core，conventions §14.1）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：C# 用 System.CommandLine 构建命令树、以异常
// 承载错误；Go 用 pflag（POSIX 短/长 flag 与 -vv 计数），以 error 返回值 + os.Exit 表达退出码。
package cli

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

// Options 是解析后的全局选项（不含任何 pflag 类型，便于传递给 core/output）。
type Options struct {
	MaxDepth   int      // -d, --max-depth（默认 0 = 仅总数）
	Sort       bool     // -s, --sort（按 bytes 降序）
	Bytes      bool     // -b, --bytes（人类轨输出精确整数字节）
	Follow     bool     // -L, --follow（跟随符号链接）
	NoFollow   bool     // --no-follow（显式不跟随，默认；与 --follow 同现时 --no-follow 胜）
	Exclude    []string // --exclude <glob>（可多次指定，排除匹配的路径）
	OneFS      bool     // -x, --one-file-system（不跨越文件系统边界）
	MaxVisited int      // --max-visited <N>（限制 -L 模式下累计进入的目录总数，0=无限）
	NoProgress bool     // --no-progress（显式关闭进度指示器，即便 stderr 为 TTY）
	Allocated  bool     // --allocated / --disk-usage（人类轨打印磁盘占用；canonical 为 --allocated）
	DedupeHL   bool     // --dedupe-hardlinks（同一 inode 体积只计一次；缺省仍各自累计）
	Jobs       int      // --jobs（并行遍历 goroutine 数，缺省 1）
	TopFiles   int      // 文件榜上限，0 禁用
	TopBy      string   // 文件榜排序指标
	Read0      bool     // --read0（stdin 以 NUL 为记录终止符；仅单独 - 时合法）
	JSON       bool     // --json（机器轨）
	Quiet      bool     // -q, --quiet（只输出顶层汇总）
	Verbose    int      // -v, --verbose（可叠加 -vv）
	NoColor    bool     // --no-color
	Help       bool     // -h, --help
	Version    bool     // -V, --version
}

// StdoutIsTTY 判定标准输出是否为终端（用 ModeCharDevice 位）。
// 颜色检测顺序 --no-color > NO_COLOR > 非 TTY（conventions §3.3、文档 §2.1）。
func StdoutIsTTY() bool {
	fi, err := os.Stdout.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// StderrIsTTY 判定标准错误是否为终端（进度指示器仅在 stderr 为 TTY 时启用）。
func StderrIsTTY() bool {
	fi, err := os.Stderr.Stat()
	if err != nil {
		return false
	}
	return fi.Mode()&os.ModeCharDevice != 0
}

// Run 是 cli 的入口：装配并解析 flag、校验、调度 core 统计、经 output 双轨渲染，返回退出码。
// stdout/stderr/stdin 由调用方注入以便测试；stdoutIsTTY 由 main 传入真实判定（测试传 false）。
func Run(args []string, stdout, stderr io.Writer, stdin io.Reader, stdoutIsTTY bool) int {
	return runWith(args, stdout, stderr, stdin, stdoutIsTTY, StderrIsTTY())
}

// run 是测试用入口：stdin 注入空流（不读 os.Stdin，避免测试卡住）。
func run(args []string, stdout, stderr io.Writer, stdoutIsTTY, stderrIsTTY bool) int {
	return runWith(args, stdout, stderr, bytes.NewReader(nil), stdoutIsTTY, stderrIsTTY)
}

// runWith 是内部实现，额外接受 stdin 与 stderrIsTTY。
func runWith(args []string, stdout, stderr io.Writer, stdin io.Reader, stdoutIsTTY, stderrIsTTY bool) int {
	return runContext(context.Background(), args, stdout, stderr, stdin, stdoutIsTTY, stderrIsTTY)
}

// RunContext 让进程入口传入中断信号，仅清单模式需要回收暂存资源。
func RunContext(ctx context.Context, args []string, stdout, stderr io.Writer, stdin io.Reader, stdoutIsTTY bool) int {
	return runContext(ctx, args, stdout, stderr, stdin, stdoutIsTTY, StderrIsTTY())
}

func runContext(ctx context.Context, args []string, stdout, stderr io.Writer, stdin io.Reader, stdoutIsTTY, stderrIsTTY bool) (exit int) {
	// 统一识别 stdout 首错与短写，诊断流仍由调用方管理。
	result := &cliio.ResultWriter{Writer: stdout}
	stdout = result
	opts, paths, code, handled := parse(args, stdout, stderr)
	if handled {
		// 帮助、版本和补全直接向结果流写入。错误信封由 emitDiagnostic 自行报告。
		if code == core.ExitOK && result.Err() != nil {
			fmt.Fprintf(stderr, "sizex: 输出错误：%v\n", result.Err())
			return core.ExitFail
		}
		return code
	}

	// --follow / --no-follow 归一：默认不跟随；两者同现时 --no-follow 胜（文档 §2.2）。
	follow := opts.Follow && !opts.NoFollow

	// v0.5：单独 `-` 从 stdin 读路径；与位置路径混用 → 用法错误 2（未读 stdin、未遍历）。
	// v0.7：--read0 只在位置参数恰为单独 - 时合法；否则同样是用法错误 2，不读 stdin、不遍历。
	if stdinMixed(paths) {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "单独的 - 表示从 stdin 读路径，不能与其他位置路径混用",
		})
	}
	if opts.Read0 && !stdinDash(paths) {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: "--read0 只在位置参数恰为单独 - 时可用",
		})
	}
	// --max-depth 负值 → 用法错误（退出码 2，文档 §2.2/§3）。
	if opts.MaxDepth < 0 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--max-depth 不能为负值：%d", opts.MaxDepth),
		})
	}

	// --max-visited 负值 → 用法错误（退出码 2）。
	if opts.MaxVisited < 0 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--max-visited 不能为负值：%d", opts.MaxVisited),
		})
	}

	// --jobs 非法 n（<1）→ 输入无效（退出码 3，文档 §5.11）。缺省 1 与 v0.5 串行兼容。
	if opts.Jobs < 1 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeInvalidInput,
			Message: fmt.Sprintf("--jobs 必须 ≥ 1：%d", opts.Jobs),
		})
	}

	// --exclude 模式预校验（W3）：空模式或 glob 语法非法 → 输入无效（退出码 3，文档 §3/§5.7）。
	// 提前拦截，避免无效模式在遍历中被 path.Match 的 ErrBadPattern 静默吞掉。
	for _, p := range opts.Exclude {
		if verr := core.ValidateExcludePattern(p); verr != nil {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeInvalidInput,
				Message: verr.Error(),
			})
		}
	}

	var scratchDir scratch
	var list *manifest
	pathCount := len(paths)
	if stdinDash(paths) {
		defer func() {
			if err := scratchDir.close(); err != nil {
				fmt.Fprintf(stderr, "sizex: 清理临时文件失败：%v\n", err)
				if exit == core.ExitOK {
					exit = core.ExitFail
				}
			}
		}()
		var failure *core.Error
		list, failure = readManifest(ctx, &scratchDir, stdin, opts.Read0)
		if failure != nil {
			return emitFatal(stdout, stderr, opts, failure)
		}
		pathCount = list.count
		paths = nil
	}

	// 输入校验：空字符串路径 → 输入无效（退出码 3，文档 §3）。
	for _, p := range paths {
		if p == "" {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeInvalidInput,
				Message: "路径参数为空字符串",
			})
		}
	}

	walkOpts := core.WalkOptions{
		MaxDepth:        opts.MaxDepth,
		Sort:            opts.Sort,
		Follow:          follow,
		ExcludePatterns: opts.Exclude,
		OneFileSystem:   opts.OneFS,
		MaxVisited:      opts.MaxVisited,
		Jobs:            opts.Jobs,
		TopFiles:        opts.TopFiles,
		TopBy:           opts.TopBy,
		DedupeHardlinks: opts.DedupeHL,
	}
	if list != nil {
		walkOpts.PrivateDir = scratchDir.private
	}
	if opts.DedupeHL {
		walkOpts.SeenInodes = map[string]struct{}{}
		walkOpts.SeenMu = &sync.Mutex{}
	}
	// D4：-q 抑制 -v/-vv 写往 stderr 的非错误诊断（-q 优先级高于 -v 的诊断输出）；结果轨（stdout）照常。
	// 进度与并行读取的 trace 共用诊断流，同一把锁保护两种写入。
	var diagnosticMu sync.Mutex
	if opts.Verbose >= 2 && !opts.Quiet {
		walkOpts.Trace = func(format string, a ...any) {
			diagnosticMu.Lock()
			defer diagnosticMu.Unlock()
			fmt.Fprintf(stderr, "sizex: "+format+"\n", a...)
		}
	}

	// 进度指示器（文档 §5.10）：仅当 stderr 为 TTY、非 JSON 轨、非 quiet、且未 --no-progress 时启用（W4）。
	// C4/C5：改为主 goroutine 内按时间节流（首次渲染也遵循 100ms 节流），彻底消除与 -vv trace
	// 并发写 stderr 的数据竞争——不再起独立 goroutine，也就无需 WaitGroup/channel 同步。
	progressOn := progressEnabled(stderrIsTTY, opts)
	// W5：多路径时 core 的 Progress 每个顶层路径从 0 重新累计，cli 层维护跨路径基线使显示值单调递增。
	var baseFiles, baseDirs, baseBytes int64
	var progressRendered bool // W4：只有真正渲染过至少一次，结束时才写清除行（快遍历不残留清除行）
	if progressOn {
		// 以启动时刻为基准，使首次渲染也遵循 100ms 节流：快遍历（<100ms）不渲染、也不写清除行（W4）。
		lastProgressRender := time.Now()
		walkOpts.Progress = func(files, dirs, bytes int64) {
			diagnosticMu.Lock()
			defer diagnosticMu.Unlock()
			if time.Since(lastProgressRender) < 100*time.Millisecond {
				return
			}
			lastProgressRender = time.Now()
			progressRendered = true
			fmt.Fprintf(stderr, "\r  扫描中... %d 文件, %d 目录, %s",
				baseFiles+files, baseDirs+dirs, core.FormatBytes(baseBytes+bytes))
		}
	}

	// D5：-v 摘要补「耗时」字段，仅度量遍历阶段（阶段 1 校验 + 阶段 2 统计）的墙钟时间。
	walkStart := time.Now()

	each := func(visit func(string) *core.Error) *core.Error {
		if list != nil {
			return list.each(ctx, visit)
		}
		for _, p := range paths {
			if err := visit(p); err != nil {
				return err
			}
		}
		return nil
	}
	// 全部顶层路径预检完成前不启动遍历。
	if failure := each(func(path string) *core.Error { return core.CheckTopPath(path, follow) }); failure != nil {
		return emitFatal(stdout, stderr, opts, failure)
	}

	human := output.HumanOptions{Bytes: opts.Bytes, Quiet: opts.Quiet, Color: colorFrom(opts.NoColor, stdoutIsTTY), Allocated: opts.Allocated}
	var staged *batch
	if list != nil {
		staged = newBatch(&scratchDir, opts, human)
	}
	reports := make([]*core.SizeReport, 0, len(paths))
	var totalDeduped int64
	failure := each(func(path string) *core.Error {
		rep, e := core.StatPathContext(ctx, path, walkOpts)
		if e != nil {
			return e
		}
		baseFiles += rep.Files
		baseDirs += rep.Dirs
		baseBytes += rep.Bytes
		totalDeduped += rep.HardlinksDeduped
		if staged != nil {
			if err := staged.add(rep); err != nil {
				return batchError(err)
			}
		} else {
			reports = append(reports, rep)
		}
		return nil
	})
	if progressRendered {
		fmt.Fprintf(stderr, "\r%-60s\r", "")
	}
	if failure != nil {
		return emitFatal(stdout, stderr, opts, failure)
	}

	partial := false
	if staged != nil {
		if err := staged.prepare(ctx); err != nil {
			return emitFatal(stdout, stderr, opts, batchError(err))
		}
		partial = staged.partial
		if partial {
			if err := staged.replay(ctx, stderr, true); err != nil {
				return emitFatal(stdout, stderr, opts, batchError(err))
			}
		}
	} else {
		if opts.Sort {
			core.SortReports(reports)
		}
		for _, r := range reports {
			for _, we := range r.Errors {
				partial = true
				fmt.Fprintf(stderr, "sizex: 警告：跳过 %s（%s）\n", we.Path, we.Message)
			}
		}
	}

	if opts.Verbose >= 1 && !opts.Quiet {
		if opts.DedupeHL {
			fmt.Fprintf(stderr, "sizex: 统计完成：%d 个路径，%d 文件，%d 目录，%d 字节，硬链接去重 %d 次，耗时 %s\n",
				pathCount, baseFiles, baseDirs, baseBytes, totalDeduped, formatElapsed(time.Since(walkStart)))
		} else {
			fmt.Fprintf(stderr, "sizex: 统计完成：%d 个路径，%d 文件，%d 目录，%d 字节，耗时 %s\n",
				pathCount, baseFiles, baseDirs, baseBytes, formatElapsed(time.Since(walkStart)))
		}
	}

	var errObj *output.ErrorObject
	if partial {
		errObj = &output.ErrorObject{Code: core.CodePartialFailure, Message: "存在被跳过的子项，结果为部分统计"}
	}
	var err error
	switch {
	case staged != nil:
		err = staged.write(ctx, stdout, errObj)
	case opts.JSON:
		err = output.WriteJSON(stdout, reports, !partial, errObj)
	default:
		err = output.WriteHuman(stdout, reports, human)
	}
	if err != nil {
		fmt.Fprintf(stderr, "sizex: 输出错误：%v\n", err)
		return core.ExitFail
	}
	if partial {
		return core.ExitFail
	}
	return core.ExitOK
}

// parse 装配 pflag、解析 args，返回 (选项, 路径, 退出码, 是否已终结)。
// handled=true 表示已在 parse 内完成输出（--help / --version / 用法错误），调用方直接返回 code。
func parse(args []string, stdout, stderr io.Writer) (opts Options, paths []string, code int, handled bool) {
	fs := pflag.NewFlagSet(core.ToolName, pflag.ContinueOnError)
	fs.SetOutput(stderr)
	fs.SortFlags = false // 保持帮助中 flag 的声明顺序稳定

	fs.IntVarP(&opts.MaxDepth, "max-depth", "d", 0, "展开到第 N 层子目录并打小计（0 = 仅总数）")
	fs.BoolVarP(&opts.Sort, "sort", "s", false, "按 bytes 降序排列结果")
	fs.BoolVarP(&opts.Bytes, "bytes", "b", false, "人类轨输出精确整数字节而非人类可读单位")
	fs.BoolVarP(&opts.Follow, "follow", "L", false, "跟随符号链接（默认不跟随；DAG 密集布局下跟随链接可能较慢）")
	fs.BoolVar(&opts.NoFollow, "no-follow", false, "不跟随符号链接（默认；与 --follow 同现时本项胜）")
	fs.StringArrayVar(&opts.Exclude, "exclude", nil, "排除匹配 glob 的路径（可多次指定）")
	fs.BoolVarP(&opts.OneFS, "one-file-system", "x", false, "不跨越文件系统边界")
	fs.IntVar(&opts.MaxVisited, "max-visited", 0, "限制 -L 模式下累计进入的目录总数（0=无限）")
	fs.BoolVar(&opts.NoProgress, "no-progress", false, "关闭进度指示器（即便 stderr 为 TTY 也不显示扫描进度）")
	fs.BoolVar(&opts.Allocated, "allocated", false, "人类轨按磁盘占用（allocated size）输出；JSON 始终含 allocated_bytes")
	fs.BoolVar(&opts.Allocated, "disk-usage", false, "等同 --allocated")
	fs.BoolVar(&opts.DedupeHL, "dedupe-hardlinks", false, "同一硬链接只计一次体积（缺省各自累计，与 v0.3 兼容）")
	fs.IntVar(&opts.Jobs, "jobs", 1, "目录读取并发上限（正整数，默认 1，最多同时读 64 个目录）")
	fs.BoolVar(&opts.Read0, "read0", false, "stdin 以 NUL 为记录终止符（仅与单独 - 同用）")
	var rawTopFiles string
	fs.StringVar(&rawTopFiles, "top-files", "", "每个输入路径列出最多 N 个普通文件（整数 1..10000）")
	fs.StringVar(&opts.TopBy, "top-by", "bytes", "文件榜排序指标：bytes 或 allocated（需 --top-files）")
	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出顶层汇总行，抑制子目录明细及文件榜单")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")
	shell := fs.String("completion", "", "单独输出静态补全脚本（bash、zsh 或 pwsh）")

	fs.Usage = func() { printHelp(stderr, fs) }

	if err := fs.Parse(args); err != nil {
		// #15：用 errors.Is 而非 == 判 pflag.ErrHelp（兼容被包装的错误），且不再重复 printHelp：
		// --help 的正常路径由下方 opts.Help 分支统一输出；此处仅处理 pflag 内部触发的 ErrHelp。
		if errors.Is(err, pflag.ErrHelp) {
			return opts, nil, core.ExitOK, true
		}
		if strings.Contains(err.Error(), "--top-files") || strings.Contains(err.Error(), "--top-by") {
			code := emitDiagnostic(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: err.Error()}, cliio.FlagError(err))
			return opts, nil, code, true
		}
		// 未知 flag / 缺参数值 / flag 组合错误 → 用法错误（退出码 2，文档 §3）。
		fmt.Fprintf(stderr, "sizex: %s\n", cliio.FlagError(err))
		fmt.Fprintf(stderr, "运行 'sizex --help' 查看用法。\n")
		return opts, nil, core.ExitUsage, true
	}

	if fs.Changed("completion") {
		return opts, nil, writeCompletion(args, fs, *shell, stdout, stderr), true
	}
	if opts.Help {
		printHelp(stdout, fs)
		return opts, nil, core.ExitOK, true
	}
	if opts.Version {
		fmt.Fprintf(stdout, "%s %s\n", core.ToolName, core.Version)
		return opts, nil, core.ExitOK, true
	}

	// 新参数在读取 stdin、校验路径和遍历之前完成预检。
	topFilesSet := fs.Changed("top-files")
	if fs.Changed("top-by") && !topFilesSet {
		code := emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--top-by 必须与 --top-files 同用"})
		return opts, nil, code, true
	}
	if topFilesSet {
		n, err := strconv.ParseInt(rawTopFiles, 10, 64)
		if err != nil && !errors.Is(err, strconv.ErrRange) {
			code := emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeUsageError, Message: "--top-files 必须为整数"})
			return opts, nil, code, true
		}
		if err != nil || n < 1 || n > 10000 {
			code := emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeInvalidInput, Message: "--top-files 必须在 1..10000 范围内"})
			return opts, nil, code, true
		}
		opts.TopFiles = int(n)
	}
	if opts.TopBy != "bytes" && opts.TopBy != "allocated" {
		code := emitFatal(stdout, stderr, opts, &core.Error{Code: core.CodeInvalidInput, Message: "--top-by 必须为 bytes 或 allocated"})
		return opts, nil, code, true
	}

	paths = fs.Args()
	if len(paths) == 0 {
		paths = []string{"."} // 省略路径时统计当前目录（文档 §2）
	}
	return opts, paths, 0, false
}

func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader, helpExamples)
	for _, section := range []struct {
		title string
		flags []string
	}{
		{"查看目录大小", []string{"max-depth", "sort", "bytes"}},
		{"找最大文件", []string{"top-files", "top-by"}},
		{"需要时调整统计方式", []string{"allocated", "disk-usage", "dedupe-hardlinks", "exclude", "one-file-system", "follow", "no-follow", "max-visited", "jobs"}},
		{"输入与输出", []string{"read0", "json", "quiet", "verbose", "no-color", "no-progress"}},
		{"帮助与版本", []string{"help", "version", "completion"}},
	} {
		group := pflag.NewFlagSet(section.title, pflag.ContinueOnError)
		group.SortFlags = false
		for _, name := range section.flags {
			group.AddFlag(fs.Lookup(name))
		}
		fmt.Fprintf(w, "%s选项：\n%s\n", section.title, group.FlagUsages())
	}
	fmt.Fprint(w, helpFooter)
}

// emitFatal 处理致命错误（退出码 1/2/3/4/5）：消息写 stderr；JSON 轨输出 result=null 的 envelope，
// 人类轨 stdout 不输出任何结果数据（stdout 只放结果，conventions §3.1）。
func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error) int {
	return emitDiagnostic(stdout, stderr, opts, e, e.Message)
}

func emitDiagnostic(stdout, stderr io.Writer, opts Options, e *core.Error, message string) int {
	fmt.Fprintf(stderr, "sizex: 错误：%s\n", message)
	if opts.JSON {
		// #16：对齐成功路径，写失败时向 stderr 提示（退出码仍保留 e.ExitCode()，不被覆写）。
		if werr := output.WriteJSON(stdout, nil, false, &output.ErrorObject{Code: e.Code, Message: e.Message}); werr != nil {
			fmt.Fprintf(stderr, "sizex: 输出错误：%v\n", werr)
		}
	}
	return e.ExitCode()
}

// formatElapsed 把耗时格式化为简洁可读串（D5）：四舍五入到 0.1ms 粒度，
// 避免 -v 摘要出现过长的纳秒串（如 "1.234567ms" → "1.2ms"）。
func formatElapsed(d time.Duration) string {
	return d.Round(100 * time.Microsecond).String()
}

// colorFrom 按优先级判定是否着色：--no-color flag > NO_COLOR 环境变量 > 非 TTY（conventions §3.3）。
func colorFrom(noColorFlag, stdoutIsTTY bool) bool {
	if noColorFlag {
		return false
	}
	if os.Getenv("NO_COLOR") != "" {
		return false
	}
	return stdoutIsTTY
}

// progressEnabled 判定是否启用进度指示器（文档 §5.10、W4）：
// 需同时满足 stderr 为 TTY、非 JSON 轨、非 quiet、且未显式 --no-progress。
// 抽出为纯函数便于表驱动单测各开关组合（尤其 --no-progress opt-out）。
func progressEnabled(stderrIsTTY bool, opts Options) bool {
	return stderrIsTTY && !opts.JSON && !opts.Quiet && !opts.NoProgress
}
