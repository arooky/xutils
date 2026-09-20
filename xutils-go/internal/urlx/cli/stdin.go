package cli

import (
	"bufio"
	"bytes"
	"io"
	"strings"
)

const utf8BOM = "\uFEFF"

const maxStdinLine = 1024 * 1024

// stdinDash 判定位置参数恰好是单独一个 "-"（设计文档 §2.6）。
func stdinDash(rest []string) bool {
	return len(rest) == 1 && rest[0] == "-"
}

// stdinMixed 判定 "-" 与其它位置参数同时出现（含 "-" 出现两次）。
func stdinMixed(rest []string) bool {
	if stdinDash(rest) {
		return false
	}
	for _, p := range rest {
		if p == "-" {
			return true
		}
	}
	return false
}

// readStdinURLs 从 r 按 UTF-8 逐行读 URL 字面量：空行跳过，首行剥 BOM。
// 单行超过 1 MiB 或扫描失败返回 error（调用方映射 io_error）。stdin 是 I/O。
func readStdinURLs(r io.Reader) ([]string, error) {
	if r == nil {
		r = bytes.NewReader(nil)
	}
	sc := bufio.NewScanner(r)
	buf := make([]byte, 0, 64*1024)
	sc.Buffer(buf, maxStdinLine)

	var urls []string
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
		urls = append(urls, line)
	}
	if err := sc.Err(); err != nil {
		return nil, err
	}
	return urls, nil
}
