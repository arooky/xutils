package cli

import (
	"fmt"
	"github.com/xutils/xutils-go/internal/dnsx/core"
	"io"
)

// 检查结果本身由结果流表达；真实查询失败在默认人读模式说明下一步。
func writeLookupDiagnostic(stderr io.Writer, opts Options, out core.Outcome) {
	if opts.JSON || opts.Quiet || out.Err == nil || out.Err.Code == core.CodeMismatch {
		return
	}
	name := "该名字"
	if out.Report != nil {
		name = out.Report.Name
	}
	var message string
	switch out.Err.Code {
	case core.CodeNotFound:
		message = fmt.Sprintf("未找到 %s 的解析记录；请检查名称和服务器地址。", name)
	case core.CodeNoRecords:
		message = fmt.Sprintf("%s 没有所选类型的记录；可检查 --type。", name)
	case core.CodeTimeout:
		message = fmt.Sprintf("查询 %s 超时；请检查服务器地址或调整 --timeout。", name)
	case core.CodeLookupFailed:
		message = fmt.Sprintf("无法查询 %s；请检查服务器可用性：%s", name, out.Err.Message)
	default:
		message = out.Err.Message
	}
	fmt.Fprintln(stderr, "dnsx: "+message)
}
