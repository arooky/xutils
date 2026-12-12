package core

import (
	"regexp"
	"time"
)

// Bounds 表示左闭右开的时刻范围。仅日期的结束点已换成下一日的本地零点。
type Bounds struct{ Since, Until *time.Time }

func (b Bounds) contains(stamp time.Time) bool {
	return (b.Since == nil || !stamp.Before(*b.Since)) && (b.Until == nil || stamp.Before(*b.Until))
}

var absoluteTime = regexp.MustCompile(`^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,9})?(?:Z|[+-](?:[01]\d|2[0-3]):[0-5]\d)$`)

func ParseBounds(since, until string, hasSince, hasUntil bool, now time.Time) (Bounds, *Error) {
	var b Bounds
	var e *Error
	if hasSince {
		b.Since, e = endpoint(since, false, now)
		if e != nil {
			return Bounds{}, e
		}
	}
	if hasUntil {
		b.Until, e = endpoint(until, true, now)
		if e != nil {
			return Bounds{}, e
		}
	}
	if b.Since != nil && b.Until != nil && !b.Since.Before(*b.Until) {
		return Bounds{}, &Error{Code: "invalid_time_range", Message: "起点必须早于结束边界，跨午夜请指定完整时间戳"}
	}
	return b, nil
}

func endpoint(raw string, upper bool, now time.Time) (*time.Time, *Error) {
	name := "--since"
	if upper {
		name = "--until"
	}
	invalid := &Error{Code: "invalid_time_range", Message: name + " 需要有效且唯一的本地日期、时分、时分秒或带时区的 RFC3339 时间戳"}
	if absoluteTime.MatchString(raw) {
		value, err := time.Parse(time.RFC3339Nano, raw)
		if err != nil {
			return nil, invalid
		}
		return &value, nil
	}

	// 先在无夏令时的日历上运算，再验证目标时区是否存在且唯一。
	var civil time.Time
	var err error
	switch len(raw) {
	case len(time.DateOnly):
		civil, err = time.Parse(time.DateOnly, raw)
		if upper && err == nil {
			if _, e := localInstant(civil, now.Location(), invalid); e != nil {
				return nil, invalid
			}
			civil = civil.AddDate(0, 0, 1)
		}
	case 5, 8:
		layout := "15:04"
		if len(raw) == 8 {
			layout = time.TimeOnly
		}
		civil, err = time.Parse(time.DateOnly+" "+layout, now.Format(time.DateOnly)+" "+raw)
	default:
		return nil, invalid
	}
	if err != nil || civil.Year() > 9999 {
		return nil, invalid
	}
	return localInstant(civil, now.Location(), invalid)
}

func localInstant(civil time.Time, zone *time.Location, invalid *Error) (*time.Time, *Error) {
	value := time.Date(civil.Year(), civil.Month(), civil.Day(), civil.Hour(), civil.Minute(), civil.Second(), 0, zone)
	if value.Format(time.DateTime) != civil.Format(time.DateTime) {
		return nil, invalid
	}
	// 回拨时一个墙钟时刻可能指向两个瞬间，检查相邻时区段的偏移。
	start, end := value.ZoneBounds()
	_, off := value.Zone()
	for i, edge := range []time.Time{start, end} {
		if edge.IsZero() {
			continue
		}
		if i == 0 {
			edge = edge.Add(-time.Second)
		}
		_, adj := edge.Zone()
		if adj != off && value.Add(time.Duration(off-adj)*time.Second).Format(time.DateTime) == civil.Format(time.DateTime) {
			return nil, invalid
		}
	}
	return &value, nil
}
