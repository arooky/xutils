package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

// WriteJSON 把同源报告渲染为单个 JSON envelope。
func WriteJSON(w io.Writer, command string, result any, ok bool, errObj *core.Error) error {
	if command == "" {
		command = core.ToolName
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
	enc.SetIndent("", "  ")
	return enc.Encode(env)
}
