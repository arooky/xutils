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

func TestReadToolsFileRejectsSocket(t *testing.T) {
	dir := t.TempDir()
	sock := mkSocket(t, dir, "tools.sock")
	var e *Error
	mustFinish(t, func() { _, e = ReadToolsFile(sock) })
	assertNotRegular(t, e)
	assertSocket(t, sock)
	assertNoDriftxTemp(t, dir)
}
