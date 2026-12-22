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

// 预检按行、总字节和非空行数限制内存占用，任一超限都按 io_error 返回。
const (
	maxTargetLine   = 1 << 20
	maxBatchBytes   = 16 << 20 // 原始字节，含开头 BOM、空行和换行符。
	maxBatchTargets = 65536    // 非空行计数，重复项各占一项。
)

var errLineTooLong = &Error{Code: CodeIOError, Message: "读取 stdin 失败：单行超过 1 MiB"}

// ReadTargets 从 r 读完全部目标后再返回（设计文档 §2.5）。
// 支持 LF/CRLF、仅开头的 UTF-8 BOM、无末换行。逐行 TrimSpace，跳过空行，保序保重复。
// 任一坏行或全空返回 invalid_input（带首个坏行的物理行号），不返回已通过的前缀。
// 读取失败（含单行、总字节或条目超限）返回 io_error。stdin 是 I/O。
func ReadTargets(r io.Reader) ([]Target, *Error) {
	if r == nil {
		r = bytes.NewReader(nil)
	}
	// 多读一个字节，区分刚好读到上限与超限，避免把截断前缀视为完整清单。
	limited := &io.LimitedReader{R: r, N: maxBatchBytes + 1}
	sc := bufio.NewScanner(limited)
	sc.Buffer(make([]byte, 0, 64*1024), maxTargetLine+len(utf8BOM)+2)

	var targets []Target
	var firstError *Error
	lineNo, entries := 0, 0
	for sc.Scan() {
		if limited.N == 0 {
			return nil, &Error{Code: CodeIOError, Message: "读取 stdin 失败：总输入超过 16 MiB"}
		}
		lineNo++
		line := sc.Text()
		if lineNo == 1 {
			line = strings.TrimPrefix(line, utf8BOM)
		}
		if len(line) > maxTargetLine {
			return nil, errLineTooLong
		}
		line = strings.TrimSpace(line)
		if line == "" {
			continue
		}
		entries++
		if entries > maxBatchTargets {
			return nil, &Error{Code: CodeIOError, Message: "读取 stdin 失败：非空行超过 65536 项"}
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
		targets = append(targets, t)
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

// parseBatchLine 校验已去除两端空白的非空行。
// 在单参数 ParseHostPort 之上另拒绝非法 UTF-8、NUL、行内 BOM、"-" 和行内空白。
func parseBatchLine(line string) (Target, *Error) {
	if !utf8.ValidString(line) {
		return Target{}, &Error{Code: CodeInvalidInput, Message: "非法 UTF-8"}
	}
	if strings.Contains(line, "\x00") {
		return Target{}, &Error{Code: CodeInvalidInput, Message: "含 NUL"}
	}
	if strings.Contains(line, utf8BOM) {
		return Target{}, &Error{Code: CodeInvalidInput, Message: "含 BOM（只允许出现在输入开头）"}
	}
	if line == "-" {
		return Target{}, &Error{Code: CodeInvalidInput, Message: `清单内的 "-" 不是目标`}
	}
	if strings.IndexFunc(line, unicode.IsSpace) >= 0 {
		return Target{}, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("行内含空白（每行只写一个 host:port，不支持 host port 写法或注释）：%s", line)}
	}
	return ParseHostPort(line)
}
