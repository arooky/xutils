package core

import (
	"strconv"
	"strings"
	"testing"
)

func TestGroupingBounds(t *testing.T) {
	top := 1
	s := NewStats("x", &top)
	add := func(key string) *Error {
		return s.Add(Event{group: &groupKey{"string", key}})
	}
	for i := 0; i < maxGroups; i++ {
		if err := add(strconv.Itoa(i)); err != nil {
			t.Fatal(err)
		}
	}
	if err := add("0"); err != nil {
		t.Fatal(err)
	}
	if err := add("extra"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("超出组数: %v", err)
	}
	if len(s.counts) != maxGroups {
		t.Fatal("超限后计数表增长")
	}
	s.Finish()
	f := s.ByField
	if f.Distinct != maxGroups || len(f.Groups) != 1 || *f.Groups[0].Value != "0" || f.Groups[0].Count != 2 || f.Omitted != maxGroups-1 {
		t.Fatalf("前一组或省略数有误: %+v", f)
	}

	s = NewStats("x", nil)
	value := strings.Repeat("字", maxGroupBytes/3) + "a"
	if len(value) != maxGroupBytes {
		t.Fatal("夹具字节数不符")
	}
	for range 2 {
		if err := add(value); err != nil {
			t.Fatal(err)
		}
	}
	if err := s.Add(Event{Role: RoleContext, group: &groupKey{"string", "context"}}); err != nil {
		t.Fatal(err)
	}
	if err := add("b"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("超出字节: %v", err)
	}
	if len(s.counts) != 1 || s.keyBytes != maxGroupBytes {
		t.Fatal("重复值或邻居被计入预算")
	}
}
