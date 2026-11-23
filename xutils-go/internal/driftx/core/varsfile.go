package core

import (
	"bytes"
	"fmt"
	"io"
	"os"
	"strings"
	"unicode/utf8"
)

const (
	MaxVarsFileBytes = 1 << 20
	MaxVarsFileLines = 4096
)

func ParseVarsFile(raw []byte) ([]string, *Error) {
	if len(raw) > MaxVarsFileBytes {
		return nil, &Error{Code: CodeInvalidPath, Message: "vars-file 超过 1 MiB"}
	}
	raw = bytes.TrimPrefix(raw, []byte{0xEF, 0xBB, 0xBF})
	if !utf8.Valid(raw) {
		return nil, &Error{Code: CodeInvalidPath, Message: "vars-file 不是合法 UTF-8"}
	}
	if bytes.Contains(raw, []byte{0xEF, 0xBB, 0xBF}) {
		return nil, &Error{Code: CodeInvalidPath, Message: "vars-file BOM 只能位于文件开头"}
	}
	text := strings.ReplaceAll(string(raw), "\r\n", "\n")
	text = strings.ReplaceAll(text, "\r", "\n")
	var names []string
	for i, line := range strings.Split(text, "\n") {
		name := strings.TrimSpace(line)
		if name == "" || strings.HasPrefix(name, "#") {
			continue
		}
		if !validVarName(name) || strings.EqualFold(name, "PATH") {
			return nil, &Error{Code: CodeInvalidPath, Message: fmt.Sprintf("vars-file 第 %d 行不是有效变量名（PATH 使用独立 scope）", i+1)}
		}
		if len(names) == MaxVarsFileLines {
			return nil, &Error{Code: CodeInvalidPath, Message: "vars-file 超过 4096 个有效行"}
		}
		names = append(names, name)
	}
	return names, nil
}

func validVarName(name string) bool {
	for i := 0; i < len(name); i++ {
		c := name[i]
		if c == '_' || c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || i > 0 && c >= '0' && c <= '9' {
			continue
		}
		return false
	}
	return name != ""
}

func ReadVarsFile(path string) ([]string, *Error) {
	if e := CheckUserPath(path); e != nil {
		return nil, e
	}
	if e := rejectDir(path); e != nil {
		return nil, e
	}
	f, err := openRegularFile(path, os.O_RDONLY)
	if err != nil {
		return nil, mapFSError(path, err, false)
	}
	raw, err := io.ReadAll(io.LimitReader(f, MaxVarsFileBytes+1))
	closeErr := f.Close()
	if err != nil {
		return nil, mapFSError(path, err, false)
	}
	if closeErr != nil {
		return nil, mapFSError(path, closeErr, false)
	}
	return ParseVarsFile(raw)
}
