package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/dnsx/core"
)

// WriteJSON 把同源 LookupReport 渲染为单个缩进 JSON envelope（单名字模式）。
func WriteJSON(w io.Writer, report *core.LookupReport, ok bool, errObj *core.Error) error {
	if report != nil && report.HistorySpilled() {
		return stageAndPublish(w, report, func(stage io.Writer) error { return writeHistoryJSON(stage, report, ok, errObj) })
	}
	return writeJSON(w, report, ok, errObj, false)
}

// WriteJSONCompact 把同源 LookupReport 渲染为一行紧凑 envelope（stdin 批量，每名一行）。
func WriteJSONCompact(w io.Writer, report *core.LookupReport, ok bool, errObj *core.Error) error {
	return writeJSON(w, report, ok, errObj, true)
}

func writeJSON(w io.Writer, report *core.LookupReport, ok bool, errObj *core.Error, compact bool) error {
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
	if !compact {
		enc.SetIndent("", "  ")
	}
	return enc.Encode(env)
}
