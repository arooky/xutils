package core

import (
	"cmp"
	"container/heap"
	"encoding/json"
	"math/bits"
	"slices"
	"strconv"
)

const (
	maxGroups     = 65536
	maxGroupBytes = 4 << 20
)

// Stats 只累计直接命中。计数表保留类型，输出用排序后的切片。
type Stats struct {
	ByLevel     map[string]int `json:"by_level"`
	BySource    map[string]int `json:"by_source"`
	ByField     *FieldStats    `json:"by_field,omitempty"`
	ByPair      *PairStats     `json:"by_pair,omitempty"`
	ByTime      *TimeStats     `json:"by_time,omitempty"`
	Comparison  *Comparison    `json:"comparison,omitempty"`
	counts      map[groupKey]int
	ratioCounts map[groupKey]int
	keyBytes    int
}

type FieldStats struct {
	Field            string `json:"field"`
	Top              *int   `json:"top"`
	RatioKey         string `json:"ratio_key,omitempty"`
	RatioKeyFiltered *bool  `json:"ratio_key_filtered,omitempty"`
	GroupRanking
}

type Group struct {
	Type  string  `json:"type"`
	Value *string `json:"value"`
	Count int     `json:"count"`
	*GroupRatio
}

// 分母沿用 Group.Count，指针区分未请求占比和分子为零。
type GroupRatio struct {
	RatioCount int     `json:"ratio_count"`
	RatioPct   float64 `json:"ratio_pct"`
}

// 分母为组内直接命中数，必为正。按万分之一取整，避免浮点误差和大计数乘法溢出。
func ratioPercent(n, total int) float64 {
	hi, lo := bits.Mul64(uint64(n), 10000)
	q, r := bits.Div64(hi, lo, uint64(total))
	if 2*r >= uint64(total) {
		q++
	}
	return float64(q) / 100
}

type groupKey struct {
	kind, value string
}

// ParseGrouping 在读取前确定分组键，返回可选的展示上限。
func (in *Input) ParseGrouping(keys, partners, limits []string, stats bool) (*int, *Error) {
	if len(keys) == 0 && len(partners) == 0 && len(limits) == 0 {
		return nil, nil
	}
	if !stats || in.Format != "jsonl" || len(keys) != 1 || len(limits) > 1 || len(partners) > 1 {
		if len(partners) != 0 {
			return nil, &Error{Code: CodeUsageError, Message: "请使用 --input-format jsonl --stats --group-by KEY --group-with KEY，可加 --top N，分组选项不能重复"}
		}
		return nil, &Error{Code: CodeUsageError, Message: "请使用 --input-format jsonl --stats --group-by KEY，可加 --top N，分组选项不能重复"}
	}
	if keys[0] == "" {
		return nil, &Error{Code: CodeInvalidInput, Message: "--group-by 的键不能为空"}
	}
	var second string
	if len(partners) == 1 {
		second = partners[0]
		if second == "" || second == keys[0] {
			return nil, &Error{Code: CodeInvalidInput, Message: "--group-with 的键须非空且与 --group-by 不同"}
		}
	}
	var top *int
	if len(limits) != 0 {
		n, err := strconv.ParseUint(limits[0], 10, 32)
		if err != nil || n == 0 || n > maxGroups {
			return nil, &Error{Code: CodeInvalidInput, Message: "--top 需要 1..65536 的十进制整数"}
		}
		top = new(int(n))
	}
	in.GroupBy, in.GroupWith = keys[0], second
	return top, nil
}

// 传入的 JSON 对象已经完整验证，使用原始数字词法，不经 float64。
func classifyGroup(raw json.RawMessage) (groupKey, error) {
	if len(raw) == 0 {
		return groupKey{kind: "missing"}, nil
	}
	switch raw[0] {
	case 'n':
		return groupKey{kind: "null"}, nil
	case '{':
		return groupKey{kind: "object"}, nil
	case '[':
		return groupKey{kind: "array"}, nil
	case 't', 'f':
		return groupKey{"boolean", string(raw)}, nil
	case '"':
		var value string
		if err := json.Unmarshal(raw, &value); err != nil {
			return groupKey{}, err
		}
		return groupKey{"string", value}, nil
	default:
		return groupKey{"number", string(raw)}, nil
	}
}

func NewStats(field string, top *int) *Stats {
	s := &Stats{ByLevel: make(map[string]int), BySource: make(map[string]int)}
	if field != "" {
		s.ByField = &FieldStats{Field: field, Top: top}
		s.counts = make(map[groupKey]int)
	}
	return s
}

// 每个不同键只计一次值字节。先检验再插入，避免超限后表继续增长。
func addGroup[K comparable](counts map[K]int, key K, size int, used *int) *Error {
	if _, ok := counts[key]; !ok {
		if len(counts) >= maxGroups || size > maxGroupBytes-*used {
			return &Error{Code: CodeInvalidInput, Message: "字段分组超过 65536 组或 4 MiB 值总量，请缩小筛选范围"}
		}
		*used += size
	}
	counts[key]++
	return nil
}

