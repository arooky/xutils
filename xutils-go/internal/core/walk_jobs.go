package core

import (
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"sync"
)

// entryOutcome 是并行遍历中单个目录项的局部结果。
// 父目录在 Wait 后按 ReadDir 原序合并，保证 children / errors 顺序与串行一致（文档 §5.11）。
type entryOutcome struct {
	bytes, allocated, files, dirs, deduped int64
	errors                                 []WalkError
	child                                  *SizeReport // 可读子目录；ReadDir 失败时为 nil
}

// accumulateParallel 与 accumulateSerial 同一套累加规则，仅对兄弟子目录做有界并发。
// 当前 goroutine 已占用 1 个 jobs 名额；tryWorker 成功才另起 goroutine，失败则内联，避免死锁。
func accumulateParallel(rep *SizeReport, dirPath string, entries []fs.DirEntry, curDepth int, opts WalkOptions, visited map[dirKey]struct{}, st *walkState) {
	n := len(entries)
	outcomes := make([]*entryOutcome, n)
	var wg sync.WaitGroup

	for i, e := range entries {
		childPath := filepath.Join(dirPath, e.Name())

		if len(opts.ExcludePatterns) > 0 {
			relPath, rerr := filepath.Rel(st.topPath, childPath)
			if rerr != nil {
				relPath = childPath
			}
			if matchExclude(relPath, e.Name(), opts.ExcludePatterns) {
				opts.trace("排除 %s（匹配排除模式）", childPath)
				continue
			}
		}

		info, ierr := e.Info()
		if ierr != nil {
			opts.trace("跳过条目（读取元数据失败：%v）：%s", ierr, childPath)
			outcomes[i] = &entryOutcome{errors: []WalkError{deepError(childPath, ierr)}}
			continue
		}

		link := isLink(info, childPath)
		if link && !opts.Follow {
			nBytes := info.Size()
			alloc := allocatedSize(childPath, info)
			outcomes[i] = &entryOutcome{bytes: nBytes, allocated: alloc}
			st.addProgress(0, 0, nBytes)
			opts.trace("跳过符号链接（不跟随）：%s", childPath)
			opts.progress(st)
			continue
		}

		targetInfo := info
		if link && opts.Follow {
			ti, terr := os.Stat(childPath)
			if terr != nil {
				opts.trace("跳过链接（跟随解析目标失败：%v）：%s", terr, childPath)
				outcomes[i] = &entryOutcome{errors: []WalkError{deepError(childPath, terr)}}
				continue
			}
			targetInfo = ti
		}

		switch {
		case targetInfo.IsDir():
			i, childPath := i, childPath
			run := func() {
				outcomes[i] = descendDirParallel(childPath, curDepth, opts, visited, st)
			}
			if st.tryWorker() {
				wg.Add(1)
				go func() {
					defer wg.Done()
					defer st.releaseWorker()
					run()
				}()
			} else {
				run()
			}

		case targetInfo.Mode().IsRegular():
			out := &entryOutcome{}
			if skippedHardlink(childPath, targetInfo, &opts) {
				out.deduped = 1
				out.files = 1
				st.addProgress(1, 0, 0)
				opts.trace("跳过硬链接重复（已计过同一 inode）：%s", childPath)
				opts.progress(st)
				outcomes[i] = out
				break
			}
			nBytes := targetInfo.Size()
			out.bytes = nBytes
			out.allocated = allocatedSize(childPath, targetInfo)
			out.files = 1
			st.addProgress(1, 0, nBytes)
			opts.progress(st)
			outcomes[i] = out

		default:
			nBytes := targetInfo.Size()
			outcomes[i] = &entryOutcome{
				bytes:     nBytes,
				allocated: allocatedSize(childPath, targetInfo),
			}
			st.addProgress(0, 0, nBytes)
			opts.progress(st)
		}
	}

	wg.Wait()

	for _, o := range outcomes {
		if o == nil {
			continue
		}
		if o.child != nil {
			rep.Bytes += o.child.Bytes
			rep.AllocatedBytes += o.child.AllocatedBytes
			rep.Files += o.child.Files
			rep.Dirs += o.child.Dirs
			rep.HardlinksDeduped += o.child.HardlinksDeduped
			rep.Errors = append(rep.Errors, o.child.Errors...)
			o.child.Errors = []WalkError{}
			if curDepth < opts.MaxDepth {
				rep.Children = append(rep.Children, o.child)
			}
			continue
		}
		rep.Bytes += o.bytes
		rep.AllocatedBytes += o.allocated
		rep.Files += o.files
		rep.Dirs += o.dirs
		rep.HardlinksDeduped += o.deduped
		rep.Errors = append(rep.Errors, o.errors...)
	}

	if opts.Sort {
		sort.SliceStable(rep.Children, func(i, j int) bool {
			return rep.Children[i].Bytes > rep.Children[j].Bytes
		})
	}
}

