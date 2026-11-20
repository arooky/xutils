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
// 调用方保留输入字节的所有权；Extractor 只复制进 pending，不关闭任何 Reader。
type Extractor struct {
	input   Input
	pending string
	lineNo  int
	prev    *Event
	bomDone bool
}

// Extract 把整份文本切成事件。纯函数，零 I/O。
func Extract(text string) []Event {
	events, _ := (Input{}).extractLoaded(text)
	return events
}

// extractLoaded 接收已通过 Load 编码检查的内容。JSONL 首 BOM 在 Load 中只移除一次。
func (in Input) extractLoaded(text string) ([]Event, *Error) {
	ext := Extractor{input: in, bomDone: in.Format == "jsonl"}
	if in.Format != "jsonl" {
		text = strings.TrimPrefix(text, utf8BOM)
	}
	events, err := ext.Push(text)
	if err != nil {
		return nil, err
	}
	tail, err := ext.Flush()
	if err != nil {
		return nil, err
	}
	return append(events, tail...), nil
}

// Push 吃下一块文本，返回其中已凑齐换行的事件。未完成行留在缓冲。
// 块尾的 CR 先挂起，避免 CRLF 被拆到两次 Read 时变成两行。
// 行首 BOM 在字节拼齐后剥离一次；半个合法字符留到后续块，不在这里判非法。
func (x *Extractor) Push(chunk string) ([]Event, *Error) {
	if strings.IndexByte(chunk, 0) >= 0 || strings.IndexByte(x.pending, 0) >= 0 {
		return nil, &Error{Code: CodeBinaryFile, Message: "二进制文件（含 NUL）"}
	}
	x.pending += chunk
	x.stripLeadingBOM()
	return x.takeComplete()
}

func (x *Extractor) stripLeadingBOM() {
	if x.bomDone {
		return
	}
	if strings.HasPrefix(x.pending, utf8BOM) {
		x.pending = strings.TrimPrefix(x.pending, utf8BOM)
		x.bomDone = true
		return
	}
	if !strings.HasPrefix(utf8BOM, x.pending) {
		x.bomDone = true
	}
}

// Flush 把未完成的最后一行当成完整行（无结尾换行仍计入）。
func (x *Extractor) Flush() ([]Event, *Error) {
	if strings.IndexByte(x.pending, 0) >= 0 {
		return nil, &Error{Code: CodeBinaryFile, Message: "二进制文件（含 NUL）"}
	}
	x.stripLeadingBOM()
	line := strings.TrimSuffix(x.pending, "\r")
	x.pending = ""
	if line == "" {
		return nil, nil
	}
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
	s := x.pending
	holdCR := false
	if strings.HasSuffix(s, "\r") {
		s = s[:len(s)-1]
		holdCR = true
	}
	s = strings.ReplaceAll(s, "\r\n", "\n")
	s = strings.ReplaceAll(s, "\r", "\n")
	idx := strings.LastIndexByte(s, '\n')
	if idx < 0 {
		x.pending = s
		if holdCR {
			x.pending += "\r"
		}
		return nil, nil
	}
	head := s[:idx]
	x.pending = s[idx+1:]
	if holdCR {
		x.pending += "\r"
	}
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
	if x.input.Format == "jsonl" {
		return x.input.record(line, x.lineNo)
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
		// 行终止符已在切行时去掉。续行 message 原样保留缩进、尾部空格、tab 与 Unicode 空白。
		ev.Message = line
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
