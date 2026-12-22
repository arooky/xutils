package core

import (
	"encoding/json"
	"fmt"
	"regexp"
	"strings"
	"time"
)

// Input 描述本次扫描的输入格式和顶层字面键，零值表示文本。
type Input struct {
	GroupBy      string
	GroupWith    string
	fields       *fieldQuery
	ratio        *fieldTest
	Format       string
	TimeField    string
	LevelField   string
	MessageField string
}

func (in Input) Validate(mapped bool) *Error {
	switch in.Format {
	case "text":
		if mapped {
			return &Error{Code: CodeUsageError, Message: "字段映射需要 --input-format jsonl"}
		}
	case "jsonl":
		if in.TimeField == "" || in.LevelField == "" || in.MessageField == "" || in.TimeField == in.LevelField || in.TimeField == in.MessageField || in.MessageField == in.LevelField {
			return &Error{Code: CodeInvalidInput, Message: "三个字段名必须非空且互不相同"}
		}
	default:
		return &Error{Code: CodeInvalidInput, Message: "输入格式必须为 text 或 jsonl"}
	}
	return nil
}

// time.Parse 也接受逗号小数点、单数字小时及越界偏移，这里先限定 RFC3339 的词法。
var recordTime = regexp.MustCompile(`^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?(?:Z|[+-](?:[01][0-9]|2[0-3]):[0-5][0-9])$`)

func (in Input) record(line string, lineNo int) (Event, bool, *Error) {
	if strings.TrimSpace(line) == "" {
		return Event{}, false, nil
	}
	bad := func(category string) (Event, bool, *Error) {
		return Event{}, false, &Error{Code: CodeInvalidRecord, Message: fmt.Sprintf("第 %d 行：%s", lineNo, category)}
	}
	var obj map[string]json.RawMessage
	if err := json.Unmarshal([]byte(line), &obj); err != nil || obj == nil {
		return bad("需要一个 JSON 对象")
	}
	var message *string
	if err := json.Unmarshal(obj[in.MessageField], &message); err != nil || message == nil {
		return bad("消息必须为字符串")
	}
	ev := Event{Line: lineNo, Raw: line, Message: *message, Level: LevelUnknown, Structured: true}
	if raw := obj[in.LevelField]; raw != nil && string(raw) != "null" {
		var level string
		if json.Unmarshal(raw, &level) != nil {
			return bad("级别必须为字符串或 null")
		}
		ev.Level = mustLevel(level)
	}
	ev.Rank = levelRank[ev.Level]
	if raw := obj[in.TimeField]; raw != nil && string(raw) != "null" {
		var stamp string
		if json.Unmarshal(raw, &stamp) != nil || !recordTime.MatchString(stamp) {
			return bad("时间必须为 RFC3339 字符串或 null")
		}
		instant, err := time.Parse(time.RFC3339Nano, stamp)
		if err != nil {
			return bad("无效 RFC3339 时间")
		}
		normalized := formatInstant(instant)
		ev.Timestamp = &normalized
		ev.HasTime = true
		ev.Instant = instant
	}
	if in.fields != nil {
		ev.checkedFields = in.fields
		ev.fieldMismatch = !matchFields(obj, in.fields.tests)
	}
	if in.GroupBy != "" {
		key, err := classifyGroup(obj[in.GroupBy])
		if err != nil {
			return bad("分组字段无效")
		}
		ev.group = &key
		if in.ratio != nil {
			ev.ratioMatch = matchFields(obj, []fieldTest{*in.ratio})
		}
		if in.GroupWith != "" {
			second, err := classifyGroup(obj[in.GroupWith])
			if err != nil {
				return bad("分组字段无效")
			}
			ev.secondGroup = &second
		}
	}
	return ev, true, nil
}

// ForFilter 在对象仍存在时评估字段条件，避免重新解析或把整份对象保留到窗口和暂存器。
func (in Input) ForFilter(f Filter) Input {
	in.fields = f.fields
	return in
}
