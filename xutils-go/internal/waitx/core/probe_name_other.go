//go:build !windows && !linux && !darwin

package core

import (
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

// countMatchingProcesses 在其余 Unix 上尝试 /proc comm（I/O；失败则交给探测记权限错误）。
func countMatchingProcesses(query string) (int, error) {
	entries, err := os.ReadDir("/proc")
	if err != nil {
		return 0, err
	}
	n := 0
	for _, e := range entries {
		if !e.IsDir() {
			continue
		}
		if _, convErr := strconv.Atoi(e.Name()); convErr != nil {
			continue
		}
		raw, readErr := os.ReadFile(filepath.Join("/proc", e.Name(), "comm"))
		if readErr != nil {
			continue
		}
		name := strings.TrimRight(string(raw), "\r\n")
		if NameMatches(name, query, false) {
			n++
		}
	}
	return n, nil
}
