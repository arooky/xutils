package core

import "strings"

// SplitPathList 按 sep 硬拆 PATH；空段跳过。sep 为 0 时按 ';'。
func SplitPathList(raw string, sep rune) []string {
	if sep == 0 {
		sep = ';'
	}
	if raw == "" {
		return []string{}
	}
	parts := strings.Split(raw, string(sep))
	out := make([]string, 0, len(parts))
	for _, p := range parts {
		p = strings.TrimSpace(p)
		if p == "" {
			continue
		}
		out = append(out, p)
	}
	return out
}

// NormalizePathEntry 供 PATH / 工具路径比较。windows=true 时忽略大小写并把 / 与 \ 视为相同。
// 去掉尾部分隔符，但保留 "C:" 与 "C:\" 的区别（设计文档 §5）。
func NormalizePathEntry(p string, windows bool) string {
	return normalizePathEntry(p, windows, false)
}

func normalizePathEntry(p string, windows, native bool) string {
	if !native {
		p = strings.TrimSpace(p)
	}
	if windows {
		p = strings.ReplaceAll(p, "/", "\\")
		p = trimWinTrailing(p)
		return strings.ToLower(p)
	}
	p = trimUnixTrailing(p)
	return p
}

func trimWinTrailing(p string) string {
	for {
		if p == "" {
			return p
		}
		if isWinDriveOnly(p) || isWinDriveRoot(p) {
			return p
		}
		if strings.HasSuffix(p, "\\") {
			p = p[:len(p)-1]
			continue
		}
		return p
	}
}

func trimUnixTrailing(p string) string {
	for len(p) > 1 && strings.HasSuffix(p, "/") {
		p = p[:len(p)-1]
	}
	return p
}

func isWinDriveOnly(p string) bool {
	return len(p) == 2 && p[1] == ':'
}

func isWinDriveRoot(p string) bool {
	return len(p) == 3 && p[1] == ':' && p[2] == '\\'
}

func osIsWindows(goos string) bool {
	return goos == "windows"
}
