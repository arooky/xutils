package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/exitx/core"
)

// WriteJSON 把同源 ExplainReport 渲染为单个 JSON envelope。
func WriteJSON(w io.Writer, report *core.ExplainReport, ok bool, errObj *core.Error) error {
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
