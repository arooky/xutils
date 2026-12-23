package core

import (
	"container/heap"
	"sort"
	"sync"
)

// FileEntry 使用本次遍历已取得的两种体积，不为排名重新查询文件系统。
type FileEntry struct {
	Path           string `json:"path"`
	Bytes          int64  `json:"bytes"`
	AllocatedBytes int64  `json:"allocated_bytes"`
}

// TopFilesReport 仅附在顶层报告；未启用时字段完全省略，空榜为 []。
type TopFilesReport struct {
	Limit   int         `json:"limit"`
	RankBy  string      `json:"rank_by"`
	Entries []FileEntry `json:"entries"`
}

// fileRanksBefore 是与平台 locale、worker 完成顺序无关的全序。
func fileRanksBefore(a, b FileEntry, rankBy string) bool {
	av, bv := a.Bytes, b.Bytes
	if rankBy == "allocated" {
		av, bv = a.AllocatedBytes, b.AllocatedBytes
	}
	if av != bv {
		return av > bv
	}
	// 同值时按归一化后的路径字节序比较。只看不同的字节，避免每次堆比较
	// 都复制两条 Windows 路径。归一化仍相同才比较原始路径。
	for i := range min(len(a.Path), len(b.Path)) {
		x, y := a.Path[i], b.Path[i]
		if x == y {
			continue
		}
		if x == '\\' {
			x = '/'
		}
		if y == '\\' {
			y = '/'
		}
		if x != y {
			return x < y
		}
	}
	if len(a.Path) != len(b.Path) {
		return len(a.Path) < len(b.Path)
	}
	return a.Path < b.Path
}

// topFilesCollector 是有界最差优先堆，每次插入 O(log N)，最终排序 O(N log N)。
// 目录读取成功前独立保留普通文件候选，硬链接在 DFS 裁定归属后才进入总榜。
type topFilesCollector struct {
	mu      sync.Mutex
	entries []FileEntry
	limit   int
	rankBy  string
}

func newTopFilesCollector(limit int, rankBy string) *topFilesCollector {
	if limit <= 0 {
		return nil
	}
	if rankBy == "" {
		rankBy = "bytes"
	}
	return &topFilesCollector{limit: limit, rankBy: rankBy, entries: make([]FileEntry, 0, limit)}
}

func (c *topFilesCollector) Len() int { return len(c.entries) }
func (c *topFilesCollector) Less(i, j int) bool {
	return fileRanksBefore(c.entries[j], c.entries[i], c.rankBy)
}
func (c *topFilesCollector) Swap(i, j int) { c.entries[i], c.entries[j] = c.entries[j], c.entries[i] }
func (c *topFilesCollector) Push(x any)    { c.entries = append(c.entries, x.(FileEntry)) }
func (c *topFilesCollector) Pop() any {
	last := len(c.entries) - 1
	entry := c.entries[last]
	c.entries[last] = FileEntry{}
	c.entries = c.entries[:last]
	return entry
}

func (c *topFilesCollector) add(entry FileEntry) {
	if c == nil {
		return
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	if len(c.entries) < c.limit {
		// 新项位于末尾叶节点，直接修复堆序，避免通过 any 传递时为每个局部候选分配空间。
		c.entries = append(c.entries, entry)
		heap.Fix(c, len(c.entries)-1)
		return
	}
	if fileRanksBefore(entry, c.entries[0], c.rankBy) {
		c.entries[0] = entry
		heap.Fix(c, 0)
	}
}

func (c *topFilesCollector) report() *TopFilesReport {
	if c == nil {
		return nil
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	entries := make([]FileEntry, len(c.entries))
	copy(entries, c.entries)
	sort.Slice(entries, func(i, j int) bool { return fileRanksBefore(entries[i], entries[j], c.rankBy) })
	return &TopFilesReport{Limit: c.limit, RankBy: c.rankBy, Entries: entries}
}
