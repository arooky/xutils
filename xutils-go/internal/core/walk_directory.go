package core

import (
	"cmp"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
)

// File.ReadDir 的每批接口元素在 64 位平台上占 4 KiB，名称、FileInfo 与系统缓冲另计。
const directoryBatch = 256

type directoryReader interface {
	ReadDir(int) ([]fs.DirEntry, error)
	Close() error
}

// 同一父目录的 path 前缀相同，按完整路径比较等同逐字节比较原始名称。
// 只有目录、错误和可能重复的硬链接需要等待 DFS 定序。
type pendingEntry struct {
	path string
	err  error
	key  dirKey
	link *hardlink
}

type hardlink struct {
	bytes, allocated int64
	nlink            uint64
}

type directory struct {
	report  *SizeReport
	pending []pendingEntry
	top     *topFilesCollector
}

// 先读取这一层的直接贡献。未读完、关闭失败或取消时放弃整个暂存结果，
// 不会把不可读子目录的候选、硬链接或后代泄漏到其他目录。
func (st *walkState) readDirectory(path string) (*directory, error) {
	if err := st.ctx.Err(); err != nil {
		return nil, err
	}
	f, err := st.open(path)
	if err != nil {
		return nil, err
	}
	dir := &directory{report: newReport(path, TypeDir, 0, 0, 0, 1)}
	root := path == st.topPath
	if root {
		dir.top = st.ranking
	} else if st.ranking != nil {
		// 只在实际有候选时增长，空目录不按 --top-files 预留空间。
		dir.top = &topFilesCollector{limit: st.ranking.limit, rankBy: st.ranking.rankBy}
	}
	err = st.readEntries(f, dir, root)
	if closeErr := f.Close(); err == nil {
		err = closeErr
	}
	if err != nil {
		return nil, err
	}
	if err := st.ctx.Err(); err != nil {
		return nil, err
	}
	slices.SortFunc(dir.pending, func(a, b pendingEntry) int { return cmp.Compare(a.path, b.path) })
	return dir, nil
}

func (st *walkState) readEntries(f directoryReader, dir *directory, root bool) error {
	for {
		if err := st.ctx.Err(); err != nil {
			return err
		}
		entries, err := f.ReadDir(directoryBatch)
		if err != nil && err != io.EOF {
			return err
		}
		for _, e := range entries {
			if cancel := st.ctx.Err(); cancel != nil {
				return cancel
			}
			st.readEntry(dir, e, root)
		}
		if err == io.EOF {
			return nil
		}
		if len(entries) == 0 {
			return io.ErrNoProgress
		}
	}
}

func (st *walkState) readEntry(dir *directory, e fs.DirEntry, root bool) {
	opts := &st.opts
	rep := dir.report
	path := entryPath(rep.Path, e.Name())
	if len(opts.ExcludePatterns) != 0 {
		rel, err := filepath.Rel(st.topPath, path)
		if err != nil {
			rel = path
		}
		if matchExclude(rel, e.Name(), opts.ExcludePatterns) {
			opts.trace("排除 %s（匹配排除模式）", path)
			return
		}
	}

	info, err := e.Info()
	if err != nil {
		opts.trace("跳过条目（读取元数据失败：%v）：%s", err, path)
		dir.pending = append(dir.pending, pendingEntry{path: path, err: err})
		return
	}
	if isLink(info, path) {
		if !opts.Follow {
			rep.Bytes += info.Size()
			rep.AllocatedBytes += linkAllocatedSize(path, info)
			opts.trace("跳过符号链接（不跟随）：%s", path)
			if root {
				st.progress(0, 0, info.Size())
			}
			return
		}
		info, err = os.Stat(path)
		if err != nil {
			opts.trace("跳过链接（跟随解析目标失败：%v）：%s", err, path)
			dir.pending = append(dir.pending, pendingEntry{path: path, err: err})
			return
		}
	}

	if info.IsDir() {
		if opts.PrivateDir != nil && opts.PrivateDir(info) {
			return
		}
		if st.rootDevice != "" {
			if dev, err := deviceID(path); err == nil && dev != st.rootDevice {
				opts.trace("跳过跨设备目录: %s, devID=%s", path, dev)
				return
			}
		}
		var key dirKey
		if opts.Follow {
			key, _ = dirID(path)
		}
		dir.pending = append(dir.pending, pendingEntry{path: path, key: key})
		return
	}

	var files int64
	if info.Mode().IsRegular() {
		if opts.DedupeHardlinks {
			key, nlink, ok := fileID(path, info)
			switch {
			case !ok:
				opts.trace("无法取 inode，硬链接不去重：%s", path)
			case nlink > 1:
				dir.pending = append(dir.pending, pendingEntry{
					path: path, key: key, link: &hardlink{info.Size(), allocatedSize(path, info), nlink},
				})
				return
			case noteSeen(string(key), nlink, opts):
				// 先前顶层已记过、随后链接数减少。nlink <= 1 时只查询，不登记。
				rep.Files++
				rep.HardlinksDeduped++
				opts.trace("跳过硬链接重复（已计过同一 inode）：%s", path)
				if root {
					st.progress(1, 0, 0)
				}
				return
			}
		}
		files = 1
	}
	n, alloc := info.Size(), allocatedSize(path, info)
	rep.Files += files
	rep.Bytes += n
	rep.AllocatedBytes += alloc
	if files != 0 {
		dir.top.add(FileEntry{Path: path, Bytes: n, AllocatedBytes: alloc})
	}
	if root {
		st.progress(files, 0, n)
	}
}