func (s *Stats) Add(ev Event) *Error {
	if ev.Role == RoleContext {
		return nil
	}
	if s.ByField != nil || s.ByPair != nil {
		if ev.group == nil || (s.ByPair != nil && ev.secondGroup == nil) {
			return &Error{Code: CodeInvalidRecord, Message: "未解析分组字段"}
		}
		key := *ev.group
		if s.ByPair != nil {
			pair := pairKey{key, *ev.secondGroup}
			if err := addGroup(s.ByPair.counts, pair, len(key.value)+len(ev.secondGroup.value), &s.keyBytes); err != nil {
				return err
			}
		} else if err := addGroup(s.counts, key, len(key.value), &s.keyBytes); err != nil {
			return err
		} else if s.ratioCounts != nil && ev.ratioMatch {
			s.ratioCounts[key]++
		}
	}
	if s.ByTime != nil {
		if err := s.ByTime.add(ev, s.ByField != nil); err != nil {
			return err
		}
	}
	if s.Comparison != nil {
		s.Comparison.add(ev, s.ByField != nil)
	}
	s.ByLevel[ev.Level]++
	s.BySource[ev.Path]++
	return nil
}

// GroupRanking 是全局和单桶共用的精确排名。
type GroupRanking struct {
	Distinct int     `json:"distinct"`
	Omitted  int     `json:"omitted"`
	Groups   []Group `json:"groups"`
}

type rankKey[K any] interface {
	comparable
	compare(K) int
}

type rankedGroup[K rankKey[K]] struct {
	key   K
	count int
}

func (a groupKey) compare(b groupKey) int {
	if order := cmp.Compare(a.kind, b.kind); order != 0 {
		return order
	}
	return cmp.Compare(a.value, b.value)
}

func compareGroups[K rankKey[K]](a, b rankedGroup[K]) int {
	if order := cmp.Compare(b.count, a.count); order != 0 {
		return order
	}
	return a.key.compare(b.key)
}

// 限额较小时堆顶保留最差候选，全部扫描后只需排序入选的组。
type groupHeap[K rankKey[K]] []rankedGroup[K]

func (h groupHeap[K]) Len() int           { return len(h) }
func (h groupHeap[K]) Less(i, j int) bool { return compareGroups(h[i], h[j]) > 0 }
func (h groupHeap[K]) Swap(i, j int)      { h[i], h[j] = h[j], h[i] }
func (h *groupHeap[K]) Push(v any)        { *h = append(*h, v.(rankedGroup[K])) }
func (h *groupHeap[K]) Pop() any {
	i := len(*h) - 1
	v := (*h)[i]
	(*h)[i] = rankedGroup[K]{}
	*h = (*h)[:i]
	return v
}

func rank[K rankKey[K]](counts map[K]int, top *int) ([]rankedGroup[K], int) {
	limit := len(counts)
	if top != nil {
		limit = min(*top, limit)
	}
	capacity := len(counts)
	if limit*4 < len(counts) {
		capacity = limit
	}
	keys := make(groupHeap[K], 0, capacity)
	omitted := 0
	for key, n := range counts {
		omitted += n
		row := rankedGroup[K]{key, n}
		if len(keys) < capacity {
			keys = append(keys, row)
			if len(keys) == capacity && capacity < len(counts) {
				heap.Init(&keys)
			}
		} else if compareGroups(row, keys[0]) < 0 {
			keys[0] = row
			heap.Fix(&keys, 0)
		}
	}
	slices.SortFunc(keys, compareGroups[K])
	for _, row := range keys[:limit] {
		omitted -= row.count
	}
	return keys[:limit], omitted
}

func (k groupKey) outputValue() *string {
	switch k.kind {
	case "string", "number", "boolean":
		return new(k.value)
	}
	return nil
}

func rankGroups(counts map[groupKey]int, top *int, ratioCounts map[groupKey]int) GroupRanking {
	keys, omitted := rank(counts, top)
	groups := make([]Group, len(keys))
	for i, row := range keys {
		groups[i] = Group{Type: row.key.kind, Value: row.key.outputValue(), Count: row.count}
		if ratioCounts != nil {
			n := ratioCounts[row.key]
			groups[i].GroupRatio = &GroupRatio{RatioCount: n, RatioPct: ratioPercent(n, row.count)}
		}
	}
	return GroupRanking{Distinct: len(counts), Omitted: omitted, Groups: groups}
}

// Finish 在所有输入验证通过后确定全局及桶内排名。
func (s *Stats) Finish() {
	if f := s.ByField; f != nil {
		f.GroupRanking = rankGroups(s.counts, f.Top, s.ratioCounts)
		s.ratioCounts = nil
		s.counts = nil
	}
	if s.ByPair != nil {
		s.ByPair.finish()
	}
	if s.ByTime != nil {
		s.ByTime.finish(s.ByField)
	}
	if s.Comparison != nil {
		s.Comparison.finish(s.ByField)
	}
}
