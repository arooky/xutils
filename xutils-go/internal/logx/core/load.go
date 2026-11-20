package core

import (
	"fmt"
	"io"
	"os"
	"sort"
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

func ExitFor(err *Error) int {
	return exitFor(err)
}

func exitFor(err *Error) int {
	if err == nil {
		return ExitOK
	}
	switch err.Code {
	case CodeUsageError:
		return ExitUsage
	case CodeInvalidRecord, CodeInvalidInput, CodeInvalidEncoding, CodeBinaryFile, CodeNotAFile:
		return ExitInvalidInput
	case CodeNotFound:
		return ExitNotFound
	case CodePermissionDenied:
		return ExitPermission
	default:
		return ExitIOError
	}
}

// Scan 读盘、抽事件、过滤，组装 Outcome。paths 为用户 argv；目录先 Expand。
// 展开后 N=1 保持文件序，N≥2 按时间戳合并。
func Scan(paths []string, stdin io.Reader, filter Filter) Outcome {
	return ScanExclude(paths, stdin, filter, nil)
}

// ScanExclude 与 Scan 相同，并应用 --exclude。不启用上下文。
func ScanExclude(paths []string, stdin io.Reader, filter Filter, exclude []string) Outcome {
	return ScanWithContext(paths, stdin, filter, exclude, Context{})
}

// ScanWithContext 在每个文件 Extract 之后、多文件 sortMatched 之前做上下文选择。
// follow 不走这里。ctx 为零值时与 ScanExclude 的事件集合相同，且不写 role。
func ScanWithContext(paths []string, stdin io.Reader, filter Filter, exclude []string, ctx Context) Outcome {
	if len(paths) == 0 {
		return Outcome{
			ExitCode: ExitUsage,
			Err:      &Error{Code: CodeUsageError, Message: "需要 <file>"},
		}
	}
	files, errObj := Expand(paths, exclude)
	if errObj != nil {
		return Outcome{ExitCode: exitFor(errObj), Err: errObj}
	}
	return ScanFiles(paths, files, stdin, filter, exclude, ctx, Input{})
}

func ScanFiles(userPaths, files []string, stdin io.Reader, filter Filter, exclude []string, ctx Context, input Input) Outcome {
	if len(files) == 0 {
		return Outcome{
			ExitCode: ExitOK,
			Report:   emptyReport(userPaths, filter, exclude, ctx),
		}
	}
	scanned := 0
	direct := 0
	chosen := []Event{}
	for i, path := range files {
		content, display, errObj := Load(path, stdin)
		if errObj != nil {
			return Outcome{ExitCode: exitFor(errObj), Err: errObj}
		}
		events, errObj := input.extractLoaded(content)
		if errObj != nil {
			return Outcome{ExitCode: exitFor(errObj), Err: errObj}
		}
		for j := range events {
			events[j].Path = display
			events[j].FileIndex = i
		}
		scanned += len(events)
		// 窗口只覆盖这一次读取的事件，不跨文件、不跨重复 argv。
		part, n := SelectContext(events, filter, ctx)
		direct += n
		chosen = append(chosen, part...)
	}
	if len(files) > 1 {
		sortMatched(chosen)
	}
	rep := &LogReport{
		Path:    userPaths[0],
		Paths:   append([]string(nil), userPaths...),
		Scanned: scanned,
		Matched: direct,
		Exclude: excludeOrNil(exclude),
		Events:  chosen,
	}
	filter.Stamp(rep)
	ctx.Stamp(rep)
	return Outcome{
		ExitCode: ExitOK,
		Report:   rep,
	}
}

func emptyReport(userPaths []string, filter Filter, exclude []string, ctx Context) *LogReport {
	path := ""
	if len(userPaths) > 0 {
		path = userPaths[0]
	}
	rep := &LogReport{
		Path:    path,
		Paths:   append([]string(nil), userPaths...),
		Scanned: 0,
		Matched: 0,
		Exclude: excludeOrNil(exclude),
		Events:  []Event{},
	}
	filter.Stamp(rep)
	ctx.Stamp(rep)
	return rep
}

func sortMatched(matched []Event) {
	sort.SliceStable(matched, func(i, j int) bool {
		a, b := matched[i], matched[j]
		if a.HasTime != b.HasTime {
			return a.HasTime
		}
		if a.HasTime && b.HasTime && !a.Instant.Equal(b.Instant) {
			return a.Instant.Before(b.Instant)
		}
		if a.FileIndex != b.FileIndex {
			return a.FileIndex < b.FileIndex
		}
		return a.Line < b.Line
	})
}
