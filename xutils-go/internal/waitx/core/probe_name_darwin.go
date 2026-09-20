//go:build darwin

package core

import "golang.org/x/sys/unix"

// countMatchingProcesses 用 sysctl kern.proc.all 的 p_comm 精确匹配（I/O）。
func countMatchingProcesses(query string) (int, error) {
	procs, err := unix.SysctlKinfoProcSlice("kern.proc.all")
	if err != nil {
		return 0, err
	}
	n := 0
	for i := range procs {
		name := unix.ByteSliceToString(procs[i].Proc.P_comm[:])
		if NameMatches(name, query, false) {
			n++
		}
	}
	return n, nil
}
