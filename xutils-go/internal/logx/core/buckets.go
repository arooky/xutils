package core

import (
	"maps"
	"slices"
	"time"
)

const maxBuckets = 65536

type TimeStats struct {
	Seconds          int64        `json:"seconds"`
	Untimed          int          `json:"untimed"`
	Buckets          []TimeBucket `json:"buckets"`
	counts           map[int64]*bucketCount
	groups, keyBytes int
}

type TimeBucket struct {
	Start   string        `json:"start"`
	Count   int           `json:"count"`
	ByField *GroupRanking `json:"by_field,omitempty"`
}

type bucketCount struct {
	count  int
	groups map[groupKey]int
}

func ParseBucket(values []string, stats bool) (int64, *Error) {
	if len(values) == 0 {
		return 0, nil
	}
	if !stats || len(values) > 1 {
		return 0, &Error{Code: CodeUsageError, Message: "--bucket 需配合 --stats，且只能指定一次"}
	}
	d, err := time.ParseDuration(values[0])
	if err != nil || d < time.Second || d > 24*time.Hour || d%time.Second != 0 {
		return 0, &Error{Code: CodeInvalidInput, Message: "--bucket 需要 1 秒到 24 小时内的整秒间隔，例如 5m"}
	}
	return int64(d / time.Second), nil
}

func (s *Stats) SetBucket(seconds int64) {
	if seconds > 0 {
		s.ByTime = &TimeStats{Seconds: seconds, counts: make(map[int64]*bucketCount)}
	}
}

func (t *TimeStats) add(ev Event, grouped bool) *Error {
	if !ev.HasTime {
		t.Untimed++
		return nil
	}
	// Unix 秒已向下取整。负时间的取余结果仍需归到前一桶。
	sec := ev.Instant.Unix()
	start := sec - sec%t.Seconds
	if start > sec {
		start -= t.Seconds
	}
	b := t.counts[start]
	if b == nil {
		if len(t.counts) >= maxBuckets {
			return &Error{Code: CodeInvalidInput, Message: "时间桶超过 65536 个，请增大 --bucket 或缩小时间范围"}
		}
		year := time.Unix(start, 0).UTC().Year()
		if year < 0 || year > 9999 {
			return &Error{Code: CodeInvalidInput, Message: "时间桶起点超出 UTC 四位年份范围"}
		}
		b = &bucketCount{}
		if grouped {
			b.groups = make(map[groupKey]int)
		}
		t.counts[start] = b
	}
	if grouped {
		key := *ev.group
		if _, ok := b.groups[key]; !ok {
			if t.groups >= maxGroups || len(key.value) > maxGroupBytes-t.keyBytes {
				return &Error{Code: CodeInvalidInput, Message: "时间桶内合计超过 65536 组或 4 MiB 值总量，请增大 --bucket 或缩小筛选范围"}
			}
			t.groups++
			t.keyBytes += len(key.value)
		}
		b.groups[key]++
	}
	b.count++
	return nil
}

func (t *TimeStats) finish(field *FieldStats) {
	t.Buckets = make([]TimeBucket, 0, len(t.counts))
	for _, start := range slices.Sorted(maps.Keys(t.counts)) {
		b := t.counts[start]
		row := TimeBucket{Start: time.Unix(start, 0).UTC().Format(time.RFC3339), Count: b.count}
		if field != nil {
			rank := rankGroups(b.groups, field.Top, nil)
			row.ByField = &rank
		}
		t.Buckets = append(t.Buckets, row)
	}
	t.counts = nil
}
