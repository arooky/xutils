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
	childSteps                             []visitStep // 子目录内部的 DFS 序，供合并后归属
	isFile                                 bool
	path                                   string
	touchID                                string
	nlink                                  uint64
	record                                 bool // 参与延迟硬链接归属的直接贡献
}

// visitStep 是并行遍历收集的 ReadDir DFS 序。硬链接体积在 settleHardlinks 时按此序登记。
type visitStep struct {
	bytes, allocated int64
	isFile           bool
	path             string
	touchID          string
	nlink            uint64
	child            *SizeReport
	childSteps       []visitStep
}

// accumulateParallel 与 accumulateSerial 同一套累加规则，仅对兄弟子目录做有界并发。
// 当前 goroutine 已占用 1 个 jobs 名额；tryWorker 成功才另起 goroutine，失败则内联，避免死锁。
func accumulateParallel(rep *SizeReport, dirPath string, entries []fs.DirEntry, curDepth int, opts WalkOptions, visited map[dirKey]struct{}, st *walkState) []visitStep {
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
			alloc := linkAllocatedSize(childPath, info)
			outcomes[i] = &entryOutcome{bytes: nBytes, allocated: alloc, record: opts.DedupeHardlinks}
			if opts.DedupeHardlinks {
				st.addProgress(0, 0, 0)
			} else {
				st.addProgress(0, 0, nBytes)
			}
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
			if opts.PrivateDir != nil && opts.PrivateDir(targetInfo) {
				continue
			}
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
			nBytes := targetInfo.Size()
			alloc := allocatedSize(childPath, targetInfo)
			if opts.DedupeHardlinks {
				// 先记下标识，合并后按 DFS 序登记，避免与兄弟子树抢首次归属。
				out.bytes = nBytes
				out.allocated = alloc
				out.files = 1
				out.isFile = true
				out.path = childPath
				out.record = true
				if key, nlink, ok := fileID(childPath, targetInfo); ok {
					out.touchID = string(key)
					out.nlink = nlink
				} else {
					opts.trace("无法取 inode，硬链接不去重：%s", childPath)
				}
				st.addProgress(1, 0, 0)
				opts.progress(st)
				outcomes[i] = out
				break
			}
			if skippedHardlink(childPath, targetInfo, &opts) {
				out.deduped = 1
				out.files = 1
				st.addProgress(1, 0, 0)
				opts.trace("跳过硬链接重复（已计过同一 inode）：%s", childPath)
				opts.progress(st)
				outcomes[i] = out
				break
			}
			out.bytes = nBytes
			out.allocated = alloc
			out.files = 1
			st.ranking.add(FileEntry{Path: childPath, Bytes: nBytes, AllocatedBytes: alloc})
			st.addProgress(1, 0, nBytes)
			opts.progress(st)
			outcomes[i] = out

		default:
			nBytes := targetInfo.Size()
			outcomes[i] = &entryOutcome{
				bytes:     nBytes,
				allocated: allocatedSize(childPath, targetInfo),
				record:    opts.DedupeHardlinks,
			}
			if opts.DedupeHardlinks {
				st.addProgress(0, 0, 0)
			} else {
				st.addProgress(0, 0, nBytes)
			}
			opts.progress(st)
		}
	}

	wg.Wait()

	// deferBytes：硬链接去重的体积改由 settleHardlinks 按 DFS 序写入，这里只合并计数与子树结构。
	deferBytes := opts.DedupeHardlinks
	var steps []visitStep
	for _, o := range outcomes {
		if o == nil {
			continue
		}
		if o.child != nil {
			if !deferBytes {
				rep.Bytes += o.child.Bytes
				rep.AllocatedBytes += o.child.AllocatedBytes
				rep.HardlinksDeduped += o.child.HardlinksDeduped
			}
			rep.Files += o.child.Files
			rep.Dirs += o.child.Dirs
			rep.Errors = append(rep.Errors, o.child.Errors...)
			o.child.Errors = []WalkError{}
			if curDepth < opts.MaxDepth {
				rep.Children = append(rep.Children, o.child)
			}
			if deferBytes {
				steps = append(steps, visitStep{child: o.child, childSteps: o.childSteps})
			}
			continue
		}
		if !deferBytes {
			rep.Bytes += o.bytes
			rep.AllocatedBytes += o.allocated
			rep.HardlinksDeduped += o.deduped
		}
		rep.Files += o.files
		rep.Dirs += o.dirs
		rep.Errors = append(rep.Errors, o.errors...)
		if deferBytes && o.record {
			steps = append(steps, visitStep{
				bytes: o.bytes, allocated: o.allocated,
				isFile: o.isFile, path: o.path, touchID: o.touchID, nlink: o.nlink,
			})
		}
	}

	if opts.Sort && !deferBytes {
		sort.SliceStable(rep.Children, func(i, j int) bool {
			return rep.Children[i].Bytes > rep.Children[j].Bytes
		})
	}
	return steps
}

// settleHardlinks 按与串行 DFS 相同的 ReadDir 序登记已见表，并回填各级体积与去重次数。
func settleHardlinks(rep *SizeReport, steps []visitStep, opts *WalkOptions, st *walkState) {
	rep.Bytes = 0
	rep.AllocatedBytes = 0
	rep.HardlinksDeduped = 0
	for _, step := range steps {
		if step.child != nil {
			settleHardlinks(step.child, step.childSteps, opts, st)
			rep.Bytes += step.child.Bytes
			rep.AllocatedBytes += step.child.AllocatedBytes
			rep.HardlinksDeduped += step.child.HardlinksDeduped
			continue
		}
		if step.isFile && step.touchID != "" && noteSeen(step.touchID, step.nlink, opts) {
			rep.HardlinksDeduped++
			opts.trace("跳过硬链接重复（已计过同一 inode）：%s", step.path)
			opts.progress(st)
			continue
		}
		// 确定首次归属后才入榜，跨根去重不会吞掉需要递补的候选。
		if step.isFile {
			st.ranking.add(FileEntry{Path: step.path, Bytes: step.bytes, AllocatedBytes: step.allocated})
		}
		rep.Bytes += step.bytes
		rep.AllocatedBytes += step.allocated
		st.addProgress(0, 0, step.bytes)
		opts.progress(st)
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
	out.childSteps = accumulate(childRep, childPath, childEntries, curDepth+1, opts, childVisited, st)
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
