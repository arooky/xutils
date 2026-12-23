package core

import (
	"io"
	"os"
	"strings"
)

type directory interface {
	ReadDir(int) ([]os.DirEntry, error)
	Close() error
}

func openDirectory(path string) (directory, error) {
	return os.OpenFile(path, os.O_RDONLY|directoryFlag, 0)
}

type child struct {
	path      string
	err       error
	emptyFile bool
}

type children struct {
	nonempty bool
	files    int
	pending  []child
}

const entryBatch = 128

// 分批读取，非空文件不必连同全部目录项一起保留和排序。
// 每个普通目录必须枚举到 EOF，深度边界才允许读到一个名字后结束。
func (w *walker) readChildren(path string, boundary bool) (children, error) {
	dir, err := w.open(path)
	if err != nil {
		return children{}, err
	}
	defer dir.Close()
	n := entryBatch
	if boundary {
		n = 1
	}
	var result children
	var prefix string
	for {
		if err := w.ctx.Err(); err != nil {
			return children{}, err
		}
		batch, err := dir.ReadDir(n)
		if err != nil && err != io.EOF {
			return children{}, err
		}
		if len(batch) == 0 && err == nil {
			return children{}, io.ErrNoProgress
		}
		if boundary {
			return children{nonempty: len(batch) != 0}, nil
		}
		for _, entry := range batch {
			if err := w.ctx.Err(); err != nil {
				return children{}, err
			}
			// 同一目录只用 Join 处理一次卷根、盘符和当前目录，后续直接追加裸名。
			var p string
			if !result.nonempty {
				p = childPath(path, entry.Name())
				prefix = strings.TrimSuffix(p, entry.Name())
				result.nonempty = true
			} else {
				p = prefix + entry.Name()
			}
			// 类型只用来决定何时 Lstat。目录和链接推迟到按名称递归时再查。
			if !entry.Type().IsRegular() {
				result.pending = append(result.pending, child{path: p})
				continue
			}
			info, statErr := w.inspect(p)
			switch {
			case statErr != nil:
				result.pending = append(result.pending, child{path: p, err: statErr})
			case info == nil:
				continue
			case isSkippedLink(info, p) || info.IsDir():
				result.pending = append(result.pending, child{path: p})
			case info.Mode().IsRegular():
				result.files++
				if info.Size() == 0 && w.req.Kinds.File {
					result.pending = append(result.pending, child{path: p, emptyFile: true})
				}
			}
		}
		if err == io.EOF {
			return result, nil
		}
	}
}
