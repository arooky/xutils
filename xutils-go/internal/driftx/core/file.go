package core

import (
	"bytes"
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
	if err := writeSnapshotBytes(path, buf.Bytes()); err != nil {
		if errors.Is(err, errNotRegularFile) {
			return notAFile(path)
		}
		return mapFSError(path, err, true)
	}
	return nil
}

// syncSnapshot 在关闭临时文件前刷盘。测试可替换以模拟 Sync 失败。
var syncSnapshot = func(f *os.File) error { return f.Sync() }

// replaceSnapshot 把已关闭的临时文件换成已解析的实际目标。失败时不得删除目标再重试。
var replaceSnapshot = replaceSnapshotFile

// maxSnapshotSymlinks 是文件链接链的跟随上限。成环或超过上限则失败，不改链上节点。
const maxSnapshotSymlinks = 40

// snapshotCreateMode 是新快照文件的约定创建权限（仍受 umask 影响）。
const snapshotCreateMode fs.FileMode = 0o644

// snapshotDest 是原子替换的实际目标。path 为最终普通文件或目录；新建文件时即请求路径。
type snapshotDest struct {
	path     string
	mode     fs.FileMode
	existing bool
	isDir    bool
}

// writeSnapshotBytes 先在实际目标同目录写完临时文件，再原子替换该目标。
// 文件符号链接（含相对链接与链接链）跟随到最终普通文件，链接本身不替换。
// 替换前失败或替换失败都保留目标原字节，并删除本次临时文件。禁止先删除旧目标再重试。
func writeSnapshotBytes(path string, data []byte) error {
	dest, err := resolveSnapshotDest(path)
	if err != nil {
		return err
	}
	if dest.isDir {
		return fmt.Errorf("%s：是目录", dest.path)
	}
	if err := ensureWritableFile(dest.path); err != nil {
		return err
	}
	f, err := createSnapshotTemp(filepath.Dir(dest.path), dest.mode, dest.existing, dest.path)
	if err != nil {
		return err
	}
	tmp := f.Name()
	if err := writeSyncClose(f, data); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	if err := replaceSnapshot(tmp, dest.path); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	return nil
}

// resolveSnapshotDest 解析应被原子替换的路径。
// 请求路径不存在：按新文件处理，模式 0644。
// 相对链接相对于链接所在目录的物理路径解析，不相对于进程工作目录。
// 断链返回不存在错误，不把链接当成新文件。目录（含指向目录的链接）标为 isDir。
func resolveSnapshotDest(path string) (snapshotDest, error) {
	cur := path
	seen := make(map[string]struct{})
	for hop := 0; hop <= maxSnapshotSymlinks; hop++ {
		fi, err := lstatPath(cur)
		if err != nil {
			if errors.Is(err, os.ErrNotExist) && hop == 0 {
				return snapshotDest{path: path, mode: snapshotCreateMode}, nil
			}
			return snapshotDest{}, err
		}
		if fi.Mode()&os.ModeSymlink == 0 {
			mode := snapshotCreateMode
			if !fi.IsDir() {
				mode = fi.Mode().Perm()
			}
			return snapshotDest{path: cur, mode: mode, existing: true, isDir: fi.IsDir()}, nil
		}
		if hop == maxSnapshotSymlinks {
			return snapshotDest{}, fmt.Errorf("符号链接层级过多")
		}
		key, err := symlinkVisitKey(cur)
		if err != nil {
			return snapshotDest{}, err
		}
		if _, ok := seen[key]; ok {
			return snapshotDest{}, fmt.Errorf("符号链接环")
		}
		seen[key] = struct{}{}
		next, err := followSymlink(cur)
		if err != nil {
			return snapshotDest{}, err
		}
		cur = next
	}
	return snapshotDest{}, fmt.Errorf("符号链接层级过多")
}

func symlinkVisitKey(path string) (string, error) {
	abs, err := filepath.Abs(path)
	if err != nil {
		return "", err
	}
	return filepath.Clean(abs), nil
}

