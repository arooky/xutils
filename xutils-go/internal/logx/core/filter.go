package core

import (
	"fmt"
	"regexp"
	"strings"
	"time"
)

// Filter 是级别、时间窗、message 字面量子串与正则条件。零值表示不过滤。
type Filter struct {
	fields      *fieldQuery
	LevelName   string
	MinRank     int
	HasLevel    bool
	Since       *time.Time
	Until       *time.Time
	Contains    string
	HasContains bool
	Regex       string
	re          *regexp.Regexp
}

// FilterOptions 用显式设置标记区分空值和未指定的筛选条件。
type FilterOptions struct {
	Level, Since, Until          string
	LevelSet, SinceSet, UntilSet bool
}

// ParseFilter 供以空串表示未指定的内部调用使用。
func ParseFilter(level, since, until string, now time.Time) (Filter, *Error) {
	return FilterOptions{Level: level, Since: since, Until: until}.Parse(now)
}

// Parse 按原有优先级解析级别、起点、终点。给定 now 后不读墙钟。
func (o FilterOptions) Parse(now time.Time) (Filter, *Error) {
	var f Filter
	if o.LevelSet || o.Level != "" {
		canon, rank, err := CanonicalLevel(o.Level)
		if err != nil {
			return Filter{}, err
		}
		f.HasLevel = true
		f.LevelName = canon
		f.MinRank = rank
	}

	if strings.TrimSpace(o.Since) != "" {
		t, err := ParseTimeWindow(o.Since, false, now)
		if err != nil {
			return Filter{}, err
		}
		f.Since = &t
	} else if o.SinceSet || o.Since != "" {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--since 不能为空"}
	}

	if strings.TrimSpace(o.Until) != "" {
		t, err := ParseTimeWindow(o.Until, true, now)
		if err != nil {
			return Filter{}, err
		}
		f.Until = &t
	} else if o.UntilSet || o.Until != "" {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--until 不能为空"}
	}

	if f.Since != nil && f.Until != nil && f.Since.After(*f.Until) {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--since 不能晚于 --until"}
	}
	return f, nil
}

// WithContains 在既有级别与时间窗校验之后套用 --contains。
// set 为 false 表示未传 flag，过滤器保持原样。显式空串无效；非空内容（含空白）原样保留，不 Trim。
func WithContains(f Filter, raw string, set bool) (Filter, *Error) {
	if !set {
		return f, nil
	}
	if raw == "" {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--contains 不能为空"}
	}
	f.Contains = raw
	f.HasContains = true
	return f, nil
}

// WithRegex 在 --contains 之后套用 --regex，整次运行只在此编译一次。
// set 为 false 表示未传 flag；显式空串或编译失败为 invalid_input；模式原样保留，不 Trim。
func WithRegex(f Filter, raw string, set bool) (Filter, *Error) {
	if !set {
		return f, nil
	}
	if raw == "" {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: "--regex 不能为空"}
	}
	re, err := regexp.Compile(raw)
	if err != nil {
		return Filter{}, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("--regex %q 不是合法的正则表达式：%v", raw, err)}
	}
	f.Regex = raw
	f.re = re
	return f, nil
}

// HasRegex 报告是否传入了 --regex。
func (f Filter) HasRegex() bool { return f.re != nil }

// ParseTimeWindow 先绝对后相对。asUntil=true 时日期取当日最后一纳秒；相对窗则 now+d。
func ParseTimeWindow(s string, asUntil bool, now time.Time) (time.Time, *Error) {
	raw := strings.TrimSpace(s)
	if raw == "" {
		return time.Time{}, &Error{Code: CodeInvalidInput, Message: "时间字面量为空"}
	}
	if t, err := ParseTimeLiteral(raw, asUntil); err == nil {
		return t, nil
	}
	d, perr := time.ParseDuration(raw)
	if perr != nil {
		return time.Time{}, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("%q: 无法解析为时间或相对窗", s)}
	}
	if d <= 0 {
		return time.Time{}, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("%q: 相对窗必须为正 duration", s)}
	}
	if asUntil {
		return now.Add(d), nil
	}
	return now.Add(-d), nil
}

// ParseTimeLiteral 解析绝对时间窗字面量。dateOnlyAsEnd=true 时 YYYY-MM-DD 取当日 UTC 最后一纳秒。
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

// Apply 按级别、时间窗、message 字面量子串与正则过滤。纯函数，零 I/O。
// 各条件取 AND。保留文件顺序，不按时间重排，也不把相邻事件拼成一条。
func Apply(events []Event, f Filter) []Event {
	out := make([]Event, 0, len(events))
	for _, ev := range events {
		if f.Match(ev) {
			out = append(out, ev)
		}
	}
	return out
}

// Match 报告单条事件是否直接命中。Apply 与流式上下文共用同一谓词。
func (f Filter) Match(ev Event) bool {
	if f.fields != nil && !f.matchEventFields(ev) {
		return false
	}
	if f.HasLevel && ev.Rank < f.MinRank {
		return false
	}
	if f.Since != nil || f.Until != nil {
		if !ev.HasTime {
			return false
		}
		if f.Since != nil && ev.Instant.Before(*f.Since) {
			return false
		}
		if f.Until != nil && ev.Instant.After(*f.Until) {
			return false
		}
	}
	if f.HasContains && !strings.Contains(ev.Message, f.Contains) {
		return false
	}
	if f.re != nil && !f.re.MatchString(ev.Message) {
		return false
	}
	return true
}

func (f Filter) LevelJSON() *string {
	if !f.HasLevel {
		return nil
	}
	s := f.LevelName
	return &s
}

func (f Filter) SinceJSON() *string {
	if f.Since == nil {
		return nil
	}
	s := formatInstant(*f.Since)
	return &s
}

func (f Filter) UntilJSON() *string {
	if f.Until == nil {
		return nil
	}
	s := formatInstant(*f.Until)
	return &s
}

// ContainsJSON 仅在传入 --contains 时非 nil，供 LogReport 用 omitempty 省略字段。
func (f Filter) ContainsJSON() *string {
	if !f.HasContains {
		return nil
	}
	s := f.Contains
	return &s
}

// RegexJSON 仅在传入 --regex 时非 nil，值为原始模式。
func (f Filter) RegexJSON() *string {
	if f.re == nil {
		return nil
	}
	s := f.Regex
	return &s
}

// Stamp 把过滤条件写进同源 LogReport。静态、空结果与 follow 都走这里。
func (f Filter) Stamp(r *LogReport) {
	if r == nil {
		return
	}
	r.Level = f.LevelJSON()
	r.Since = f.SinceJSON()
	r.Until = f.UntilJSON()
	r.Contains = f.ContainsJSON()
	r.Regex = f.RegexJSON()
	r.Fields = nil
	if f.fields != nil {
		r.Fields = f.fields.raw
	}
}

// ParsePositiveDuration 解析 --idle-timeout / --timeout。必须 > 0。
func ParsePositiveDuration(s, flag string) (time.Duration, *Error) {
	raw := strings.TrimSpace(s)
	if raw == "" {
		return 0, &Error{Code: CodeInvalidInput, Message: flag + " 不能为空"}
	}
	d, err := time.ParseDuration(raw)
	if err != nil || d <= 0 {
		return 0, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("%q: %s 必须为正 duration", s, flag)}
	}
	return d, nil
}
