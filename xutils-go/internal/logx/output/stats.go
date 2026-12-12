package output

import (
	"fmt"
	"io"
	"maps"
	"slices"
	"strconv"

	"github.com/xutils/xutils-go/internal/logx/core"
)

// WriteStats 固定级别顺序和来源排序，不让 map 遍历次序影响人类轨。
func WriteStats(w io.Writer, r *core.LogReport, quiet bool) error {
	if quiet {
		_, err := fmt.Fprintln(w, r.Matched)
		return err
	}
	if _, err := fmt.Fprintf(w, "扫描\t%d\n命中\t%d\n", r.Scanned, r.Matched); err != nil {
		return err
	}
	for _, level := range []string{core.LevelTrace, core.LevelDebug, core.LevelInfo, core.LevelWarn, core.LevelError, core.LevelFatal, core.LevelUnknown} {
		if n := r.Stats.ByLevel[level]; n > 0 {
			if _, err := fmt.Fprintf(w, "级别\t%s\t%d\n", level, n); err != nil {
				return err
			}
		}
	}
	for _, source := range slices.Sorted(maps.Keys(r.Stats.BySource)) {
		if _, err := fmt.Fprintf(w, "来源\t%q\t%d\n", source, r.Stats.BySource[source]); err != nil {
			return err
		}
	}
	if field := r.Stats.ByField; field != nil {
		if _, err := fmt.Fprintf(w, "字段\t%q\t展示 %d/%d 组\t未展示 %d 次命中\n", field.Field, len(field.Groups), field.Distinct, field.Omitted); err != nil {
			return err
		}
		if err := writeGroups(w, field.Groups); err != nil {
			return err
		}
	}
	if timeline := r.Stats.ByTime; timeline != nil {
		if _, err := fmt.Fprintf(w, "时间桶\t每 %d 秒（UTC）\t无时间 %d 次命中\n", timeline.Seconds, timeline.Untimed); err != nil {
			return err
		}
		for _, b := range timeline.Buckets {
			if _, err := fmt.Fprintf(w, "起点\t%s\t%d\n", b.Start, b.Count); err != nil {
				return err
			}
			if f := b.ByField; f != nil {
				if _, err := fmt.Fprintf(w, "桶内\t展示 %d/%d 组\t未展示 %d 次命中\n", len(f.Groups), f.Distinct, f.Omitted); err != nil {
					return err
				}
				if err := writeGroups(w, f.Groups); err != nil {
					return err
				}
			}
		}
	}
	return nil
}

func writeGroups(w io.Writer, groups []core.Group) error {
	for _, row := range groups {
		value := "-"
		if row.Value != nil {
			value = *row.Value
			if row.Type == "string" {
				value = strconv.Quote(value)
			}
		}
		if _, err := fmt.Fprintf(w, "分组\t%s\t%s\t%d\n", row.Type, value, row.Count); err != nil {
			return err
		}
	}
	return nil
}
