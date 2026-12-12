package core

import "testing"

// 同一事件脱离原查询再次筛选时，不能沿用上一次的字段判断。
func TestFieldReevaluation(t *testing.T) {
	first, _ := WithFields(Filter{}, []string{"service=web"})
	next, _ := WithFields(Filter{}, []string{"service=api"})
	input := Input{Format: "jsonl", MessageField: "msg", TimeField: "time", LevelField: "level"}
	ev, ok, err := input.ForFilter(first).record(`{"msg":"测试","service":"api"}`, 1)
	if err != nil || !ok || first.Match(ev) || !next.Match(ev) || !(Filter{}).Match(ev) {
		t.Fatal("字段条件未按当前查询计算")
	}
	if next.Match(Event{Raw: ev.Raw}) {
		t.Fatal("普通文本不应参与 JSONL 字段匹配")
	}
}
