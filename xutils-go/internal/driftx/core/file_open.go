package core

import (
	"io"
	"os"
)

// openRegularFile 在已经打开的对象上复核类型，路径预检查不能替代句柄检查。
func openRegularFile(path string, flags int) (*os.File, error) {
	f, err := openNonblockingFile(path, flags)
	if err != nil {
		return nil, err
	}
	fi, err := f.Stat()
	if err != nil {
		_ = f.Close()
		return nil, err
	}
	if !fi.Mode().IsRegular() {
		_ = f.Close()
		return nil, errNotRegularFile
	}
	return f, nil
}

func readRegularFile(path string) ([]byte, error) {
	f, err := openRegularFile(path, os.O_RDONLY)
	if err != nil {
		return nil, err
	}
	b, err := io.ReadAll(f)
	cerr := f.Close()
	if err == nil {
		err = cerr
	}
	return b, err
}
