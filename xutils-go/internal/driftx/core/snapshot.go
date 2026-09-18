package core

import (
	"fmt"
	"strings"
	"time"
)

// Capture 读取探针所见的一小撮环境，产出快照文档。LookPath / 环境块 / 时钟都是 I/O。
func Capture(p Probe) *Document {
	return CaptureWithScope(p, AllScope())
}

// CaptureWithScope 按 --scope 采集；未选中类为空数组且跳过对应 I/O。
func CaptureWithScope(p Probe, scope Scope) *Document {
	if p.LookupEnv == nil || p.LookPath == nil || p.Now == nil || p.Hostname == nil {
		panic("driftx: Probe 字段不能为 nil")
	}
	sep := p.PathListSep
	if sep == 0 {
		if osIsWindows(p.GOOS) {
			sep = ';'
		} else {
			sep = ':'
		}
	}
	now := p.Now().UTC()
	doc := &Document{
		Schema:     SnapshotSchema,
		CapturedAt: now.Format(time.RFC3339),
		OS:         p.GOOS,
		Arch:       p.GOARCH,
		Hostname:   p.Hostname(),
		PathSep:    string(sep),
		Path:       []string{},
		Tools:      []ToolEntry{},
		Env:        []EnvEntry{},
	}
	if scope.Path {
		raw, _ := p.LookupEnv("PATH")
		doc.Path = SplitPathList(raw, sep)
	}
	if scope.Tools {
		doc.Tools = make([]ToolEntry, 0, len(ToolCatalog))
		for _, name := range ToolCatalog {
			resolved, err := p.LookPath(name)
			if err != nil || strings.TrimSpace(resolved) == "" {
				doc.Tools = append(doc.Tools, ToolEntry{Name: name, Found: false, Path: nil})
				continue
			}
			path := resolved
			doc.Tools = append(doc.Tools, ToolEntry{Name: name, Found: true, Path: &path})
		}
	}
	if scope.Env {
		doc.Env = make([]EnvEntry, 0, len(EnvCatalog))
		for _, name := range EnvCatalog {
			val, ok := p.LookupEnv(name)
			if !ok {
				doc.Env = append(doc.Env, EnvEntry{Name: name, Set: false, Value: nil})
				continue
			}
			v := val
			doc.Env = append(doc.Env, EnvEntry{Name: name, Set: true, Value: &v})
		}
	}
	return doc
}

// CheckUserPath 校验位置参数给出的快照路径（尚未碰磁盘）。
func CheckUserPath(raw string) *Error {
	p := strings.TrimSpace(raw)
	if p == "" || p == "-" {
		return &Error{Code: CodeInvalidPath, Message: "路径无效（空路径或 '-' 不是本版的 stdin）"}
	}
	if strings.ContainsRune(p, 0) {
		return &Error{Code: CodeInvalidPath, Message: "路径含 NUL"}
	}
	return nil
}

func invalidSnapshot(msg string) *Error {
	return &Error{Code: CodeInvalidSnapshot, Message: msg}
}

func notFound(path string) *Error {
	return &Error{Code: CodeNotFound, Message: fmt.Sprintf("找不到 %s", path)}
}

func permission(path string) *Error {
	return &Error{Code: CodePermissionDenied, Message: fmt.Sprintf("无权访问 %s", path)}
}

func notAFile(path string) *Error {
	return &Error{Code: CodeNotAFile, Message: fmt.Sprintf("%s 不是普通文件", path)}
}
