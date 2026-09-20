//go:build windows

package core

import (
	"errors"
	"unsafe"

	"golang.org/x/sys/windows"
)

// countMatchingProcesses 用 Toolhelp 快照按 szExeFile 匹配（I/O）。
func countMatchingProcesses(query string) (int, error) {
	snap, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return 0, err
	}
	defer windows.CloseHandle(snap)

	var pe windows.ProcessEntry32
	pe.Size = uint32(unsafe.Sizeof(pe))
	if err := windows.Process32First(snap, &pe); err != nil {
		return 0, err
	}
	n := 0
	for {
		name := windows.UTF16ToString(pe.ExeFile[:])
		if NameMatches(name, query, true) {
			n++
		}
		err := windows.Process32Next(snap, &pe)
		if err != nil {
			if errors.Is(err, windows.ERROR_NO_MORE_FILES) {
				break
			}
			return 0, err
		}
	}
	return n, nil
}
