package core

import (
	"math"
	"strconv"
	"strings"
	"testing"
)

func TestRatioPercent(t *testing.T) {
	for _, tc := range []struct {
		n, total int
		want     float64
	}{
		{0, 1, 0}, {1, 32, 3.13}, {1, 3, 33.33}, {2, 3, 66.67},
		{1, 20000, 0.01}, {1, 20001, 0}, {math.MaxInt, math.MaxInt, 100},
	} {
		if got := ratioPercent(tc.n, tc.total); got != tc.want {
			t.Errorf("%d/%d 得到 %g，预期 %g", tc.n, tc.total, got, tc.want)
		}
	}
}

func TestRatioGroupBudget(t *testing.T) {
	in := Input{GroupBy: "service"}
	if err := in.SetRatioField("status=503"); err != nil {
		t.Fatal(err)
	}
	s := in.NewStats(new(1))
	for i := range maxGroups {
		if err := s.Add(Event{group: &groupKey{"string", strconv.Itoa(i)}, ratioMatch: true}); err != nil {
			t.Fatal(err)
		}
	}
	ev := Event{group: &groupKey{"string", "0"}}
	if err := s.Add(ev); err != nil {
		t.Fatal(err)
	}
	ev.Role, ev.ratioMatch = RoleContext, true
	if err := s.Add(ev); err != nil {
		t.Fatal(err)
	}
	if err := s.Add(Event{group: &groupKey{"string", "extra"}, ratioMatch: true}); err == nil || err.Code != CodeInvalidInput || len(s.ratioCounts) != maxGroups {
		t.Fatalf("超限后分子表有误 %d %v", len(s.ratioCounts), err)
	}
	s.Finish()
	g := s.ByField.Groups[0]
	if g.Count != 2 || g.RatioCount != 1 || g.RatioPct != 50 || s.ByField.Omitted != maxGroups-1 || s.ratioCounts != nil {
		t.Fatalf("前一组或省略数有误 %+v", s.ByField)
	}
}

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
