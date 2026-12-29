package cli

import (
	"fmt"
	"io"

	"github.com/xutils/xutils-go/internal/cliio"
	"github.com/xutils/xutils-go/internal/logx/output"
)

// resultOutput 只适配本工具的诊断与退出码；首错/短写处理复用cliio。
type resultOutput struct {
	*cliio.ResultWriter
	reported bool
}

func (w *resultOutput) finish(stderr io.Writer, diagnostics *cliio.ResultWriter, code *int) {
	if w.Err() != nil {
		reportOutputError(w, stderr, w.Err())
	}
	if *code == 0 && (w.Err() != nil || diagnostics.Err() != nil) {
		*code = 1
	}
}
func reportOutputError(stdout, stderr io.Writer, err error) {
	if w, ok := stdout.(*resultOutput); ok {
		if w.reported {
			return
		}
		w.reported = true
	}
	fmt.Fprintf(stderr, "logx: 输出错误：%s\n", diagnosticText(stderr, err.Error()))
}

// 已产生的业务非零码优先；仅把原成功转换为I/O失败。
func outputFailureCode(code int) int {
	if code != 0 {
		return code
	}
	return 1
}

// 在添加程序自身的颜色之前处理外部字段，标准错误独立于标准输出。
type diagnosticOutput struct {
	io.Writer
	terminal bool
}

func diagnosticText(w io.Writer, text string) string {
	if d, ok := w.(diagnosticOutput); ok && d.terminal {
		return output.TerminalText(text)
	}
	return text
}
