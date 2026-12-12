package output

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"

	"github.com/xutils/xutils-go/internal/core"
)

// WriteJSON 把结果渲染为单个 JSON envelope 写入 w（机器轨，文档 §4）。
//
//   - reports 非 nil：result 对象包裹 paths 数组（成功、或部分失败退出码 1 时都保留结果）。
//   - reports 为 nil：result=null（致命失败，操作未执行，如 not_found / usage_error）。
//   - ok=false 时 errObj 必须非 nil；ok=true 时 errObj 应为 nil（error=null）。
//
// SetEscapeHTML(false) 保证中文/emoji 文件名原样输出、不被转义为 \u003c 等（文档 §5.5）。
// 缩进 2 空格，对齐文档 §4.1 的规范化示例；Encoder.Encode 追加换行。
func WriteJSON(w io.Writer, reports []*core.SizeReport, ok bool, errObj *ErrorObject) error {
	env := Envelope{
		Tool:    core.ToolName,
		Version: core.Version,
		Command: core.CommandName,
		OK:      ok,
		Error:   errObj,
	}
	if reports != nil {
		env.Result = &Result{Paths: reports}
	}

	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	return enc.Encode(env)
}

// EncodePath 按完整结果中 paths 元素的缩进渲染一条报告。
func EncodePath(buf *bytes.Buffer, report *core.SizeReport) error {
	enc := json.NewEncoder(buf)
	enc.SetEscapeHTML(false)
	enc.SetIndent("      ", "  ")
	if err := enc.Encode(report); err != nil {
		return err
	}
	buf.Truncate(buf.Len() - 1)
	return nil
}

// WriteJSONBatch 复用原始信封编码，流式填充唯一的 paths 数组。
func WriteJSONBatch(w io.Writer, nonEmpty bool, errObj *ErrorObject, replay func() error) error {
	var frame bytes.Buffer
	if err := WriteJSON(&frame, []*core.SizeReport{}, errObj == nil, errObj); err != nil {
		return err
	}
	if !nonEmpty {
		_, err := frame.WriteTo(w)
		return err
	}
	before, after, found := bytes.Cut(frame.Bytes(), []byte(`"paths": []`))
	if !found {
		return fmt.Errorf("报告缺少 paths 数组")
	}
	if _, err := w.Write(before); err != nil {
		return err
	}
	if _, err := io.WriteString(w, `"paths": [`); err != nil {
		return err
	}
	if err := replay(); err != nil {
		return err
	}
	if _, err := io.WriteString(w, "\n    ]"); err != nil {
		return err
	}
	_, err := w.Write(after)
	return err
}
