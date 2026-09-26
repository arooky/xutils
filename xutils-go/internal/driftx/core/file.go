package core

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"strings"
	"unicode/utf8"
)

// WriteDocument 把快照文档写成 UTF-8 JSON 文件（覆盖已有普通文件）。这是 I/O。
func WriteDocument(path string, doc *Document) *Error {
	if err := CheckUserPath(path); err != nil {
		return err
	}
	if e := rejectDir(path); e != nil {
		return e
	}
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	if err := enc.Encode(doc); err != nil {
		return &Error{Code: CodeInvalidSnapshot, Message: fmt.Sprintf("无法序列化快照：%v", err)}
	}
	if err := os.WriteFile(path, buf.Bytes(), 0o644); err != nil {
		return mapFSError(path, err, true)
	}
	return nil
}

// ReadDocument 从磁盘读入快照文档并校验 schema。这是 I/O。
func ReadDocument(path string) (*Document, *Error) {
	if err := CheckUserPath(path); err != nil {
		return nil, err
	}
	if e := rejectDir(path); e != nil {
		return nil, e
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, mapFSError(path, err, false)
	}
	raw = bytes.TrimPrefix(raw, []byte{0xEF, 0xBB, 0xBF})
	if !utf8OK(raw) {
		return nil, invalidSnapshot(fmt.Sprintf("%s 不是合法 UTF-8", path))
	}
	dec := json.NewDecoder(bytes.NewReader(raw))
	var fields map[string]json.RawMessage
	if err := dec.Decode(&fields); err != nil {
		return nil, invalidSnapshot(fmt.Sprintf("%s 不是合法 JSON：%v", path, err))
	}
	if err := dec.Decode(&struct{}{}); err != io.EOF {
		return nil, invalidSnapshot(fmt.Sprintf("%s 不是合法 JSON", path))
	}
	if _, ok := fields["schema"]; !ok {
		return nil, invalidSnapshot("缺少 schema")
	}
	for _, key := range []string{"path", "tools", "env"} {
		if e := classifyCollection(key, fields); e != nil {
			return nil, e
		}
	}
	var doc Document
	if err := json.Unmarshal(raw, &doc); err != nil {
		var te *json.UnmarshalTypeError
		if errors.As(err, &te) {
			return nil, invalidSnapshot(fmt.Sprintf("%s 类型错误：%s", path, te.Field))
		}
		return nil, invalidSnapshot(fmt.Sprintf("%s 不是合法 JSON：%v", path, err))
	}
	if verr := validateDocument(&doc); verr != nil {
		return nil, verr
	}
	return &doc, nil
}

// classifyCollection 区分缺字段、null、非数组与合法空数组。不新增 schema 以外的必填项。
func classifyCollection(key string, fields map[string]json.RawMessage) *Error {
	raw, ok := fields[key]
	if !ok {
		return invalidSnapshot("缺少 " + key)
	}
	trim := bytes.TrimSpace(raw)
	if bytes.Equal(trim, []byte("null")) {
		return invalidSnapshot(key + " 为 null")
	}
	if len(trim) == 0 || trim[0] != '[' {
		return invalidSnapshot(key + " 类型错误")
	}
	return nil
}

func rejectDir(path string) *Error {
	fi, err := os.Stat(path)
	if err != nil {
		return nil
	}
	if fi.IsDir() {
		return notAFile(path)
	}
	return nil
}

func validateDocument(doc *Document) *Error {
	if doc.Schema != SnapshotSchema {
		return invalidSnapshot(fmt.Sprintf("不支持的 schema %q（需要 %s）", doc.Schema, SnapshotSchema))
	}
	return nil
}

func mapFSError(path string, err error, writing bool) *Error {
	if err == nil {
		return nil
	}
	if errors.Is(err, os.ErrNotExist) || errors.Is(err, fs.ErrNotExist) {
		return notFound(path)
	}
	if errors.Is(err, os.ErrPermission) || errors.Is(err, fs.ErrPermission) {
		return permission(path)
	}
	msg := err.Error()
	if strings.Contains(strings.ToLower(msg), "denied") || strings.Contains(strings.ToLower(msg), "permission") {
		return permission(path)
	}
	if writing && isNotExistMsg(msg) {
		return notFound(path)
	}
	code := CodeInvalidSnapshot
	if writing {
		code = CodeInvalidPath
	}
	return &Error{Code: code, Message: fmt.Sprintf("%s：%v", path, err)}
}

func isNotExistMsg(msg string) bool {
	m := strings.ToLower(msg)
	return strings.Contains(m, "does not exist") || strings.Contains(m, "cannot find") || strings.Contains(m, "no such file")
}

func utf8OK(b []byte) bool {
	return utf8.Valid(b)
}

func ExitCodeFor(e *Error) int {
	if e == nil {
		return ExitOK
	}
	switch e.Code {
	case CodeUsageError:
		return ExitUsage
	case CodeInvalidPath, CodeNotAFile, CodeInvalidSnapshot:
		return ExitInvalidInput
	case CodeNotFound:
		return ExitNotFound
	case CodePermissionDenied:
		return ExitPermission
	case CodeNotIdentical:
		return ExitDiffer
	default:
		return ExitInvalidInput
	}
}