// descendDirParallel 处理一个子目录（含 ReadDir 与递归）。调用方已按 ReadDir 下标占位。
func descendDirParallel(childPath string, curDepth int, opts WalkOptions, visited map[dirKey]struct{}, st *walkState) *entryOutcome {
	out := &entryOutcome{}

	if opts.OneFileSystem && st.rootDevice != "" {
		childDev, derr := deviceID(childPath)
		if derr == nil && childDev != st.rootDevice {
			opts.trace("跳过跨设备目录: %s, devID=%s", childPath, childDev)
			return out
		}
	}

	childVisited := cloneVisited(visited)
	if opts.Follow {
		id, ok := dirID(childPath)
		if ok {
			if _, seen := childVisited[id]; seen {
				opts.trace("检测到符号链接环（目标为祖先目录），跳过：%s", childPath)
				out.errors = append(out.errors, WalkError{
					Path:    childPath,
					Code:    CodeSymlinkLoop,
					Message: "跟随符号链接时检测到环（目标为当前路径祖先）",
				})
				return out
			}
			childVisited[id] = struct{}{}
		}

		if opts.MaxVisited > 0 {
			exceeded, count, first := st.enterFollowDir(opts.MaxVisited)
			if exceeded {
				opts.trace("--max-visited %d 已达上限，跳过 %s（累计访问 %d 个目录）", opts.MaxVisited, childPath, count)
				if first {
					out.errors = append(out.errors, WalkError{
						Path:    childPath,
						Code:    CodeMaxVisitedExceeded,
						Message: fmt.Sprintf("--max-visited %d 已达上限，累计访问 %d 个目录", opts.MaxVisited, count),
					})
				}
				return out
			}
		}
	}

	childEntries, cerr := os.ReadDir(childPath)
	if cerr != nil {
		out.errors = append(out.errors, deepError(childPath, cerr))
		out.dirs = 1
		st.addProgress(0, 1, 0)
		opts.trace("跳过不可读目录：%s", childPath)
		opts.progress(st)
		return out
	}

	childRep := newReport(childPath, TypeDir, 0, 0, 0, 1)
	st.addProgress(0, 1, 0)
	accumulate(childRep, childPath, childEntries, curDepth+1, opts, childVisited, st)
	out.child = childRep
	opts.progress(st)
	return out
}

func cloneVisited(src map[dirKey]struct{}) map[dirKey]struct{} {
	dst := make(map[dirKey]struct{}, len(src)+1)
	for k := range src {
		dst[k] = struct{}{}
	}
	return dst
}

func (st *walkState) tryWorker() bool {
	if st == nil || st.tokens == nil {
		return false
	}
	select {
	case <-st.tokens:
		return true
	default:
		return false
	}
}

func (st *walkState) releaseWorker() {
	st.tokens <- struct{}{}
}

func (st *walkState) addProgress(files, dirs, nBytes int64) {
	st.mu.Lock()
	st.files += files
	st.dirs += dirs
	st.bytes += nBytes
	st.mu.Unlock()
}

func (st *walkState) enterFollowDir(maxVisited int) (exceeded bool, count int, first bool) {
	st.mu.Lock()
	defer st.mu.Unlock()
	st.visitedCount++
	count = st.visitedCount
	if maxVisited > 0 && st.visitedCount > maxVisited {
		st.maxVisitedSkipped++
		if !st.maxVisitedReported {
			st.maxVisitedReported = true
			first = true
		}
		return true, count, first
	}
	return false, count, false
}
