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
	ap, bp := normSep(a.Path), normSep(b.Path)
	if ap != bp {
		return ap < bp
	}
	return a.Path < b.Path
}

// topFilesCollector 是每个顶层共享的有界最差优先堆；目录不各自留榜。
// 新增缓存 O(N)，每次插入 O(log N)，最终排序 O(N log N)。
// 既有并行硬链接延迟归属的 visitStep/已见表内存不计入此缓存上限。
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
		heap.Push(c, entry)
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
