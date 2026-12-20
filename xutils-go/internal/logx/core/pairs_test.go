package core

import (
	"reflect"
	"strconv"
	"strings"
	"testing"
)

func TestPairGroupLimits(t *testing.T) {
	in := Input{GroupBy: "service", GroupWith: "status"}
	s := in.NewStats(new(1))
	add := func(a, b string) *Error {
		return s.Add(Event{group: &groupKey{"string", a}, secondGroup: &groupKey{"number", b}})
	}
	for i := range maxGroups {
		if err := add("api", strconv.Itoa(i)); err != nil {
			t.Fatal(err)
		}
	}
	if err := add("api", "503"); err != nil {
		t.Fatal(err)
	}
	if err := add("web", "503"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("应拒绝第 65537 个组合，得到 %v", err)
	}
	s.Finish()
	p := s.ByPair
	if p.Distinct != maxGroups || p.Omitted != maxGroups-1 || len(p.Groups) != 1 || p.Groups[0].Count != 2 || *p.Groups[0].Values[1].Value != "503" {
		t.Fatalf("排名或限额错误 %+v", p)
	}

	s = in.NewStats(nil)
	// 每组第一列占 2 MiB 减 1 字节，第二列占 1 字节。重复组合不再计入预算。
	first := strings.Repeat("中", (maxGroupBytes/2-1)/3) + "a"
	if len(first) != maxGroupBytes/2-1 {
		t.Fatal("夹具长度不符")
	}
	for _, v := range []string{"1", "2", "1"} {
		if err := add(first, v); err != nil {
			t.Fatal(err)
		}
	}
	if err := add("", "1"); err == nil || err.Code != CodeInvalidInput || s.keyBytes != maxGroupBytes || len(s.ByPair.counts) != 2 {
		t.Fatalf("组合值字节上限错误 %v %d", err, s.keyBytes)
	}
}

func TestPairRankingMatchesFullSort(t *testing.T) {
	counts := make(map[pairKey]int)
	for i := range 512 {
		counts[pairKey{{"string", strconv.Itoa(i % 5)}, {"number", strconv.Itoa(i)}}] = 1 + i%7
	}
	all, omitted := rank(counts, nil)
	if len(all) != len(counts) || omitted != 0 {
		t.Fatal("完整排名不符")
	}
	for _, n := range []int{1, 7, 127, 128, 65536} {
		rows, omitted := rank(counts, &n)
		keep := min(n, len(all))
		for _, row := range all[keep:] {
			omitted -= row.count
		}
		if !reflect.DeepEqual(rows, all[:keep]) || omitted != 0 {
			t.Fatalf("前 %d 组或遗漏命中数与全排序不一致", n)
		}
	}
}
