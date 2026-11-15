package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/portcheck/core"
)

// WriteJSON 把同源 CheckReport 渲染为单个 JSON envelope。
func WriteJSON(w io.Writer, report *core.CheckReport, ok bool, errObj *core.Error) error {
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

// WriteJSONCompact 把同源 CheckReport 渲染为一行紧凑 envelope（stdin 批处理，每目标一行）。
func WriteJSONCompact(w io.Writer, report *core.CheckReport, ok bool, errObj *core.Error) error {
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
	return enc.Encode(env)
}