// followSymlink 读取链接文本，按内核顺序解析：先展开中间符号链接，再处理 ..。
// 不用 filepath.Join/Clean 先按字面消掉 ..。目录部分交给 EvalSymlinks；
// 最终文件名在解析后再接上，因此目标文件尚不存在时目录仍然正确。
func followSymlink(link string) (string, error) {
	target, err := os.Readlink(link)
	if err != nil {
		return "", err
	}
	dirPart, file := splitRawLinkTarget(target)
	var dirToEval string
	if filepath.IsAbs(target) {
		dirToEval = dirPart
	} else {
		parent, err := filepath.EvalSymlinks(filepath.Dir(link))
		if err != nil {
			return "", err
		}
		if dirPart == "" {
			if file == "" {
				return parent, nil
			}
			return parent + string(os.PathSeparator) + file, nil
		}
		dirToEval = parent + string(os.PathSeparator) + dirPart
	}
	if dirToEval == "" {
		return file, nil
	}
	resolvedDir, err := filepath.EvalSymlinks(dirToEval)
	if err != nil {
		return "", err
	}
	if file == "" {
		return resolvedDir, nil
	}
	return resolvedDir + string(os.PathSeparator) + file, nil
}

// splitRawLinkTarget 只按最后一个分隔符切开，不 Clean。
// 最后一段是 . 或 .. 时整段留给目录解析，避免把 .. 当成文件名。
func splitRawLinkTarget(target string) (dirPart, file string) {
	i := strings.LastIndexAny(target, `/\`)
	var last string
	if i < 0 {
		last = target
	} else {
		last = target[i+1:]
	}
	if last == "" || last == "." || last == ".." {
		return target, ""
	}
	if i < 0 {
		return "", last
	}
	if i == 0 {
		return target[:1], last
	}
	dirPart = target[:i]
	if vol := filepath.VolumeName(dirPart); vol != "" && vol == dirPart {
		return target[:i+1], last
	}
	return dirPart, last
}

// errNotRegularFile 表示目标已存在但不是普通文件。不得打开它，调用方映射为 not_a_file。
var errNotRegularFile = errors.New("不是普通文件")

// statPath / lstatPath 默认就是 os.Stat / os.Lstat。
// 测试可替换它们，注入普通用户无法创建的字符设备元数据；生产路径不替换。
var statPath = os.Stat
var lstatPath = os.Lstat

// ensureWritableFile 在替换前确认已解析的普通文件可写，避免只读文件被换掉。
// 路径不存在则交给创建临时文件。目录由调用方先行拒绝，此处不再删除。
// 已存在的非普通文件（含指向 FIFO 的链接）在任何 OpenFile 之前拒绝，避免在 FIFO 上阻塞。
func ensureWritableFile(path string) error {
	fi, err := lstatPath(path)
	if err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return nil
		}
		return err
	}
	if fi.IsDir() {
		return nil
	}
	followed := fi
	if fi.Mode()&os.ModeSymlink != 0 || !fi.Mode().IsRegular() {
		followed, err = statPath(path)
		if err != nil {
			return err
		}
		if followed.IsDir() {
			return nil
		}
	}
	if !followed.Mode().IsRegular() {
		return errNotRegularFile
	}
	f, err := openRegularFile(path, os.O_WRONLY)
	if err != nil {
		return err
	}
	return f.Close()
}

// createSnapshotTemp 以 mode 独占创建临时文件。
// restoreMode 为真时，在写入任何字节之前 chmod 到 mode，避免 umask 或默认 0644 放宽既有目标。
func createSnapshotTemp(dir string, mode fs.FileMode, restoreMode bool, dest string) (*os.File, error) {
	var last error
	for i := 0; i < 32; i++ {
		var rnd [8]byte
		if _, err := rand.Read(rnd[:]); err != nil {
			return nil, err
		}
		name := filepath.Join(dir, ".driftx-"+hex.EncodeToString(rnd[:])+".tmp")
		f, err := createSnapshotFile(name, mode, restoreMode, dest)
		if err == nil {
			if restoreMode {
				if cerr := f.Chmod(mode); cerr != nil {
					_ = f.Close()
					_ = os.Remove(name)
					return nil, cerr
				}
			}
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
	case CodeInvalidPath, CodeNotAFile, CodeInvalidSnapshot, CodeInvalidRequirements:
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
