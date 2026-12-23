//go:build linux

package core

import (
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strconv"
	"syscall"
)

// countMatchingProcesses 读 /proc/<pid>/comm 精确匹配（I/O；快照非原子）。
func countMatchingProcesses(query string) (int, error) {
	return countProcNames("/proc", query, os.ReadFile)
}

func countProcNames(root, query string, readFile func(string) ([]byte, error)) (int, error) {
	entries, err := os.ReadDir(root)
	if err != nil {
		return 0, err
	}
	n := 0
	var gap error
	for _, e := range entries {
		if !e.IsDir() {
			continue
		}
		if _, convErr := strconv.Atoi(e.Name()); convErr != nil {
			continue
		}
		raw, readErr := readFile(filepath.Join(root, e.Name(), "comm"))
		// 内核追加一个 LF。再往前的换行、回车、空白都是名字的一部分。
		if readErr == nil && (len(raw) == 0 || raw[len(raw)-1] != '\n') {
			readErr = io.ErrUnexpectedEOF
		}
		if readErr != nil {
			switch {
			case errors.Is(readErr, os.ErrNotExist), errors.Is(readErr, syscall.ESRCH):
				// 进程在枚举和读取之间退出。
			case errors.Is(readErr, os.ErrPermission):
				gap = readErr
			case gap == nil:
				gap = fmt.Errorf("%w: %w", errPartialNameRead, readErr)
			}
			continue
		}
		name := string(raw[:len(raw)-1])
		if NameMatches(name, query, false) {
			n++
		}
	}
	return n, gap
}
