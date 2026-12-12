package core

import (
	"encoding/json"
	"strings"
	"testing"
	"unicode/utf8"
)

// 用独立的通用解码器核对消息、重复键和空白行。允许字符串时间因格式不合法被拒绝。
func FuzzJSONLRecord(f *testing.F) {
	for _, s := range []string{"", "  ", "null", "[]", "{}", `{"msg":1}`, `{"msg":null}`,
		`{"msg":"中文\n\u0000"}`, `{"msg":"a","msg":"b","n":1e9999}`, `{"msg":[],"msg":""}`,
		`{"msg":"x"}{}`, `{"msg":"x","level":false}`, `{"time":"bad","msg":"x"}`} {
		f.Add(s)
	}
	in := Input{Format: "jsonl", MessageField: "msg", TimeField: "time", LevelField: "level"}
	f.Fuzz(func(t *testing.T, line string) {
		if len(line) > 32768 || !utf8.ValidString(line) || strings.ContainsAny(line, "\r\n\x00") {
			return // 物理分行、编码与 NUL 拒绝由上一层负责
		}
		ev, ok, err := in.record(line, 17)
		if strings.TrimSpace(line) == "" {
			if ok || err != nil {
				t.Fatal("空行应被忽略")
			}
			return
		}
		var obj map[string]any
		d := json.NewDecoder(strings.NewReader(line))
		d.UseNumber()
		valid := json.Valid([]byte(line)) && d.Decode(&obj) == nil
		msg, isString := obj["msg"].(string)
		_, levelString := obj["level"].(string)
		_, timeString := obj["time"].(string)
		required := valid && isString && (obj["level"] == nil || levelString) && (obj["time"] == nil || timeString)
		if err != nil {
			if ok || err.Code != CodeInvalidRecord || (required && obj["time"] == nil) {
				t.Fatalf("错误分类不一致，%v", err)
			}
			return
		}
		if !ok || !required || ev.Raw != line || ev.Message != msg || ev.Line != 17 || !ev.Structured || ev.HasTime != timeString {
			t.Fatalf("记录与对象不一致，%+v", ev)
		}
	})
}
