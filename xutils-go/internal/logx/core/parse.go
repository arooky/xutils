package core

import (
	"fmt"
	"regexp"
	"strings"
	"time"
	"unicode"
	"unicode/utf8"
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

// Extractor 按块增量抽事件（跟随增长用）。零 I/O。
type Extractor struct {
	pending string
	lineNo  int
	prev    *Event
}

// Extract 把整份文本切成事件。纯函数，零 I/O。
func Extract(text string) []Event {
	text = strings.TrimPrefix(text, utf8BOM)
	var x Extractor
	out, _ := x.Push(text)
	fl, _ := x.Flush()
	return append(out, fl...)
}

// Push 吃下一块文本，返回其中已凑齐换行的事件。未完成行留在缓冲。
func (x *Extractor) Push(chunk string) ([]Event, *Error) {
	if strings.IndexByte(chunk, 0) >= 0 || strings.IndexByte(x.pending, 0) >= 0 {
		return nil, &Error{Code: CodeBinaryFile, Message: "二进制文件（含 NUL）"}
	}
	x.pending += chunk
	return x.takeComplete()
}

// Flush 把未完成的最后一行当成完整行（无结尾换行仍计入）。
func (x *Extractor) Flush() ([]Event, *Error) {
	if x.pending == "" {
		return nil, nil
	}
	if strings.IndexByte(x.pending, 0) >= 0 {
		return nil, &Error{Code: CodeBinaryFile, Message: "二进制文件（含 NUL）"}
	}
	line := x.pending
	x.pending = ""
	ev, ok, err := x.emitLine(line)
	if err != nil {
		return nil, err
	}
	if !ok {
		return nil, nil
	}
	return []Event{ev}, nil
}

func (x *Extractor) takeComplete() ([]Event, *Error) {
	s := strings.ReplaceAll(x.pending, "\r\n", "\n")
	s = strings.ReplaceAll(s, "\r", "\n")
	idx := strings.LastIndexByte(s, '\n')
	if idx < 0 {
		x.pending = s
		return nil, nil
	}
	head := s[:idx]
	x.pending = s[idx+1:]
	parts := strings.Split(head, "\n")
	out := make([]Event, 0, len(parts))
	for _, line := range parts {
		ev, ok, err := x.emitLine(line)
		if err != nil {
			return out, err
		}
		if ok {
			out = append(out, ev)
		}
	}
	return out, nil
}

func (x *Extractor) emitLine(line string) (Event, bool, *Error) {
	x.lineNo++
	if !utf8.ValidString(line) {
		return Event{}, false, &Error{Code: CodeInvalidEncoding, Message: "非法 UTF-8"}
	}
	if line == "" {
		return Event{}, false, nil
	}
	ev := parseLine(line, x.prev, x.lineNo)
	cp := ev
	x.prev = &cp
	return ev, true, nil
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
