package core

import (
	"fmt"
	"net/url"
	"strings"
)

// Encode 对整段载荷做百分号编码（url.PathEscape）。空字符串为 invalid_input。
func Encode(raw string) Outcome {
	out := Outcome{Command: CommandEncode}
	if raw == "" {
		out.ExitCode = ExitInvalidInput
		out.Err = &Error{Code: CodeInvalidInput, Message: "编码载荷为空"}
		return out
	}
	out.ExitCode = ExitOK
	out.Codec = &CodecReport{Input: raw, Output: url.PathEscape(raw)}
	return out
}

// Decode 对整段载荷做百分号解码（url.PathUnescape）。+ 不当空格；非法百分号或 NUL 为 invalid_input。
func Decode(raw string) Outcome {
	out := Outcome{Command: CommandDecode}
	if raw == "" {
		out.ExitCode = ExitInvalidInput
		out.Err = &Error{Code: CodeInvalidInput, Message: "解码载荷为空"}
		return out
	}
	decoded, err := url.PathUnescape(raw)
	if err != nil {
		out.ExitCode = ExitInvalidInput
		out.Err = &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s: 非法百分号编码", RedactPassword(raw)),
		}
		return out
	}
	if strings.IndexByte(decoded, 0) >= 0 {
		out.ExitCode = ExitInvalidInput
		out.Err = &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s: 解码结果含 NUL", RedactPassword(raw)),
		}
		return out
	}
	out.ExitCode = ExitOK
	out.Codec = &CodecReport{Input: raw, Output: decoded}
	return out
}
