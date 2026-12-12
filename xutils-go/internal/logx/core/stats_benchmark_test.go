package core

import (
	"strconv"
	"testing"
)

// 单独测量精确计数完成后的排名开销，避免把解析和文件 I/O 计入。
func BenchmarkStatsFinish(b *testing.B) {
	counts := make(map[groupKey]int, maxGroups)
	for i := range maxGroups {
		counts[groupKey{"string", strconv.Itoa(i)}] = i%113 + 1
	}
	for _, n := range []int{10, 1024, maxGroups} {
		b.Run(strconv.Itoa(n), func(b *testing.B) {
			b.ReportAllocs()
			for b.Loop() {
				s := Stats{ByField: &FieldStats{Top: &n}, counts: counts}
				s.Finish()
				if len(s.ByField.Groups) != n {
					b.Fatal("排名数量错误")
				}
			}
		})
	}
}
