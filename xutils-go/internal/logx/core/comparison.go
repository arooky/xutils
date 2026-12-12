package core

import (
	"regexp"
	"strings"
	"time"
)

type Window struct {
	Start   time.Time `json:"start"`
	End     time.Time `json:"end"`
	Seconds int64     `json:"seconds"`
}

type WindowChange struct {
	BaselineCount     int      `json:"baseline_count"`
	CurrentCount      int      `json:"current_count"`
	CountDelta        int      `json:"count_delta"`
	BaselinePerSecond float64  `json:"baseline_per_second"`
	CurrentPerSecond  float64  `json:"current_per_second"`
	PerSecondDelta    float64  `json:"per_second_delta"`
	CountChangePct    *float64 `json:"count_change_pct"`
	RateChangePct     *float64 `json:"rate_change_pct"`
}

type ComparisonGroup struct {
	Type   string       `json:"type"`
	Value  *string      `json:"value"`
	Status string       `json:"status"`
	Change WindowChange `json:"change"`
}

type ComparisonField struct {
	Field   string            `json:"field"`
	Added   int               `json:"added"`
	Removed int               `json:"removed"`
	Groups  []ComparisonGroup `json:"groups"`
}

type Comparison struct {
	Baseline Window           `json:"baseline"`
	Current  Window           `json:"current"`
	Totals   WindowChange     `json:"totals"`
	Untimed  int              `json:"untimed"`
	Outside  int              `json:"outside"`
	ByField  *ComparisonField `json:"by_field,omitempty"`
	counts   map[groupKey][2]int
}

// 标准库也接受小数秒和部分越界偏移，显式限制为整秒和合法偏移。
var windowTime = regexp.MustCompile(`^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(Z|[+-]([01][0-9]|2[0-3]):[0-5][0-9])$`)

func parseBoundary(raw string) (time.Time, bool) {
	layout := time.DateOnly
	if windowTime.MatchString(raw) {
		layout = time.RFC3339
	}
	t, err := time.Parse(layout, raw)
	t = t.UTC()
	return t, err == nil && t.Year() >= 0 && t.Year() <= 9999
}

func ParseComparison(values []string) (*Comparison, *Error) {
	if len(values) != 2 {
		return nil, &Error{Code: CodeUsageError, Message: "需要按先后顺序指定两次 --compare-window START/END"}
	}
	c := &Comparison{}
	for i, w := range []*Window{&c.Baseline, &c.Current} {
		left, right, _ := strings.Cut(values[i], "/")
		start, okStart := parseBoundary(left)
		end, okEnd := parseBoundary(right)
		if !okStart || !okEnd || !start.Before(end) {
			return nil, &Error{Code: CodeInvalidInput, Message: "--compare-window 需要起点早于终点，边界为 UTC 日期或带时区的 RFC3339 整秒时间"}
		}
		*w = Window{Start: start, End: end, Seconds: end.Unix() - start.Unix()}
	}
	if c.Current.Start.Before(c.Baseline.End) {
		return nil, &Error{Code: CodeInvalidInput, Message: "--compare-window 当前窗口的起点不能早于基线窗口的终点"}
	}
	return c, nil
}

func (w Window) contains(t time.Time) bool {
	return !t.Before(w.Start) && t.Before(w.End)
}

func (c *Comparison) add(ev Event, grouped bool) {
	var index int
	switch {
	case !ev.HasTime:
		c.Untimed++
		return
	case c.Baseline.contains(ev.Instant):
		c.Totals.BaselineCount++
	case c.Current.contains(ev.Instant):
		index = 1
		c.Totals.CurrentCount++
	default:
		c.Outside++
		return
	}
	// 全局计数已检查组数和值字节上限。只保存出现在任一窗口的键。
	if grouped {
		if c.counts == nil {
			c.counts = make(map[groupKey][2]int)
		}
		pair := c.counts[*ev.group]
		pair[index]++
		c.counts[*ev.group] = pair
	}
}

func (c *Comparison) change(before, after int) WindowChange {
	d := WindowChange{
		BaselineCount: before, CurrentCount: after, CountDelta: after - before,
		BaselinePerSecond: float64(before) / float64(c.Baseline.Seconds),
		CurrentPerSecond:  float64(after) / float64(c.Current.Seconds),
	}
	d.PerSecondDelta = d.CurrentPerSecond - d.BaselinePerSecond
	if before > 0 {
		countPct := float64(d.CountDelta) / float64(before) * 100
		ratePct := d.PerSecondDelta / d.BaselinePerSecond * 100
		d.CountChangePct = &countPct
		d.RateChangePct = &ratePct
	}
	return d
}

func (c *Comparison) finish(field *FieldStats) {
	c.Totals = c.change(c.Totals.BaselineCount, c.Totals.CurrentCount)
	if field == nil {
		return
	}
	f := &ComparisonField{Field: field.Field, Groups: make([]ComparisonGroup, 0, len(c.counts))}
	// 比较与 --top 互斥，按全局完整排序输出，复用已分类的值。
	for _, row := range field.Groups {
		key := groupKey{kind: row.Type}
		if row.Value != nil {
			key.value = *row.Value
		}
		pair, ok := c.counts[key]
		if !ok {
			continue
		}
		status := "retained"
		if pair[0] == 0 {
			status = "added"
			f.Added++
		} else if pair[1] == 0 {
			status = "removed"
			f.Removed++
		}
		f.Groups = append(f.Groups, ComparisonGroup{Type: row.Type, Value: row.Value, Status: status, Change: c.change(pair[0], pair[1])})
	}
	c.ByField = f
	c.counts = nil
}
