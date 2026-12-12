package core

import (
	"container/heap"
	"time"
)

// 排名比较供堆和最终排序共用。每条展示路径在一次遍历中只出现一次。
func ranksBefore(a, b FileEntry, field string) bool {
	ta, tb := a.TimeOf(field), b.TimeOf(field)
	if ta.Equal(tb) {
		return a.Path < b.Path
	}
	return ta.After(tb)
}

// recentRank 在遍历期间只接收时间窗内的项。限制条数时，堆顶是当前最差项。
type recentRank struct {
	bounds Bounds
	now    time.Time
	within time.Duration
	top    int
	field  string
	files  []FileEntry
}

func newRecentRank(now time.Time, within time.Duration, top int, field string) *recentRank {
	return &recentRank{now: now, within: within, top: top, field: field, files: make([]FileEntry, 0, max(top, 0))}
}

func (r *recentRank) add(f FileEntry) {
	stamp := f.TimeOf(r.field)
	if !r.bounds.contains(stamp) || (r.within > 0 && r.now.Sub(stamp) > r.within) {
		return
	}
	if r.top <= 0 || len(r.files) < r.top {
		r.files = append(r.files, f)
		if len(r.files) == r.top {
			heap.Init(r)
		}
		return
	}
	if ranksBefore(f, r.files[0], r.field) {
		r.files[0] = f
		heap.Fix(r, 0)
	}
}

// finish 结束收集，按时间降序、同时间路径字节升序排列候选。
func (r *recentRank) finish() []FileEntry {
	sortEntries(r.files, r.field)
	return r.files
}

func (r *recentRank) Len() int           { return len(r.files) }
func (r *recentRank) Less(i, j int) bool { return ranksBefore(r.files[j], r.files[i], r.field) }
func (r *recentRank) Swap(i, j int)      { r.files[i], r.files[j] = r.files[j], r.files[i] }
func (r *recentRank) Push(v any)         { r.files = append(r.files, v.(FileEntry)) }
func (r *recentRank) Pop() any {
	i := len(r.files) - 1
	v := r.files[i]
	r.files[i] = FileEntry{}
	r.files = r.files[:i]
	return v
}
