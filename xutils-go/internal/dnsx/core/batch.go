package core

import (
	"bufio"
	"bytes"
	"errors"
	"fmt"
	"io"
	"strings"
	"unicode/utf8"
)

const utf8BOM = "\uFEFF"

// maxNameLine 是 stdin 批量单行上限。超过视为读取失败（io_error），避免无限缓冲。
const maxNameLine = 1024 * 1024

// ReadNames 从 r 读完全部主机名后再返回。
// 支持 LF/CRLF、仅开头的 UTF-8 BOM、无末换行。逐行 TrimSpace，跳过空行，保序保重复。
// 任一坏行或全空返回 invalid_input（坏行带首个物理行号），不返回已通过的前缀。
// 读取失败（含单行超过 1 MiB）返回 io_error。stdin 是 I/O。
func ReadNames(r io.Reader) ([]string, *Error) {
	var names []string
	err := ReadNamesTo(r, func(name string) error { names = append(names, name); return nil })
	if err != nil {
		return nil, err
	}
	return names, nil
}

// ReadNamesTo仅保存当前输入行；接收方决定将校验后的名字存入何处。
func ReadNamesTo(r io.Reader, emit func(string) error) *Error {
	if r == nil {
		r = bytes.NewReader(nil)
	}
	sc := bufio.NewScanner(r)
	buf := make([]byte, 0, 64*1024)
	sc.Buffer(buf, maxNameLine+len(utf8BOM)+2)

	count := 0
	first := true
	lineNo := 0
	for sc.Scan() {
		lineNo++
		line := sc.Text()
		if first {
			first = false
			line = strings.TrimPrefix(line, utf8BOM)
		}
		line = strings.TrimSuffix(line, "\r")
		if len(line) > maxNameLine {
			return &Error{Code: CodeIOError, Message: "读取 stdin 失败：单行超过 1 MiB"}
		}
		if !utf8.ValidString(line) {
			return lineInvalid(lineNo, "非法 UTF-8")
		}
		if strings.Contains(line, "\x00") {
			return lineInvalid(lineNo, "主机名含 NUL")
		}
		trimmed := strings.TrimSpace(line)
		if trimmed == "" {
			continue
		}
		if trimmed == "-" {
			return lineInvalid(lineNo, `清单内的 "-" 不是主机名`)
		}
		name, errObj := ParseName(trimmed)
		if errObj != nil {
			return &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("stdin 第 %d 行：%s", lineNo, errObj.Message),
			}
		}
		if err := emit(name); err != nil {
			return &Error{Code: CodeIOError, Message: "无法保存stdin清单：" + err.Error()}
		}
		count++
	}
	if err := sc.Err(); err != nil {
		if errors.Is(err, bufio.ErrTooLong) {
			return &Error{Code: CodeIOError, Message: "读取 stdin 失败：单行超过 1 MiB"}
		}
		return &Error{Code: CodeIOError, Message: fmt.Sprintf("读取 stdin 失败：%v", err)}
	}
	if count == 0 {
		return &Error{Code: CodeInvalidInput, Message: "stdin 没有有效主机名"}
	}
	return nil
}

func lineInvalid(lineNo int, msg string) *Error {
	return &Error{
		Code:    CodeInvalidInput,
		Message: fmt.Sprintf("stdin 第 %d 行：%s", lineNo, msg),
	}
}

// MergeQueryExit 按 124 > 1 > 4 > 0 取更严重的查询退出码。
// 中断与 I/O 不参与聚合，调用方应提前返回。
func MergeQueryExit(current, next int) int {
	if queryExitRank(next) > queryExitRank(current) {
		return next
	}
	return current
}

func queryExitRank(code int) int {
	switch code {
	case ExitTimeout:
		return 4
	case ExitNo:
		return 3
	case ExitNotFound:
		return 2
	case ExitOK:
		return 1
	default:
		return 0
	}
}
