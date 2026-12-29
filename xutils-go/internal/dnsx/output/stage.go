package output

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"github.com/xutils/xutils-go/internal/dnsx/core"
	"io"
	"os"
	"strings"
)

type PreparationError struct{ Err error }

func (e *PreparationError) Error() string { return "无法准备完整结果：" + e.Err.Error() }
func (e *PreparationError) Unwrap() error { return e.Err }

type contextReader struct {
	ctx context.Context
	r   io.Reader
}

func (r contextReader) Read(p []byte) (int, error) {
	if e := r.ctx.Err(); e != nil {
		return 0, e
	}
	return r.r.Read(p)
}

type contextWriter struct {
	ctx context.Context
	w   io.Writer
}

const stageBufferBytes = 256 << 10

// 隐藏Discard的ReaderFrom，确保完整读回使用同一个有界大块，避免逐8KiB跨文件系统读取。
type writerOnly struct{ io.Writer }

func (w contextWriter) Write(p []byte) (int, error) {
	if e := w.ctx.Err(); e != nil {
		return 0, e
	}
	return w.w.Write(p)
}

// 准备期完整落盘并读回，发布期不再还原历史。stdout失败不能追加另一份结果。
func stageAndPublish(w io.Writer, r *core.LookupReport, encode func(io.Writer) error) (resultErr error) {
	f, e := r.NewOutputStage()
	if e != nil {
		return &PreparationError{e}
	}
	defer func() { resultErr = errors.Join(resultErr, f.Close(), os.Remove(f.Name())) }()
	b := bufio.NewWriterSize(contextWriter{r.OutputContext(), f}, stageBufferBytes)
	copyBuffer := make([]byte, stageBufferBytes)
	if e = encode(b); e == nil {
		e = b.Flush()
	}
	if e == nil {
		e = f.Sync()
	}
	if e == nil {
		_, e = f.Seek(0, io.SeekStart)
	}
	if e == nil {
		_, e = io.CopyBuffer(writerOnly{io.Discard}, contextReader{r.OutputContext(), f}, copyBuffer)
	}
	if e == nil {
		_, e = f.Seek(0, io.SeekStart)
	}
	if e != nil {
		return &PreparationError{e}
	}
	_, e = io.CopyBuffer(w, contextReader{r.OutputContext(), f}, copyBuffer)
	return e
}

// 投影仅决定字段及序列化顺序，业务数据仍取自同一个LookupReport。
type historyProjection struct {
	Name      string         `json:"name"`
	Types     []string       `json:"types"`
	Records   []core.Record  `json:"records"`
	ElapsedMs float64        `json:"elapsed_ms"`
	TimeoutMs float64        `json:"timeout_ms"`
	Server    string         `json:"server,omitempty"`
	System    *[]core.Record `json:"system,omitempty"`
	*core.RepeatSummary
	Attempts json.RawMessage `json:"attempts"`
	Match    *bool           `json:"match,omitempty"`
	CNAME    *[]string       `json:"cname,omitempty"`
}

func writeHistoryJSON(w io.Writer, r *core.LookupReport, ok bool, errObj *core.Error) error {
	projection := historyProjection{
		Name: r.Name, Types: r.Types, Records: r.Records, ElapsedMs: r.ElapsedMs, TimeoutMs: r.TimeoutMs,
		Server: r.Server, System: r.System, RepeatSummary: r.RepeatSummary, Match: r.Match, CNAME: r.CNAME,
	}
	env := struct {
		Tool    string            `json:"tool"`
		Version string            `json:"version"`
		Command string            `json:"command"`
		OK      bool              `json:"ok"`
		Result  historyProjection `json:"result"`
		Error   *ErrorObject      `json:"error"`
	}{core.ToolName, core.Version, core.CommandName, ok, projection, errorFrom(errObj)}
	var header bytes.Buffer
	encoder := json.NewEncoder(&header)
	encoder.SetEscapeHTML(false)
	encoder.SetIndent("", "  ")
	if e := encoder.Encode(env); e != nil {
		return e
	}
	parts := bytes.SplitN(header.Bytes(), []byte(`"attempts": null`), 2)
	if len(parts) != 2 {
		return fmt.Errorf("历史JSON占位符缺失")
	}
	if _, e := w.Write(parts[0]); e != nil {
		return e
	}
	if _, e := io.WriteString(w, `"attempts": [`); e != nil {
		return e
	}
	count := 0
	if e := r.EachAttemptRun(func(a core.Attempt, copies int) error {
		var encoded bytes.Buffer
		encoder := json.NewEncoder(&encoded)
		encoder.SetEscapeHTML(false)
		encoder.SetIndent("      ", "  ")
		if e := encoder.Encode(a); e != nil {
			return e
		}
		raw := bytes.TrimSuffix(encoded.Bytes(), []byte("\n"))
		for i := 0; i < copies; i++ {
			separator := "\n"
			if count > 0 {
				separator = ",\n"
			}
			if _, e := io.WriteString(w, separator+"      "); e != nil {
				return e
			}
			if _, e := w.Write(raw); e != nil {
				return e
			}
			count++
		}
		return nil
	}); e != nil {
		return e
	}
	if count != r.AttemptCount() {
		return fmt.Errorf("历史JSON记录数量不完整")
	}
	if count > 0 {
		if _, e := io.WriteString(w, "\n    "); e != nil {
			return e
		}
	}
	if _, e := io.WriteString(w, "]"); e != nil {
		return e
	}
	_, e := w.Write(parts[1])
	return e
}

func WriteResult(w io.Writer, r *core.LookupReport, quiet bool) error {
	if r == nil {
		return nil
	}
	if !r.HistorySpilled() {
		if s := FormatResult(r, quiet); s != "" {
			_, e := fmt.Fprintln(w, s)
			return e
		}
		return nil
	}
	if quiet {
		if e := r.ValidateHistory(); e != nil {
			return &PreparationError{e}
		}
		_, e := fmt.Fprintln(w, FormatResult(r, true))
		return e
	}
	return stageAndPublish(w, r, func(w io.Writer) error {
		var b strings.Builder
		writeRepeatVerdict(&b, r)
		writeCNAMEChain(&b, r.CNAME, "")
		if _, e := io.WriteString(w, b.String()); e != nil {
			return e
		}
		index := 0
		if e := r.EachAttemptRun(func(a core.Attempt, copies int) error {
			b.Reset()
			writeAttemptRecords(&b, a)
			groups := b.String()
			for i := 0; i < copies; i++ {
				index++
				if _, e := fmt.Fprintf(w, "attempt %d: %s\n%s", index, a.Status, groups); e != nil {
					return e
				}
			}
			return nil
		}); e != nil {
			return e
		}
		b.Reset()
		writeRepeatSummary(&b, r)
		_, e := io.WriteString(w, b.String()+"\n")
		return e
	})
}
