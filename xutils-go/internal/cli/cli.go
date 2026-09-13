// Package cli 是 sizex 的运行支撑层（对应设计文档 §7.2 的 Cli 层）。
//
// 职责：pflag 装配与解析、全局选项、参数校验、颜色/TTY 检测、退出码映射、--help/--version。
// 只做流程编排与 I/O 装配，不含领域算法（算法一律下沉 core，conventions §14.1）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：C# 用 System.CommandLine 构建命令树、以异常
// 承载错误；Go 用 pflag（POSIX 短/长 flag 与 -vv 计数），以 error 返回值 + os.Exit 表达退出码。
package cli

import (
	"errors"
	"fmt"
	"io"
	"os"
	"time"

	"github.com/spf13/pflag"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

// Options 是解析后的全局选项（不含任何 pflag 类型，便于传递给 core/output）。
type Options struct {
	MaxDepth int  // -d, --max-depth（默认 0 = 仅总数）
	Sort     bool // -s, --sort（按 bytes 降序）
	Bytes    bool // -b, --bytes（人类轨输出精确整数字节）
	Follow   bool // -L, --follow（跟随符号链接）
	NoFollow bool // --no-follow（显式不跟随，默认；与 --follow 同现时 --no-follow 胜）
	JSON     bool // --json（机器轨）
	Quiet    bool // -q, --quiet（只输出顶层汇总）
	Verbose  int  // -v, --verbose（可叠加 -vv）
	NoColor  bool // --no-color
	Help     bool // -h, --help
	Version  bool // -V, --version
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

// Run 是 cli 的入口：装配并解析 flag、校验、调度 core 统计、经 output 双轨渲染，返回退出码。
// stdout/stderr 由调用方注入以便测试；stdoutIsTTY 由 main 传入真实判定（测试传 false）。
func Run(args []string, stdout, stderr io.Writer, stdoutIsTTY bool) int {
	opts, paths, code, handled := parse(args, stdout, stderr)
	if handled {
		return code
	}

	// --follow / --no-follow 归一：默认不跟随；两者同现时 --no-follow 胜（文档 §2.2）。
	follow := opts.Follow && !opts.NoFollow

	// 输入校验：空字符串路径 → 输入无效（退出码 3，文档 §3）。
	for _, p := range paths {
		if p == "" {
			return emitFatal(stdout, stderr, opts, &core.Error{
				Code:    core.CodeInvalidInput,
				Message: "路径参数为空字符串",
			})
		}
	}

	// --max-depth 负值 → 用法错误（退出码 2，文档 §2.2/§3）。
	if opts.MaxDepth < 0 {
		return emitFatal(stdout, stderr, opts, &core.Error{
			Code:    core.CodeUsageError,
			Message: fmt.Sprintf("--max-depth 不能为负值：%d", opts.MaxDepth),
		})
	}

	walkOpts := core.WalkOptions{MaxDepth: opts.MaxDepth, Sort: opts.Sort, Follow: follow}
	// D4：-q 抑制 -v/-vv 写往 stderr 的非错误诊断（-q 优先级高于 -v 的诊断输出）；结果轨（stdout）照常。
	if opts.Verbose >= 2 && !opts.Quiet {
		walkOpts.Trace = func(format string, a ...any) {
			fmt.Fprintf(stderr, "sizex: "+format+"\n", a...)
		}
	}

	// D5：-v 摘要补「耗时」字段，仅度量遍历阶段（阶段 1 校验 + 阶段 2 统计）的墙钟时间。
	walkStart := time.Now()

	// 阶段 1：fail-fast 校验所有顶层路径（存在性 + 可访问性，文档 §3）。
	// 任一失败立即以对应退出码终止，result=null。
	for _, p := range paths {
		if e := core.CheckTopPath(p, follow); e != nil {
			return emitFatal(stdout, stderr, opts, e)
		}
	}

	// 阶段 2：逐个统计（全部顶层路径已校验通过）。
	reports := make([]*core.SizeReport, 0, len(paths))
	for _, p := range paths {
		rep, e := core.StatPath(p, walkOpts)
		if e != nil {
			// 防御性处理：阶段 1 已拦截顶层致命错误，此处理论上不触发。
			return emitFatal(stdout, stderr, opts, e)
		}
		reports = append(reports, rep)
	}

	// --sort：多个顶层路径之间按 bytes 降序（children 已在 core 内排序，文档 §2.2）。
	if opts.Sort {
		core.SortReports(reports)
	}

	// 深层跳过项 → 警告写 stderr，最终以退出码 1（部分失败）结束（文档 §3）。
	partial := false
	for _, r := range reports {
		for _, we := range r.Errors {
			partial = true
			fmt.Fprintf(stderr, "sizex: 警告：跳过 %s（%s）\n", we.Path, we.Message)
		}
	}

	if opts.Verbose >= 1 && !opts.Quiet {
		var totalFiles, totalDirs, totalBytes int64
		for _, r := range reports {
			totalFiles += r.Files
			totalDirs += r.Dirs
			totalBytes += r.Bytes
		}
		fmt.Fprintf(stderr, "sizex: 统计完成：%d 个路径，%d 文件，%d 目录，%d 字节，耗时 %s\n",
			len(reports), totalFiles, totalDirs, totalBytes, formatElapsed(time.Since(walkStart)))
	}

	// 渲染：stdout 只放结果数据（conventions §3.1）。
	colorEnabled := colorFrom(opts.NoColor, stdoutIsTTY)
	if opts.JSON {
		ok := !partial
		var errObj *output.ErrorObject
		if partial {
			errObj = &output.ErrorObject{
				Code:    core.CodePartialFailure,
				Message: "存在被跳过的子项，结果为部分统计",
			}
		}
		if err := output.WriteJSON(stdout, reports, ok, errObj); err != nil {
			fmt.Fprintf(stderr, "sizex: 输出错误：%v\n", err)
			return core.ExitFail
		}
	} else {
		err := output.WriteHuman(stdout, reports, output.HumanOptions{
			Bytes: opts.Bytes,
			Quiet: opts.Quiet,
			Color: colorEnabled,
		})
		if err != nil {
			fmt.Fprintf(stderr, "sizex: 输出错误：%v\n", err)
			return core.ExitFail
		}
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
	fs.BoolVar(&opts.JSON, "json", false, "机器轨输出（JSON envelope）")
	fs.BoolVarP(&opts.Quiet, "quiet", "q", false, "只输出顶层汇总行，抑制子目录明细")
	fs.CountVarP(&opts.Verbose, "verbose", "v", "详细模式，写 stderr；可叠加 -vv")
	fs.BoolVar(&opts.NoColor, "no-color", false, "禁用颜色（同时尊重 NO_COLOR 与非 TTY）")
	fs.BoolVarP(&opts.Help, "help", "h", false, "显示帮助")
	fs.BoolVarP(&opts.Version, "version", "V", false, "显示版本")

	fs.Usage = func() { printHelp(stderr, fs) }

	if err := fs.Parse(args); err != nil {
		// #15：用 errors.Is 而非 == 判 pflag.ErrHelp（兼容被包装的错误），且不再重复 printHelp：
		// --help 的正常路径由下方 opts.Help 分支统一输出；此处仅处理 pflag 内部触发的 ErrHelp。
		if errors.Is(err, pflag.ErrHelp) {
			return opts, nil, core.ExitOK, true
		}
		// 未知 flag / 缺参数值 / flag 组合错误 → 用法错误（退出码 2，文档 §3）。
		fmt.Fprintf(stderr, "sizex: %v\n", err)
		fmt.Fprintf(stderr, "运行 'sizex --help' 查看用法。\n")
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

	paths = fs.Args()
	if len(paths) == 0 {
		paths = []string{"."} // 省略路径时统计当前目录（文档 §2）
	}
	return opts, paths, 0, false
}

// printHelp 输出完整帮助：描述 + USAGE + flag 用法（pflag 自动生成）+ 示例即契约。
func printHelp(w io.Writer, fs *pflag.FlagSet) {
	fmt.Fprint(w, helpHeader)
	fmt.Fprint(w, "选项：\n")
	fmt.Fprint(w, fs.FlagUsages())
	fmt.Fprint(w, "\n"+helpExamples)
}

// emitFatal 处理致命错误（退出码 1/2/3/4/5）：消息写 stderr；JSON 轨输出 result=null 的 envelope，
// 人类轨 stdout 不输出任何结果数据（stdout 只放结果，conventions §3.1）。
func emitFatal(stdout, stderr io.Writer, opts Options, e *core.Error) int {
	fmt.Fprintf(stderr, "sizex: 错误：%s\n", e.Message)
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
