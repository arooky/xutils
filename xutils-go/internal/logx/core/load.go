package core

import (
	"fmt"
	"io"
	"os"
	"strings"
	"unicode/utf8"
)

const utf8BOM = "\ufeff"

// Load 读取一份日志文本。path 为 "-" 时从 stdin 读整份流。文件系统是 I/O。
func Load(path string, stdin io.Reader) (content, display string, errObj *Error) {
	display = path
	if strings.TrimSpace(path) == "" {
		return "", path, &Error{Code: CodeInvalidInput, Message: "路径为空"}
	}

	var raw []byte
	if path == "-" {
		if stdin == nil {
			stdin = os.Stdin
		}
		b, err := io.ReadAll(stdin)
		if err != nil {
			return "", display, &Error{Code: CodeIOError, Message: fmt.Sprintf("读取 stdin 失败：%v", err)}
		}
		raw = b
	} else {
		info, err := os.Stat(path)
		if err != nil {
			return "", display, classifyStat(path, err)
		}
		if info.IsDir() || !info.Mode().IsRegular() {
			return "", display, &Error{
				Code:    CodeNotAFile,
				Message: fmt.Sprintf("不是普通文件：'%s'", path),
			}
		}
		b, err := os.ReadFile(path)
		if err != nil {
			return "", display, classifyStat(path, err)
		}
		raw = b
	}

	if strings.IndexByte(string(raw), 0) >= 0 {
		return "", display, &Error{Code: CodeBinaryFile, Message: fmt.Sprintf("二进制文件（含 NUL）：'%s'", display)}
	}
	if !utf8.Valid(raw) {
		return "", display, &Error{Code: CodeInvalidEncoding, Message: fmt.Sprintf("非法 UTF-8：'%s'", display)}
	}

	content = strings.TrimPrefix(string(raw), utf8BOM)
	return content, display, nil
}

func classifyStat(path string, err error) *Error {
	if os.IsNotExist(err) {
		return &Error{Code: CodeNotFound, Message: fmt.Sprintf("路径不存在：'%s'", path)}
	}
	if os.IsPermission(err) {
		return &Error{Code: CodePermissionDenied, Message: fmt.Sprintf("权限不足：'%s'", path)}
	}
	return &Error{Code: CodeIOError, Message: fmt.Sprintf("读取失败：'%s'：%v", path, err)}
}

func exitFor(err *Error) int {
	if err == nil {
		return ExitOK
	}
	switch err.Code {
	case CodeUsageError:
		return ExitUsage
	case CodeInvalidInput, CodeInvalidEncoding, CodeBinaryFile, CodeNotAFile:
		return ExitInvalidInput
	case CodeNotFound:
		return ExitNotFound
	case CodePermissionDenied:
		return ExitPermission
	default:
		return ExitIOError
	}
}

// Scan 读盘、抽事件、过滤，组装 Outcome。
func Scan(path string, stdin io.Reader, filter Filter) Outcome {
	content, display, errObj := Load(path, stdin)
	if errObj != nil {
		return Outcome{ExitCode: exitFor(errObj), Err: errObj}
	}
	events := Extract(content)
	matched := Apply(events, filter)
	if matched == nil {
		matched = []Event{}
	}
	return Outcome{
		ExitCode: ExitOK,
		Report: &LogReport{
			Path:    display,
			Scanned: len(events),
			Matched: len(matched),
			Level:   filter.levelJSON(),
			Since:   filter.sinceJSON(),
			Until:   filter.untilJSON(),
			Events:  matched,
		},
	}
}
