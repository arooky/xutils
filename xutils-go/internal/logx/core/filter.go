package core

import (
	"fmt"
	"strings"
	"time"
)

// Filter 是级别与时间窗条件。零值表示不过滤。
type Filter struct {
	LevelName string
	MinRank   int
	HasLevel  bool
	Since     *time.Time
	Until     *time.Time
}

// ParseFilter 解析 --level / --since / --until。纯函数，零 I/O。
func ParseFilter(level, since, until string) (Filter, *Error) {
	var f Filter
	if strings.TrimSpace(level) != "" {
		canon, rank, err := CanonicalLevel(level)
		if err != nil {
			return Filter{}, err
		}
		f.HasLevel = true
		f.LevelName = canon
		f.MinRank = rank
	} else if level != "" {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--level 不能为空"}
	}

	if strings.TrimSpace(since) != "" {
		t, err := ParseTimeLiteral(since, false)
		if err != nil {
			return Filter{}, err
		}
		f.Since = &t
	} else if since != "" {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--since 不能为空"}
	}

	if strings.TrimSpace(until) != "" {
		t, err := ParseTimeLiteral(until, true)
		if err != nil {
			return Filter{}, err
		}
		f.Until = &t
	} else if until != "" {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--until 不能为空"}
	}

	if f.Since != nil && f.Until != nil && f.Since.After(*f.Until) {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--since 不能晚于 --until"}
	}
	return f, nil
}

// ParseTimeLiteral 解析时间窗字面量。dateOnlyAsEnd=true 时 YYYY-MM-DD 取当日 UTC 最后一纳秒。
func ParseTimeLiteral(s string, dateOnlyAsEnd bool) (time.Time, *Error) {
	raw := strings.TrimSpace(s)
	if raw == "" {
		return time.Time{}, &Error{Code: CodeInvalidInput, Message: "时间字面量为空"}
	}
	if t, ok := parseLayouts(raw, hyphenLayouts); ok {
		return t, nil
	}
	if t, err := time.ParseInLocation("2006-01-02", raw, time.UTC); err == nil {
		if dateOnlyAsEnd {
			t = time.Date(t.Year(), t.Month(), t.Day(), 23, 59, 59, 999999999, time.UTC)
		}
		return t, nil
	}
	return time.Time{}, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("%q: 无法解析为时间", s)}
}

// Apply 按级别与时间窗过滤。纯函数，零 I/O。保留文件顺序，不按时间重排。
func Apply(events []Event, f Filter) []Event {
	out := make([]Event, 0, len(events))
	for _, ev := range events {
		if f.HasLevel {
			if ev.Rank < f.MinRank {
				continue
			}
		}
		if f.Since != nil || f.Until != nil {
			if !ev.HasTime {
				continue
			}
			if f.Since != nil && ev.Instant.Before(*f.Since) {
				continue
			}
			if f.Until != nil && ev.Instant.After(*f.Until) {
				continue
			}
		}
		out = append(out, ev)
	}
	return out
}

func (f Filter) levelJSON() *string {
	if !f.HasLevel {
		return nil
	}
	s := f.LevelName
	return &s
}

func (f Filter) sinceJSON() *string {
	if f.Since == nil {
		return nil
	}
	s := formatInstant(*f.Since)
	return &s
}

func (f Filter) untilJSON() *string {
	if f.Until == nil {
		return nil
	}
	s := formatInstant(*f.Until)
	return &s
}
