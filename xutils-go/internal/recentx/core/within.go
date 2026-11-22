package core

import (
	"fmt"
	"math"
	"strconv"
	"strings"
	"time"
	"unicode"
)

// ParseRoot 规范化位置参数：0 个路径默认 "."；多于 1 个由 CLI 当用法错误；空/仅空白 → invalid_input。
func ParseRoot(args []string) (string, *Error) {
	if len(args) == 0 {
		return ".", nil
	}
	if strings.TrimSpace(args[0]) == "" || strings.ContainsRune(args[0], 0) {
		return "", &Error{Code: CodeInvalidInput, Message: FormatInvalidPath(args[0])}
	}
	return args[0], nil
}

// ParseWithin 解析 `--within` 字面量：整数 + s/m/h/d，大小写不敏感。纯函数，零 I/O。
func ParseWithin(s string) (time.Duration, *Error) {
	raw := strings.TrimSpace(s)
	if raw == "" {
		return 0, &Error{Code: CodeInvalidWithin, Message: "--within 不能为空"}
	}
	unitIdx := -1
	for i, r := range raw {
		if unicode.IsLetter(r) {
			unitIdx = i
			break
		}
	}
	if unitIdx <= 0 {
		return 0, &Error{Code: CodeInvalidWithin, Message: fmt.Sprintf("%q: --within 须为整数加 s/m/h/d", s)}
	}
	n, err := strconv.ParseInt(raw[:unitIdx], 10, 64)
	if err != nil || n < 1 {
		return 0, &Error{Code: CodeInvalidWithin, Message: fmt.Sprintf("%q: --within 整数须 ≥ 1", s)}
	}
	if unitIdx != len(raw)-1 {
		return 0, &Error{Code: CodeInvalidWithin, Message: fmt.Sprintf("%q: --within 不接受复合时长", s)}
	}
	var unit time.Duration
	switch strings.ToLower(raw[unitIdx:]) {
	case "s":
		unit = time.Second
	case "m":
		unit = time.Minute
	case "h":
		unit = time.Hour
	case "d":
		unit = 24 * time.Hour
	default:
		return 0, &Error{Code: CodeInvalidWithin, Message: fmt.Sprintf("%q: --within 单位须为 s/m/h/d", s)}
	}
	d, ok := scaleDuration(n, unit)
	if !ok {
		return 0, &Error{Code: CodeInvalidWithin, Message: fmt.Sprintf("%q: --within 超出可表示范围", s)}
	}
	return d, nil
}

// scaleDuration 把正整数乘上单位。乘积超出 time.Duration 时返回 false，避免回绕成负数或更短窗口。
func scaleDuration(n int64, unit time.Duration) (time.Duration, bool) {
	if n < 1 || unit < 1 {
		return 0, false
	}
	if n > int64(math.MaxInt64)/int64(unit) {
		return 0, false
	}
	return time.Duration(n) * unit, true
}

// ParseTop 校验 `--top` 范围 1–10000。纯函数，零 I/O。
func ParseTop(n int) *Error {
	if n < 1 || n > MaxTop {
		return &Error{Code: CodeInvalidTop, Message: fmt.Sprintf("--top 须在 1–%d 之间", MaxTop)}
	}
	return nil
}

// ParseMaxDepth 校验 `--max-depth`：0 合法（仅顶层文件），负值非法。纯函数，零 I/O。
func ParseMaxDepth(n int) *Error {
	if n < 0 {
		return &Error{Code: CodeInvalidMaxDepth, Message: fmt.Sprintf("--max-depth 不能为负值：%d", n)}
	}
	return nil
}

// ParseTimeField 解析 `--time`：只接受 mtime / atime / ctime。未知或空 → usage_error。纯函数，零 I/O。
func ParseTimeField(s string) (string, *Error) {
	raw := strings.TrimSpace(s)
	switch raw {
	case TimeMtime, TimeAtime, TimeCtime:
		return raw, nil
	default:
		return "", &Error{Code: CodeUsageError, Message: fmt.Sprintf("%q: --time 须为 mtime、atime 或 ctime", s)}
	}
}

// SelectRecent 按 now / within / top / 选用时间戳过滤并排序。纯函数，零 I/O。
func SelectRecent(files []FileEntry, now time.Time, within time.Duration, top int, field string) []FileEntry {
	if field == "" {
		field = TimeMtime
	}
	out := make([]FileEntry, 0, len(files))
	for _, f := range files {
		if within > 0 {
			// age == within 保留；未来时间戳 age 为负，同样保留。
			age := now.Sub(f.TimeOf(field))
			if age > within {
				continue
			}
		}
		out = append(out, f)
	}
	sortEntries(out, field)
	if top > 0 && len(out) > top {
		out = out[:top]
	}
	return out
}
