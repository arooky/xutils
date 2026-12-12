package cli

import (
	"bufio"
	"bytes"
	"fmt"
	"io"
	"strings"
)

// maxStdinRecord 是单条 stdin 记录的字节上限（行协议与 NUL 协议相同）。
// 超过则 io_error，避免无界读入。1 MiB 覆盖 Windows 长路径，仍挡住异常流。
const maxStdinRecord = 1024 * 1024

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

// readStdinPaths 从 r 读路径。read0 为 false 时按 UTF-8 逐行（空行跳过，首行剥 BOM）；
// 为 true 时按 NUL 切分（记录内容原样，对齐 pathx §2.6）。
// 单条超过 1 MiB 或读取失败返回 error（调用方映射 io_error）。stdin 是 I/O。
func readStdinPaths(r io.Reader, read0 bool) ([]string, error) {
	if read0 {
		return readStdinNUL(r)
	}
	return readStdinLines(r)
}

// readStdinLines 是 v0.5 行协议：空行跳过，首行剥 BOM，去掉可选的行尾 CR。
func readStdinLines(r io.Reader) ([]string, error) {
	if r == nil {
		r = bytes.NewReader(nil)
	}
	sc := bufio.NewScanner(r)
	// 长路径（含 Windows >260）仍是一行；默认 64KiB 对极端路径不够。
	buf := make([]byte, 0, 64*1024)
	// ScanLines 去掉 LF 或 CRLF，另为首行 BOM 留空间。实际限额独立按路径字节检查。
	sc.Buffer(buf, maxStdinRecord+len(utf8BOM)+2)

	var paths []string
	first := true
	for sc.Scan() {
		line := sc.Text()
		if first {
			first = false
			line = strings.TrimPrefix(line, utf8BOM)
		}
		if len(line) > maxStdinRecord {
			return nil, fmt.Errorf("stdin 记录超过 %d 字节", maxStdinRecord)
		}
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

// readStdinNUL 按 NUL 终止符切分。尾随 NUL 不产生空记录；末尾没有 NUL 的残片仍是一条记录；
// 连续 NUL 产出空记录（不跳过）。记录内的换行、回车和空格原样保留。
func readStdinNUL(r io.Reader) ([]string, error) {
	if r == nil {
		r = bytes.NewReader(nil)
	}
	br := bufio.NewReader(r)
	var paths []string
	rec := make([]byte, 0, 64)
	for {
		b, err := br.ReadByte()
		if err == io.EOF {
			if len(rec) > 0 {
				paths = append(paths, string(rec))
			}
			return paths, nil
		}
		if err != nil {
			return nil, err
		}
		if b == 0 {
			paths = append(paths, string(rec))
			rec = rec[:0]
			continue
		}
		if len(rec) >= maxStdinRecord {
			return nil, fmt.Errorf("stdin 记录超过 %d 字节", maxStdinRecord)
		}
		rec = append(rec, b)
	}
}
