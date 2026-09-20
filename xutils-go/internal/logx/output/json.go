package output

import (
	"encoding/json"
	"io"

	"github.com/xutils/xutils-go/internal/logx/core"
)

func envelope(report *core.LogReport, ok bool, errObj *core.Error) Envelope {
	return Envelope{
		Tool:    core.ToolName,
		Version: core.Version,
		Command: core.CommandName,
		OK:      ok,
		Result:  report,
		Error:   errorFrom(errObj),
	}
}

// WriteJSON 把同源 LogReport 渲染为单个 pretty JSON envelope（无 -f）。
func WriteJSON(w io.Writer, report *core.LogReport, ok bool, errObj *core.Error) error {
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	return enc.Encode(envelope(report, ok, errObj))
}

// WriteJSONLine 写一行 compact 完整 envelope（--json -f JSONL；Encode 自带换行）。
func WriteJSONLine(w io.Writer, report *core.LogReport, ok bool, errObj *core.Error) error {
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	return enc.Encode(envelope(report, ok, errObj))
}

// StreamEventReport 用同一 LogReport 字段描述一条新匹配事件（禁止第二套 schema）。
func StreamEventReport(paths []string, filter core.Filter, ev core.Event, scanned, matched int, exclude []string) *core.LogReport {
	path := "-"
	if len(paths) > 0 {
		path = paths[0]
	}
	ex := exclude
	if len(ex) == 0 {
		ex = nil
	}
	return &core.LogReport{
		Path:    path,
		Paths:   paths,
		Scanned: scanned,
		Matched: matched,
		Level:   filter.LevelJSON(),
		Since:   filter.SinceJSON(),
		Until:   filter.UntilJSON(),
		Exclude: ex,
		Events:  []core.Event{ev},
	}
}
