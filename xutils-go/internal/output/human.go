package output

import (
	"fmt"
	"io"
	"strconv"

	"github.com/xutils/xutils-go/internal/core"
)

// HumanOptions 是人类轨渲染选项（全部来自 cli 解析后的全局选项，不含 pflag 类型）。
type HumanOptions struct {
	Bytes     bool // --bytes：输出精确整数字节而非人类可读单位（文档 §2.2）
	Quiet     bool // -q：只输出顶层汇总行，抑制 --max-depth 子目录明细（文档 §2.1）
	Color     bool // 是否着色（--no-color > NO_COLOR > 非 TTY 判定，文档 §2.1/conventions §3.3）
	Allocated bool // --allocated：打印磁盘占用而非 apparent（文档 §5.2）；JSON 不受影响
}

// ANSI 颜色码：仅用于人类轨增强可读性；无色时信息不丢失（conventions §3.3）。
// 测试在非 TTY 下运行，Color=false，golden 输出不含任何 ANSI 转义。
const (
	ansiReset  = "\x1b[0m"
	ansiCyan   = "\x1b[36m"
	ansiGreen  = "\x1b[32m"
	ansiYellow = "\x1b[33m"
	ansiRed    = "\x1b[31m"
)

// WriteHuman 把结果渲染为人类可读文本写入 w（人类轨，文档 §2.4）。
// 每个路径一行「<size>\t<path>」（TAB 分隔，对齐 du 习惯、便于 awk/cut 消费）；
// --max-depth>0 且非 --quiet 时递归输出子目录小计行（已按 --sort 排好序）。
func WriteHuman(w io.Writer, reports []*core.SizeReport, opts HumanOptions) error {
	for _, r := range reports {
		if err := writeHumanReport(w, r, opts); err != nil {
			return err
		}
		if !opts.Quiet && r.TopFiles != nil {
			if err := writeTopFiles(w, r.TopFiles, opts); err != nil {
				return err
			}
		}
	}
	return nil
}

func writeHumanReport(w io.Writer, r *core.SizeReport, opts HumanOptions) error {
	value := r.Bytes
	human := r.Human // 默认 apparent，与 JSON 轨的 human 字段同源（文档 §4.2）
	if opts.Allocated {
		value = r.AllocatedBytes
		human = core.FormatBytes(r.AllocatedBytes)
	}
	size := human
	if opts.Bytes {
		size = strconv.FormatInt(value, 10) // --bytes：精确整数
	}
	if opts.Color {
		size = colorize(size, value)
	}
	if _, err := fmt.Fprintf(w, "%s\t%s\n", size, r.Path); err != nil {
		return err
	}
	if !opts.Quiet {
		for _, c := range r.Children {
			if err := writeHumanReport(w, c, opts); err != nil {
				return err
			}
		}
	}
	return nil
}

// colorize 按字节量级给 size 着色（B 青、KiB 绿、MiB 黄、GiB+ 红）。
// 颜色不承载唯一信息——无色时同样的 size 文本照常输出（conventions §3.3）。
func colorize(size string, b int64) string {
	var code string
	switch {
	case b >= 1<<30:
		code = ansiRed
	case b >= 1<<20:
		code = ansiYellow
	case b >= 1<<10:
		code = ansiGreen
	default:
		code = ansiCyan
	}
	return code + size + ansiReset
}
