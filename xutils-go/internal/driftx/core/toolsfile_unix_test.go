//go:build unix

package core

import (
	"testing"
)

func TestReadToolsFileRejectsFifo(t *testing.T) {
	dir := t.TempDir()
	fifo := mkFifo(t, dir, "tools.fifo")
	var e *Error
	mustFinish(t, func() { _, e = ReadToolsFile(fifo) })
	assertNotRegular(t, e)
	assertFifo(t, fifo)
	assertNoDriftxTemp(t, dir)
}

func TestReadToolsFileRejectsDevNull(t *testing.T) {
	var e *Error
	mustFinish(t, func() { _, e = ReadToolsFile("/dev/null") })
	assertNotRegular(t, e)
}
