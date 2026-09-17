package output

import "github.com/xutils/xutils-go/internal/exitx/core"

// Envelope 是 JSON 机器轨顶层包装（conventions §3.2、设计文档 §4.1）。
type Envelope struct {
	Tool    string              `json:"tool"`
	Version string              `json:"version"`
	Command string              `json:"command"`
	OK      bool                `json:"ok"`
	Result  *core.ExplainReport `json:"result"`
	Error   *ErrorObject        `json:"error"`
}

// ErrorObject 是 envelope.error。
type ErrorObject struct {
	Code    string `json:"code"`
	Message string `json:"message"`
}

func errorFrom(e *core.Error) *ErrorObject {
	if e == nil {
		return nil
	}
	return &ErrorObject{Code: e.Code, Message: e.Message}
}
