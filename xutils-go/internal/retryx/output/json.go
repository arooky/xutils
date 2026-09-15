package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/retryx/core"
)

// WriteJSON 把同源 RetryReport 渲染为单个 JSON envelope。
// report 为 nil 时 result=null（用法错误、命令未找到等未进入循环的失败）。
func WriteJSON(w io.Writer, report *core.RetryReport, ok bool, errObj *core.Error) error {
	env := Envelope{
		Tool:    core.ToolName,
		Version: core.Version,
		Command: core.CommandName,
		OK:      ok,
		Result:  report,
		Error:   errorFrom(errObj),
	}
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	return enc.Encode(env)
}
