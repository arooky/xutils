package core

import "fmt"

// Go 1.27 的 Windows 目录读取缓冲为每个活跃目录 64 KiB。
// 给同时读取的目录留出 4 MiB 系统缓冲预算，也限制待读取结果与局部文件榜数量。
// --jobs 仍接受任意正整数，实际任务按需启动。
const maxDirectoryReaders = 64

type directoryResult struct {
	dir *directory
	err error
}

func (st *walkState) tryWorker() bool {
	if st.workers == nil {
		return false
	}
	select {
	case st.workers <- struct{}{}:
		return true
	default:
		return false
	}
}

func (st *walkState) releaseWorker() {
	<-st.workers
}

// 工作线程只读取单层，不递归、不等名额。名额包含已完成但尚未合并的结果，
// 由发起方取回后归还。即使取消，已启动的任务也能交付并退出。
func (st *walkState) prefetch(entries []pendingEntry) []<-chan directoryResult {
	var pending []<-chan directoryResult
	for _, entry := range entries {
		if entry.err != nil || entry.link != nil || st.isAncestor(entry.key) || st.ctx.Err() != nil || !st.tryWorker() {
			break
		}
		done := make(chan directoryResult, 1)
		pending = append(pending, done)
		go func() {
			dir, err := st.readDirectory(entry.path)
			done <- directoryResult{dir, err}
		}()
	}
	return pending
}

func (st *walkState) isAncestor(key dirKey) bool {
	_, seen := st.visited[key]
	return seen
}

// accumulate 是唯一的 DFS 合并方。只预读连续的非环目录，首个目录始终在
// 当前 goroutine 内执行。上级名额饱和时，任意深度都能继续同步下钻。
func (st *walkState) accumulate(dir *directory, depth int) {
	rep := dir.report
	entries := dir.pending
	dir.pending = nil
	for len(entries) > 0 && st.ctx.Err() == nil {
		entry := entries[0]
		entries[0] = pendingEntry{}
		entries = entries[1:]
		switch {
		case entry.err != nil:
			rep.Errors = append(rep.Errors, deepError(entry.path, entry.err))
		case entry.link != nil:
			st.settleLink(rep, entry)
		case st.isAncestor(entry.key):
			st.opts.trace("检测到符号链接环（目标为祖先目录），跳过：%s", entry.path)
			rep.Errors = append(rep.Errors, WalkError{
				Path: entry.path, Code: CodeSymlinkLoop,
				Message: "跟随符号链接时检测到环（目标为当前路径祖先）",
			})
		case st.exceedsLimit(rep, entry.path):
			continue
		default:
			pending := st.prefetch(entries)
			child, err := st.readDirectory(entry.path)
			st.mergeChild(rep, depth, entry.key, child, entry.path, err)
			for _, done := range pending {
				next := entries[0]
				entries[0] = pendingEntry{}
				entries = entries[1:]
				result := <-done
				st.releaseWorker()
				st.mergeChild(rep, depth, next.key, result.dir, next.path, result.err)
			}
		}
	}
	if st.opts.Sort && st.ctx.Err() == nil {
		SortReports(rep.Children)
	}
}

func (st *walkState) exceedsLimit(rep *SizeReport, path string) bool {
	limit := st.opts.MaxVisited
	if !st.opts.Follow || limit <= 0 {
		return false
	}
	st.visitedCount++
	if st.visitedCount <= limit {
		return false
	}
	st.opts.trace("--max-visited %d 已达上限，跳过 %s（累计访问 %d 个目录）", limit, path, st.visitedCount)
	st.maxVisitedSkipped++
	if st.maxVisitedSkipped == 1 {
		rep.Errors = append(rep.Errors, WalkError{
			Path: path, Code: CodeMaxVisitedExceeded,
			Message: fmt.Sprintf("--max-visited %d 已达上限，累计访问 %d 个目录", limit, st.visitedCount),
		})
	}
	return true
}

func (st *walkState) settleLink(rep *SizeReport, entry pendingEntry) {
	rep.Files++
	link := entry.link
	if noteSeen(string(entry.key), link.nlink, &st.opts) {
		rep.HardlinksDeduped++
		st.opts.trace("跳过硬链接重复（已计过同一 inode）：%s", entry.path)
		st.progress(1, 0, 0)
		return
	}
	rep.Bytes += link.bytes
	rep.AllocatedBytes += link.allocated
	st.ranking.add(FileEntry{Path: entry.path, Bytes: link.bytes, AllocatedBytes: link.allocated})
	st.progress(1, 0, link.bytes)
}

func (st *walkState) mergeChild(parent *SizeReport, depth int, key dirKey, child *directory, path string, err error) {
	if st.ctx.Err() != nil {
		return
	}
	if err != nil {
		parent.Errors = append(parent.Errors, deepError(path, err))
		parent.Dirs++
		st.opts.trace("跳过不可读目录：%s", path)
		st.progress(0, 1, 0)
		return
	}
	rep := child.report
	// 局部榜只含确定计入的文件，重复候选一律在 settleLink 裁定后入总榜。
	if child.top != nil {
		for _, file := range child.top.entries {
			st.ranking.add(file)
		}
		child.top = nil
	}
	st.progress(rep.Files, 1, rep.Bytes)
	if key != "" {
		st.visited[key] = struct{}{}
	}
	st.accumulate(child, depth+1)
	if key != "" {
		delete(st.visited, key)
	}
	parent.Bytes += rep.Bytes
	parent.AllocatedBytes += rep.AllocatedBytes
	parent.Files += rep.Files
	parent.Dirs += rep.Dirs
	parent.HardlinksDeduped += rep.HardlinksDeduped
	parent.Errors = append(parent.Errors, rep.Errors...)
	rep.Errors = []WalkError{}
	if depth < st.opts.MaxDepth {
		parent.Children = append(parent.Children, rep)
	}
}
