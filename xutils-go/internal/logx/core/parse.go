package core

import (
	"fmt"
	"regexp"
	"strings"
	"time"
	"unicode"
)

var tsHyphenRe = regexp.MustCompile(`^(\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})?)`)
var tsSlashRe = regexp.MustCompile(`^(\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2}(?:\.\d+)?)`)
var levelTokenRe = regexp.MustCompile(`(?i)^(TRACE|DEBUG|INFO|WARN(?:ING)?|ERR(?:OR)?|FATAL|CRITICAL|PANIC)\b`)
var levelBracketRe = regexp.MustCompile(`(?i)^\[(\s*)(TRACE|DEBUG|INFO|WARN(?:ING)?|ERR(?:OR)?|FATAL|CRITICAL|PANIC)(\s*)\]`)

var hyphenLayouts = []string{
	time.RFC3339Nano,
	time.RFC3339,
	"2006-01-02 15:04:05.999999999Z07:00",
	"2006-01-02 15:04:05Z07:00",
	"2006-01-02T15:04:05.999999999Z07:00",
	"2006-01-02 15:04:05.999999999",
	"2006-01-02 15:04:05",
	"2006-01-02T15:04:05.999999999",
	"2006-01-02T15:04:05",
}

var slashLayouts = []string{
	"2006/01/02 15:04:05.999999999",
	"2006/01/02 15:04:05",
}

var levelAlias = map[string]string{
	"trace":    LevelTrace,
	"debug":    LevelDebug,
	"info":     LevelInfo,
	"warn":     LevelWarn,
	"warning":  LevelWarn,
	"err":      LevelError,
	"error":    LevelError,
	"fatal":    LevelFatal,
	"critical": LevelFatal,
	"panic":    LevelFatal,
}

var levelRank = map[string]int{
	LevelTrace:   0,
	LevelDebug:   1,
	LevelInfo:    2,
	LevelWarn:    3,
	LevelError:   4,
	LevelFatal:   5,
	LevelUnknown: -1,
}

// Extract 把整份文本切成事件。纯函数，零 I/O。
func Extract(text string) []Event {
	text = strings.TrimPrefix(text, "\ufeff")
	lines := splitLines(text)
	out := make([]Event, 0, len(lines))
	var prev *Event
	for i, line := range lines {
		if line == "" {
			continue
		}
		ev := parseLine(line, prev, i+1)
		out = append(out, ev)
		prev = &out[len(out)-1]
	}
	return out
}

func splitLines(s string) []string {
	if s == "" {
		return nil
	}
	s = strings.ReplaceAll(s, "\r\n", "\n")
	s = strings.ReplaceAll(s, "\r", "\n")
	parts := strings.Split(s, "\n")
	if len(parts) > 0 && parts[len(parts)-1] == "" {
		parts = parts[:len(parts)-1]
	}
	return parts
}

func parseLine(line string, prev *Event, lineNo int) Event {
	ev := Event{
		Line:  lineNo,
		Raw:   line,
		Level: LevelUnknown,
		Rank:  levelRank[LevelUnknown],
	}

	if isContinuation(line) && prev != nil {
		ev.Timestamp = prev.Timestamp
		ev.Level = prev.Level
		ev.Instant = prev.Instant
		ev.HasTime = prev.HasTime
		ev.Rank = prev.Rank
		ev.Message = strings.TrimRightFunc(line, unicode.IsSpace)
		return ev
	}

	rest := line
	if rawTS, instant, ok := takeTimestamp(line); ok {
		ev.HasTime = true
		ev.Instant = instant
		stamp := formatInstant(instant)
		ev.Timestamp = &stamp
		rest = strings.TrimLeft(line[len(rawTS):], " \t")
	} else {
		rest = strings.TrimLeft(line, " \t")
	}

	level, msg := extractLevel(rest)
	ev.Level = level
	ev.Rank = levelRank[level]
	ev.Message = msg
	return ev
}

func isContinuation(line string) bool {
	if line == "" {
		return false
	}
	r := []rune(line)[0]
	return r == ' ' || r == '\t'
}

func takeTimestamp(line string) (raw string, instant time.Time, ok bool) {
	if m := tsHyphenRe.FindStringSubmatch(line); len(m) == 2 {
		if t, parsed := parseLayouts(m[1], hyphenLayouts); parsed {
			return m[1], t, true
		}
	}
	if m := tsSlashRe.FindStringSubmatch(line); len(m) == 2 {
		if t, parsed := parseLayouts(m[1], slashLayouts); parsed {
			return m[1], t, true
		}
	}
	return "", time.Time{}, false
}

func parseLayouts(s string, layouts []string) (time.Time, bool) {
	for _, layout := range layouts {
		if t, err := time.ParseInLocation(layout, s, time.UTC); err == nil {
			return t, true
		}
	}
	return time.Time{}, false
}

func extractLevel(s string) (level, message string) {
	s = strings.TrimRightFunc(s, unicode.IsSpace)
	if s == "" {
		return LevelUnknown, ""
	}
	if m := levelBracketRe.FindStringSubmatch(s); m != nil {
		return mustLevel(m[2]), strings.TrimLeft(s[len(m[0]):], " \t")
	}
	if m := levelTokenRe.FindStringSubmatch(s); m != nil {
		rest := strings.TrimLeft(s[len(m[0]):], " \t:")
		return mustLevel(m[1]), rest
	}
	return LevelUnknown, s
}

func mustLevel(s string) string {
	n, _, err := CanonicalLevel(s)
	if err != nil {
		return LevelUnknown
	}
	return n
}

// CanonicalLevel 把用户或日志里的级别词规范成 canonical + rank。
func CanonicalLevel(s string) (string, int, *Error) {
	key := strings.ToLower(strings.TrimSpace(s))
	if key == "" {
		return "", 0, &Error{Code: CodeInvalidInput, Message: "--level 不能为空"}
	}
	canon, ok := levelAlias[key]
	if !ok {
		return "", 0, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("%q: 无法识别的级别", s)}
	}
	return canon, levelRank[canon], nil
}

func formatInstant(t time.Time) string {
	return t.Format(time.RFC3339Nano)
}
