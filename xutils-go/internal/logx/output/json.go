package output

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"

	"github.com/xutils/xutils-go/internal/logx/core"
)

// WriteJSONEvents 从原Envelope/LogReport生成元数据，只把events数组逐事件回放。
// 保持原pretty布局与同源schema；不复制第二套字段表或构造整份JSON字符串。
func WriteJSONEvents(w io.Writer, report *core.LogReport, replay func(func(core.Event) error) error) error {
	copy := *report
	copy.Events = []core.Event{}
	var header bytes.Buffer
	if err := WriteJSON(&header, &copy, true, nil); err != nil {
		return err
	}
	data := header.Bytes()
	marker := []byte(`"events": []`)
	at := bytes.Index(data, marker)
	if at < 0 {
		return fmt.Errorf("日志结果events数组不存在")
	}
	start := at + len(marker) - 2
	if _, err := w.Write(data[:start+1]); err != nil {
		return err
	}
	count := 0
	err := replay(func(ev core.Event) error {
		if count != 0 {
			if _, err := io.WriteString(w, ","); err != nil {
				return err
			}
		}
		if _, err := io.WriteString(w, "\n      "); err != nil {
			return err
		}
		var event bytes.Buffer
		enc := json.NewEncoder(&event)
		enc.SetEscapeHTML(false)
		enc.SetIndent("      ", "  ")
		if err := enc.Encode(ev); err != nil {
			return err
		}
		if _, err := w.Write(bytes.TrimSuffix(event.Bytes(), []byte{'\n'})); err != nil {
			return err
		}
		count++
		return nil
	})
	if err != nil {
		return err
	}
	if count != 0 {
		if _, err := io.WriteString(w, "\n    "); err != nil {
			return err
		}
	}
	_, err = w.Write(data[start+1:])
	return err
}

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

// StreamEventReport 用同一 LogReport 字段描述一条新输出事件（命中或上下文；禁止第二套 schema）。
func StreamEventReport(paths []string, filter core.Filter, ctx core.Context, ev core.Event, scanned, matched int, exclude []string) *core.LogReport {
	path := "-"
	if len(paths) > 0 {
		path = paths[0]
	}
	ex := exclude
	if len(ex) == 0 {
		ex = nil
	}
	rep := &core.LogReport{
		Path:    path,
		Paths:   paths,
		Scanned: scanned,
		Matched: matched,
		Exclude: ex,
		Events:  []core.Event{ev},
	}
	filter.Stamp(rep)
	ctx.Stamp(rep)
	return rep
}
