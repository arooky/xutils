package core

import (
	"cmp"
	"container/heap"
	"encoding/json"
	"slices"
	"strconv"
)

const (
	maxGroups     = 65536
	maxGroupBytes = 4 << 20
)

// Stats 只累计直接命中。计数表保留类型，输出用排序后的切片。
type Stats struct {
	ByLevel    map[string]int `json:"by_level"`
	BySource   map[string]int `json:"by_source"`
	ByField    *FieldStats    `json:"by_field,omitempty"`
	ByTime     *TimeStats     `json:"by_time,omitempty"`
	Comparison *Comparison    `json:"comparison,omitempty"`
	counts     map[groupKey]int
	keyBytes   int
}

type FieldStats struct {
	Field string `json:"field"`
	Top   *int   `json:"top"`
	GroupRanking
}

type Group struct {
	Type  string  `json:"type"`
	Value *string `json:"value"`
	Count int     `json:"count"`
}

type groupKey struct {
	kind, value string
}

// ParseGrouping 在读取前校验单值选项。未启用分组时返回空键和 nil。
func ParseGrouping(keys, limits []string, stats bool, format string) (string, *int, *Error) {
	if len(keys) == 0 && len(limits) == 0 {
		return "", nil, nil
	}
	if !stats || format != "jsonl" || len(keys) != 1 || len(limits) > 1 {
		return "", nil, &Error{Code: CodeUsageError, Message: "请使用 --input-format jsonl --stats --group-by KEY，可加 --top N，分组选项不能重复"}
	}
	if keys[0] == "" {
		return "", nil, &Error{Code: CodeInvalidInput, Message: "--group-by 的键不能为空"}
	}
	if len(limits) == 0 {
		return keys[0], nil, nil
	}
	n, err := strconv.ParseUint(limits[0], 10, 32)
	if err != nil || n == 0 || n > maxGroups {
		return "", nil, &Error{Code: CodeInvalidInput, Message: "--top 需要 1..65536 的十进制整数"}
	}
	top := int(n)
	return keys[0], &top, nil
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

func (s *Stats) Add(ev Event) *Error {
	if ev.Role == RoleContext {
		return nil
	}
	if s.ByField != nil {
		if ev.group == nil {
			return &Error{Code: CodeInvalidRecord, Message: "未解析分组字段"}
		}
		key := *ev.group
		if _, ok := s.counts[key]; !ok {
			if len(s.counts) >= maxGroups || len(key.value) > maxGroupBytes-s.keyBytes {
				return &Error{Code: CodeInvalidInput, Message: "字段分组超过 65536 组或 4 MiB 值总量，请缩小筛选范围"}
			}
			s.keyBytes += len(key.value)
		}
		s.counts[key]++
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

type rankedGroup struct {
	groupKey
	count int
}

func compareGroups(a, b rankedGroup) int {
	if order := cmp.Compare(b.count, a.count); order != 0 {
		return order
	}
	if order := cmp.Compare(a.kind, b.kind); order != 0 {
		return order
	}
	return cmp.Compare(a.value, b.value)
}

// 限额较小时堆顶保留最差候选，全部扫描后只需排序入选的组。
type groupHeap []rankedGroup

func (h groupHeap) Len() int           { return len(h) }
func (h groupHeap) Less(i, j int) bool { return compareGroups(h[i], h[j]) > 0 }
func (h groupHeap) Swap(i, j int)      { h[i], h[j] = h[j], h[i] }
func (h *groupHeap) Push(v any)        { *h = append(*h, v.(rankedGroup)) }
func (h *groupHeap) Pop() any {
	i := len(*h) - 1
	v := (*h)[i]
	(*h)[i] = rankedGroup{}
	*h = (*h)[:i]
	return v
}

func rankGroups(counts map[groupKey]int, top *int) GroupRanking {
	limit := len(counts)
	if top != nil {
		limit = min(*top, limit)
	}
	capacity := len(counts)
	if limit*4 < len(counts) {
		capacity = limit
	}
	keys := make(groupHeap, 0, capacity)
	omitted := 0
	for key, n := range counts {
		omitted += n
		row := rankedGroup{key, n}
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
	slices.SortFunc(keys, compareGroups)
	groups := make([]Group, limit)
	for i, key := range keys[:limit] {
		row := Group{Type: key.kind, Count: key.count}
		switch key.kind {
		case "string", "number", "boolean":
			value := key.value
			row.Value = &value
		}
		omitted -= key.count
		groups[i] = row
	}
	return GroupRanking{Distinct: len(counts), Omitted: omitted, Groups: groups}
}

// Finish 在所有输入验证通过后确定全局及桶内排名。
func (s *Stats) Finish() {
	if f := s.ByField; f != nil {
		f.GroupRanking = rankGroups(s.counts, f.Top)
		s.counts = nil
	}
	if s.ByTime != nil {
		s.ByTime.finish(s.ByField)
	}
	if s.Comparison != nil {
		s.Comparison.finish(s.ByField)
	}
}
