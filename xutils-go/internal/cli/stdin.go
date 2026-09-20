package cli

import (
	"bufio"
	"bytes"
	"io"
	"strings"
)

const utf8BOM = "\uFEFF"

// stdinDash 判定位置参数恰好是单独一个 "-"（文档 §2.3）。
func stdinDash(paths []string) bool {
	return len(paths) == 1 && paths[0] == "-"
}

// stdinMixed 判定 "-" 与其它位置路径同时出现（含 "-" 出现两次）。
func stdinMixed(paths []string) bool {
	if stdinDash(paths) {
		return false
	}
	for _, p := range paths {
		if p == "-" {
			return true
		}
	}
	return false
}

// readStdinPaths 从 r 按 UTF-8 逐行读路径：空行跳过，首行剥 BOM。
// 单行超过 1 MiB 或扫描失败返回 error（调用方映射 io_error）。stdin 是 I/O。
func readStdinPaths(r io.Reader) ([]string, error) {
	if r == nil {
		r = bytes.NewReader(nil)
	}
	sc := bufio.NewScanner(r)
	// 长路径（含 Windows >260）仍是一行；默认 64KiB 对极端路径不够。
	buf := make([]byte, 0, 64*1024)
	sc.Buffer(buf, 1024*1024)

	var paths []string
	first := true
	for sc.Scan() {
		line := sc.Text()
		if first {
			first = false
			line = strings.TrimPrefix(line, utf8BOM)
		}
		line = strings.TrimSuffix(line, "\r")
		if strings.TrimSpace(line) == "" {
			continue
		}
		paths = append(paths, line)
	}
	if err := sc.Err(); err != nil {
		return nil, err
	}
	return paths, nil
}
