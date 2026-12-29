package core

import (
	"bytes"
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"unicode/utf8"
)

// WriteDocument 把快照文档写成 UTF-8 JSON 文件（只新建）。这是 I/O。
func WriteDocument(path string, doc *Document) *Error {
	return WriteDocumentContext(context.Background(), path, doc)
}

// WriteDocumentContext 在写临时文件之前和发布快照之前检查调用方的取消请求。
func WriteDocumentContext(ctx context.Context, path string, doc *Document) *Error {
	if err := CheckUserPath(path); err != nil {
		return err
	}
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetEscapeHTML(false)
	enc.SetIndent("", "  ")
	if err := enc.Encode(doc); err != nil {
		return &Error{Code: CodeInvalidSnapshot, Message: fmt.Sprintf("无法序列化快照：%v", err)}
	}
	if err := writeSnapshotBytesContext(ctx, path, buf.Bytes()); err != nil {
		return mapFSError(path, err, true)
	}
	return nil
}

// syncSnapshot 在关闭临时文件前刷盘。测试可替换以模拟 Sync 失败。
var syncSnapshot = func(f *os.File) error { return f.Sync() }

// CheckSnapshotDestination 检查目标名是否可用。仅目录组件允许跟随链接。
func CheckSnapshotDestination(path string) *Error {
	if e := CheckUserPath(path); e != nil {
		return e
	}
	return mapFSError(path, checkSnapshotName(path), true)
}

var errSnapshotConflict = errors.New("快照目标已存在")
var errSnapshotCleanup = errors.New("快照已保存，未能清理临时文件")
var errNotRegularFile = errors.New("不是普通文件")

// 测试可注入设备类型，或在查询后替换路径指向的条目。
var statPath = os.Stat
var lstatPath = os.Lstat

func checkSnapshotName(path string) error {
	fi, err := lstatPath(path)
	if errors.Is(err, fs.ErrNotExist) {
		return nil
	}
	if err != nil {
		return err
	}
	if fi.Mode().IsRegular() || fi.Mode()&os.ModeSymlink != 0 {
		return errSnapshotConflict
	}
	return errNotRegularFile
}

func writeSnapshotBytesContext(ctx context.Context, path string, data []byte) error {
	if ctx != nil && ctx.Err() != nil {
		return ctx.Err()
	}
	if err := checkSnapshotName(path); err != nil {
		return err
	}
	f, err := createSnapshotTemp(path)
	if err != nil {
		return err
	}
	tmp := f.Name()
	// 只清理本次尚未发布的临时文件，发布成功后该名字可能被其他进程复用。
	if err = writeSyncClose(f, data); err == nil && ctx != nil {
		err = ctx.Err()
	}
	if err == nil {
		// 预检无法预留名字，发布必须在同一次系统调用内拒绝覆盖。
		err = publishSnapshot(tmp, path)
		if err == nil || errors.Is(err, errSnapshotCleanup) {
			// 发布已完成，不能再次尝试删除可能已被复用的临时名。
			return err
		}
		if errors.Is(err, fs.ErrExist) {
			err = errSnapshotConflict
		}
	}
	_ = os.Remove(tmp)
	return err
}

// linkSnapshot 只新增目录项。目标已存在（包括断链）时，调用方仍负责清理未发布的草稿。
func linkSnapshot(tmp, dest string) error {
	if err := os.Link(tmp, dest); err != nil {
		return err
	}
	if err := os.Remove(tmp); err != nil {
		return fmt.Errorf("%w %s", errSnapshotCleanup, tmp)
	}
	return nil
}

func createSnapshotTemp(dest string) (*os.File, error) {
	// Dir 和 Join 都会提前消去 ..，导致临时文件与实际目标分处两个目录。
	dir, _ := filepath.Split(dest)
	var last error
	for i := 0; i < 32; i++ {
		var rnd [8]byte
		if _, err := rand.Read(rnd[:]); err != nil {
			return nil, err
		}
		name := dir + ".driftx-" + hex.EncodeToString(rnd[:]) + ".tmp"
		f, err := os.OpenFile(name, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o644)
		if err == nil {
			return f, nil
		}
		if errors.Is(err, fs.ErrExist) {
			last = err
			continue
		}
		return nil, err
	}
	if last == nil {
		last = fs.ErrExist
	}
	return nil, last
}

func writeSyncClose(f *os.File, data []byte) (err error) {
	defer func() {
		if cerr := f.Close(); err == nil {
			err = cerr
		}
	}()
	if _, err = f.Write(data); err != nil {
		return err
	}
	return syncSnapshot(f)
}

// ReadDocument 从磁盘读入快照文档并校验 schema。这是 I/O。
func ReadDocument(path string) (*Document, *Error) {
	if err := CheckUserPath(path); err != nil {
		return nil, err
	}
	if e := rejectDir(path); e != nil {
		return nil, e
	}
	raw, err := readRegularFile(path)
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
		return nil, invalidSnapshot("快照不是合法 JSON")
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
	var schema string
	if json.Unmarshal(fields["schema"], &schema) != nil {
		return nil, invalidSnapshot("schema 类型错误")
	}
	if e := checkMembers(raw, schema == StateSchema); e != nil {
		return nil, e
	}
	var doc Document
	if err := json.Unmarshal(raw, &doc); err != nil {
		var te *json.UnmarshalTypeError
		if errors.As(err, &te) {
			return nil, invalidSnapshot(fmt.Sprintf("%s 类型错误：%s", path, te.Field))
		}
		return nil, invalidSnapshot("快照不是合法 JSON")
	}
	if doc.Schema == StateSchema {
		if verr := validateStateDocument(&doc, fields); verr != nil {
			return nil, verr
		}
		return &doc, nil
	}
	if fields["native_path"] != nil || fields["env_states"] != nil || fields["capture_scope"] != nil || doc.EnvStates != nil || doc.CaptureScope != nil {
		return nil, invalidSnapshot("变量状态记录需要 v2 快照")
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

// rejectDir 在打开前拒绝目录与其他非普通文件。os.Stat 跟随链接。
// Stat 失败则交给后续打开与 mapFSError，权限映射不变。
func rejectDir(path string) *Error {
	fi, err := statPath(path)
	if err != nil {
		return nil
	}
	if !fi.Mode().IsRegular() {
		return notAFile(path)
	}
	return nil
}

func validateDocument(doc *Document) *Error {
	if doc.Schema != SnapshotSchema {
		return invalidSnapshot("不支持的 schema，须为 driftx.snapshot.v1 或 driftx.snapshot.v2")
	}
	return nil
}

func mapFSError(path string, err error, writing bool) *Error {
	if err == nil {
		return nil
	}
	if errors.Is(err, errSnapshotCleanup) {
		return &Error{Code: CodeInvalidPath, Message: err.Error()}
	}
	if errors.Is(err, errSnapshotConflict) {
		return &Error{Code: CodeSnapshotConflict, Message: fmt.Sprintf("%s 已存在文件或链接，请换用新文件名", path)}
	}
	if errors.Is(err, errNotRegularFile) {
		return notAFile(path)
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
	case CodeInvalidPath, CodeSnapshotConflict, CodeNotAFile, CodeInvalidSnapshot, CodeInvalidRequirements:
		return ExitInvalidInput
	case CodeNotFound:
		return ExitNotFound
	case CodePermissionDenied:
		return ExitPermission
	case CodeNotIdentical, CodeRequirementsNotMet:
		return ExitDiffer
	default:
		return ExitInvalidInput
	}
}
