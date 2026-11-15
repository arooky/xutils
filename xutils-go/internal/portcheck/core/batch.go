package core

import (
	"bufio"
	"bytes"
	"errors"
	"fmt"
	"io"
	"strings"
	"unicode"
	"unicode/utf8"
)

const utf8BOM = "\uFEFF"

// maxTargetLine 是 stdin 批处理单行上限。超过视为读取失败（io_error），避免无限缓冲。
const maxTargetLine = 1024 * 1024

var errLineTooLong = &Error{Code: CodeIOError, Message: "读取 stdin 失败：单行超过 1 MiB"}

// ReadTargets 从 r 读完全部目标后再返回（设计文档 §2.5）。
// 支持 LF/CRLF、仅开头的 UTF-8 BOM、无末换行。逐行 TrimSpace，跳过空行，保序保重复。
// 任一坏行或全空返回 invalid_input（带首个坏行的物理行号），不返回已通过的前缀。
// 读取失败（含单行超过 1 MiB）返回 io_error。stdin 是 I/O。
func ReadTargets(r io.Reader) ([]Target, *Error) {
	if r == nil {
		r = bytes.NewReader(nil)
	}
	sc := bufio.NewScanner(r)
	sc.Buffer(make([]byte, 0, 64*1024), maxTargetLine+len(utf8BOM)+2)

	var targets []Target
	var firstError *Error
	lineNo := 0
	for sc.Scan() {
		lineNo++
		line := sc.Text()
		if lineNo == 1 {
			line = strings.TrimPrefix(line, utf8BOM)
		}
		if len(line) > maxTargetLine {
			return nil, errLineTooLong
		}
		if firstError != nil {
			continue
		}
		t, errObj := parseBatchLine(line)
		if errObj != nil {
			firstError = &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("stdin 第 %d 行：%s", lineNo, errObj.Message),
			}
			continue
		}
		if t != nil {
			targets = append(targets, *t)
		}
	}
	if err := sc.Err(); err != nil {
		if errors.Is(err, bufio.ErrTooLong) {
			return nil, errLineTooLong
		}
		return nil, &Error{Code: CodeIOError, Message: fmt.Sprintf("读取 stdin 失败：%v", err)}
	}
	if firstError != nil {
		return nil, firstError
	}
	if len(targets) == 0 {
		return nil, &Error{Code: CodeInvalidInput, Message: "stdin 没有有效目标（每行一个 host:port）"}
	}
	return targets, nil
}

// parseBatchLine 校验一行。空行返回 (nil, nil)。
// 在单参数 ParseHostPort 之上另拒绝：非法 UTF-8、NUL、行内 BOM、"-"、行内空白、通配字符、含 / 的主机。
func parseBatchLine(line string) (*Target, *Error) {
	if !utf8.ValidString(line) {
		return nil, &Error{Code: CodeInvalidInput, Message: "非法 UTF-8"}
	}
	if strings.Contains(line, "\x00") {
		return nil, &Error{Code: CodeInvalidInput, Message: "含 NUL"}
	}
	if strings.Contains(line, utf8BOM) {
		return nil, &Error{Code: CodeInvalidInput, Message: "含 BOM（只允许出现在输入开头）"}
	}
	trimmed := strings.TrimSpace(line)
	if trimmed == "" {
		return nil, nil
	}
	if trimmed == "-" {
		return nil, &Error{Code: CodeInvalidInput, Message: `清单内的 "-" 不是目标`}
	}
	if strings.IndexFunc(trimmed, unicode.IsSpace) >= 0 {
		return nil, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("行内含空白（每行只写一个 host:port，不支持 host port 写法或注释）：%s", trimmed)}
	}
	t, errObj := ParseHostPort(trimmed)
	if errObj != nil {
		return nil, errObj
	}
	if strings.Contains(t.Host, "#") {
		return nil, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("不支持注释：%s", trimmed)}
	}
	if strings.ContainsAny(t.Host, "*?") {
		return nil, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("不支持通配：%s", trimmed)}
	}
	if strings.Contains(t.Host, "/") {
		return nil, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("不支持网段 / CIDR：%s", trimmed)}
	}
	return &t, nil
}
