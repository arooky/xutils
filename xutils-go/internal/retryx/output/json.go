package output

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"os"

	"github.com/xutils/xutils-go/internal/retryx/core"
)

// PreparationError 表示业务JSON尚未发布时的私有存储/编码故障。
type PreparationError struct{ Err error }

func (e *PreparationError) Error() string { return "无法准备完整JSON结果：" + e.Err.Error() }
func (e *PreparationError) Unwrap() error { return e.Err }

// WriteJSON 把同源 RetryReport 渲染为单个 JSON envelope。
// report 为 nil 时 result=null（用法错误、命令未找到等未进入循环的失败）。
func WriteJSON(w io.Writer, report *core.RetryReport, ok bool, errObj *core.Error) error {
	stopPipeReporting := reportPipeErrors()
	defer stopPipeReporting()
	env := Envelope{
		Tool:    core.ToolName,
		Version: core.Version,
		Command: core.CommandName,
		OK:      ok,
		Result:  report,
		Error:   errorFrom(errObj),
	}
	if report != nil && report.HistorySpilled() {
		stage, err := report.NewOutputStage()
		if err != nil {
			return &PreparationError{err}
		}
		defer func() { _ = stage.Close(); _ = os.Remove(stage.Name()) }()
		if err := writeStagedJSON(stage, env); err != nil {
			return &PreparationError{err}
		}
		if err := stage.Sync(); err != nil {
			return &PreparationError{err}
		}
		if _, err := stage.Seek(0, io.SeekStart); err != nil {
			return &PreparationError{err}
		}
		// 发布前完整确认可读取；不把历史或JSON再还原成大slice/字符串。
		if _, err := io.Copy(io.Discard, stage); err != nil {
			return &PreparationError{err}
		}
		if _, err := stage.Seek(0, io.SeekStart); err != nil {
			return &PreparationError{err}
		}
		_, err = io.Copy(w, stage)
		return err // 发布期错误（含stdout断管）不能再追加第二份JSON。
	}
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	return enc.Encode(env)
}

func writeStagedJSON(w io.Writer, env Envelope) error {
	report := env.Result
	copyReport := *report
	copyReport.History = nil
	env.Result = &copyReport
	var header bytes.Buffer
	enc := json.NewEncoder(&header)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	if err := enc.Encode(env); err != nil {
		return err
	}
	marker := []byte(`"history": null`)
	parts := bytes.SplitN(header.Bytes(), marker, 2)
	if len(parts) != 2 {
		return fmt.Errorf("JSON历史占位符缺失")
	}
	if _, err := w.Write(parts[0]); err != nil {
		return err
	}
	if _, err := io.WriteString(w, `"history": [`); err != nil {
		return err
	}
	count := 0
	if err := report.EachAttempt(func(record core.AttemptRecord) error {
		separator := "\n"
		if count > 0 {
			separator = ",\n"
		}
		if _, err := io.WriteString(w, separator+"      "); err != nil {
			return err
		}
		raw, err := json.MarshalIndent(record, "      ", "  ")
		if err != nil {
			return err
		}
		if _, err := w.Write(raw); err != nil {
			return err
		}
		count++
		return nil
	}); err != nil {
		return err
	}
	if count != report.AttemptsUsed {
		return fmt.Errorf("JSON历史记录数量不完整")
	}
	if count > 0 {
		if _, err := io.WriteString(w, "\n    "); err != nil {
			return err
		}
	}
	if _, err := io.WriteString(w, "]"); err != nil {
		return err
	}
	_, err := w.Write(parts[1])
	return err
}
