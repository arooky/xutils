package output

import (
	"fmt"
	"io"
	"maps"
	"slices"
	"strconv"
	"time"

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
		if field.RatioKey != "" {
			if _, err := fmt.Fprintf(w, "占比字段\t%q\t符合次数/筛选后组内命中\t百分比\n", field.RatioKey); err != nil {
				return err
			}
			if field.RatioKeyFiltered != nil && *field.RatioKeyFiltered {
				if _, err := fmt.Fprintln(w, "分母\t已用 --field 筛选占比字段。要保留该字段的所有取值，请移除对应筛选。"); err != nil {
					return err
				}
			}
			if field.Top != nil {
				if _, err := fmt.Fprintln(w, "排名\t--top 按筛选后组内命中数降序排列"); err != nil {
					return err
				}
			}
		}
		if err := writeGroups(w, field.Groups); err != nil {
			return err
		}
	}
	if pair := r.Stats.ByPair; pair != nil {
		if _, err := fmt.Fprintf(w, "字段组合\t%q\t%q\t展示 %d/%d 组\t未展示 %d 次命中\n", pair.Fields[0], pair.Fields[1], len(pair.Groups), pair.Distinct, pair.Omitted); err != nil {
			return err
		}
		for _, row := range pair.Groups {
			a, b := row.Values[0], row.Values[1]
			if _, err := fmt.Fprintf(w, "分组\t%s\t%s\t%s\t%s\t%d\n", a.Type, groupValue(a.Type, a.Value), b.Type, groupValue(b.Type, b.Value), row.Count); err != nil {
				return err
			}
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
	if c := r.Stats.Comparison; c != nil {
		return writeComparison(w, c)
	}
	return nil
}

func writeGroups(w io.Writer, groups []core.Group) error {
	for _, row := range groups {
		value := groupValue(row.Type, row.Value)
		if row.GroupRatio != nil {
			if _, err := fmt.Fprintf(w, "分组\t%s\t%s\t%d/%d\t%.2f%%\n", row.Type, value, row.RatioCount, row.Count, row.RatioPct); err != nil {
				return err
			}
			continue
		}
		if _, err := fmt.Fprintf(w, "分组\t%s\t%s\t%d\n", row.Type, value, row.Count); err != nil {
			return err
		}
	}
	return nil
}

func groupValue(kind string, value *string) string {
	if value == nil {
		return "-"
	}
	if kind == "string" {
		return strconv.Quote(*value)
	}
	return *value
}

func percent(p *float64) string {
	if p == nil {
		return "无基线"
	}
	return strconv.FormatFloat(*p, 'g', 6, 64) + "%"
}

func writeChange(w io.Writer, d core.WindowChange) error {
	_, err := fmt.Fprintf(w, "次数\t%d → %d\t差值 %+d\t变化 %s\n每秒\t%.6g → %.6g\t差值 %+.6g\t变化 %s\n",
		d.BaselineCount, d.CurrentCount, d.CountDelta, percent(d.CountChangePct),
		d.BaselinePerSecond, d.CurrentPerSecond, d.PerSecondDelta, percent(d.RateChangePct))
	return err
}

func writeComparison(w io.Writer, c *core.Comparison) error {
	for i, window := range []core.Window{c.Baseline, c.Current} {
		label := "基线"
		if i == 1 {
			label = "当前"
		}
		if _, err := fmt.Fprintf(w, "%s\t[%s, %s)\t%d 秒\n", label, window.Start.Format(time.RFC3339), window.End.Format(time.RFC3339), window.Seconds); err != nil {
			return err
		}
	}
	if _, err := fmt.Fprintf(w, "总体差异\t无时间 %d 次命中\t窗外 %d 次命中\n", c.Untimed, c.Outside); err != nil {
		return err
	}
	if err := writeChange(w, c.Totals); err != nil {
		return err
	}
	if f := c.ByField; f != nil {
		if _, err := fmt.Fprintf(w, "字段差异\t%q\t新增 %d 组\t消失 %d 组\n", f.Field, f.Added, f.Removed); err != nil {
			return err
		}
		for _, group := range f.Groups {
			status := "两窗均有"
			switch group.Status {
			case "added":
				status = "新增"
			case "removed":
				status = "消失"
			}
			if _, err := fmt.Fprintf(w, "%s\t%s\t%s\n", status, group.Type, groupValue(group.Type, group.Value)); err != nil {
				return err
			}
			if err := writeChange(w, group.Change); err != nil {
				return err
			}
		}
	}
	return nil
}
