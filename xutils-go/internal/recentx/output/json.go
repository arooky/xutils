package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/recentx/core"
)

// WriteJSON 把同源 RecentReport 渲染为单个 JSON envelope。
func WriteJSON(w io.Writer, report *core.RecentReport, ok bool, errObj *core.Error) error {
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
