//go:build unix

package core

import (
	"context"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"syscall"
	"testing"
	"time"
)

func TestFileSwapToFIFOIsBounded(t *testing.T) {
	if kind := os.Getenv("DRIFTX_FIFO_CASE"); kind != "" {
		p := filepath.Join(t.TempDir(), "swap")
		if e := os.WriteFile(p, []byte("regular"), 0600); e != nil {
			t.Fatal(e)
		}
		originalStat, originalLstat := statPath, lstatPath
		defer func() { statPath = originalStat; lstatPath = originalLstat }()
		swap := func(path string) (os.FileInfo, error) {
			fi, err := os.Stat(path)
			if path == p && err == nil && fi.Mode().IsRegular() {
				if err = os.Remove(p); err == nil {
					err = syscall.Mkfifo(p, 0600)
				}
			}
			return fi, err
		}
		statPath = swap
		lstatPath = swap
		if kind == "write" {
			if err := writeSnapshotBytes(p, []byte("must-not-write")); !errors.Is(err, errSnapshotConflict) {
				t.Fatalf("应拒绝替换后的FIFO：%v", err)
			}
			return
		}
		var e *Error
		switch kind {
		case "document":
			_, e = ReadDocument(p)
		case "tools":
			_, e = ReadToolsFile(p)
		case "vars":
			_, e = ReadVarsFile(p)
		}
		if e == nil || e.Code != CodeNotAFile {
			t.Fatalf("应拒绝替换后的FIFO：%+v", e)
		}
		return
	}
	for _, kind := range []string{"document", "tools", "vars", "write"} {
		t.Run(kind, func(t *testing.T) {
			ctx, cancel := context.WithTimeout(context.Background(), time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestFileSwapToFIFOIsBounded$")
			cmd.Env = append(os.Environ(), "DRIFTX_FIFO_CASE="+kind)
			b, e := cmd.CombinedOutput()
			if ctx.Err() != nil {
				t.Fatalf("普通文件被换成FIFO后打开阻塞：%s", b)
			}
			if e != nil {
				t.Fatalf("%v\n%s", e, b)
			}
		})
	}
}
