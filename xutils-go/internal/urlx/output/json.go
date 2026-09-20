package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/urlx/core"
)

// WriteJSON 把同源报告渲染为单个 indented JSON envelope（单次调用）。
func WriteJSON(w io.Writer, command string, result any, ok bool, errObj *core.Error) error {
	return writeJSON(w, command, result, ok, errObj, false)
}

// WriteJSONL 把同源报告渲染为一行 compact envelope（stdin 批处理 JSONL）。
func WriteJSONL(w io.Writer, command string, result any, ok bool, errObj *core.Error) error {
	return writeJSON(w, command, result, ok, errObj, true)
}

func writeJSON(w io.Writer, command string, result any, ok bool, errObj *core.Error, compact bool) error {
	if command == "" {
		command = core.CommandName
	}
	env := Envelope{
		Tool:    core.ToolName,
		Version: core.Version,
		Command: command,
		OK:      ok,
		Result:  result,
		Error:   errorFrom(errObj),
	}
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	if !compact {
		enc.SetIndent("", "  ")
	}
	return enc.Encode(env)
}
