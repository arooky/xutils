package core

import "testing"

// TestFormatBytes 覆盖人类可读格式化的边界（文档 §8.1）：
// 0 / 1023 / 1024 / KiB / MiB / GiB 进位，以及四舍五入 half away from zero。
func TestFormatBytes(t *testing.T) {
	cases := []struct {
		name  string
		bytes int64
		want  string
	}{
		{"零", 0, "0 B"},
		{"单字节", 1, "1 B"},
		{"KiB下界前一字节", 1023, "1023 B"},
		{"恰好1KiB", 1024, "1.0 KiB"},
		{"1.5KiB", 1536, "1.5 KiB"},
		{"恰好1MiB", 1024 * 1024, "1.0 MiB"},
		{"恰好1GiB", 1024 * 1024 * 1024, "1.0 GiB"},
		{"恰好1TiB", 1024 * 1024 * 1024 * 1024, "1.0 TiB"},
		// 四舍五入 half away from zero：1280/1024=1.25 → 1.3（而非 banker's rounding 的 1.2）
		{"半数进位远离零", 1280, "1.3 KiB"},
		// 进位边界：1GiB-1 在 MiB 单位下四舍五入达 1024.0，升入 GiB
		{"GiB进位边界", 1024*1024*1024 - 1, "1.0 GiB"},
		// 进位边界：1MiB-1 在 KiB 单位下四舍五入达 1024.0，升入 MiB
		{"MiB进位边界", 1024*1024 - 1, "1.0 MiB"},
		// 文档 §2.4 示例所用夹具量级
		{"示例4600字节", 4600, "4.5 KiB"},
		{"示例2000字节", 2000, "2.0 KiB"},
		{"示例1500字节", 1500, "1.5 KiB"},
		{"示例800字节", 800, "800 B"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			if got := FormatBytes(c.bytes); got != c.want {
				t.Errorf("FormatBytes(%d) = %q, 期望 %q", c.bytes, got, c.want)
			}
		})
	}
}

// TestFormatBytesNoDecimalBelow1024 确认 <1024 时不出现小数（文档 §2.2）。
func TestFormatBytesNoDecimalBelow1024(t *testing.T) {
	for b := int64(0); b < 1024; b += 101 {
		got := FormatBytes(b)
		if len(got) < 3 || got[len(got)-2:] != " B" {
			t.Errorf("FormatBytes(%d) = %q, 期望以 ' B' 结尾", b, got)
		}
		// 不应含小数点
		for _, r := range got {
			if r == '.' {
				t.Errorf("FormatBytes(%d) = %q, <1024 不应含小数", b, got)
			}
		}
	}
}
