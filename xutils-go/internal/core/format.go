package core

import (
	"fmt"
	"math"
)

// binaryUnits 是 1024 进制的二进制单位（文档 §2.2 人类可读单位规则）。
// 索引 0 为字节，其后每级 /1024。EiB 封顶：int64 最大值约 8 EiB，够用。
var binaryUnits = []string{"B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"}

// FormatBytes 把精确字节数格式化为人类可读字符串（文档 §2.2）。规则：
//   - < 1024：整数 + 空格 + "B"，无小数（如 "0 B"、"1023 B"）。
//   - >= 1024：换算到合适单位，保留 1 位小数，四舍五入（round half away from zero）。
//   - 进位边界：某单位下四舍五入后达到 1024.0 时升入下一单位（如 1023.96 KiB → 1.0 MiB）。
//
// 该函数是纯函数，人类轨与 JSON 轨的 human 字段共用它，保证双轨同源。
func FormatBytes(b int64) string {
	if b < 1024 {
		return fmt.Sprintf("%d B", b)
	}

	f := float64(b)
	i := 0
	// 逐级缩小到 <1024 的区间；i 封顶在最后一个单位。
	for f >= 1024 && i < len(binaryUnits)-1 {
		f /= 1024
		i++
	}

	// math.Round 即 round half away from zero，符合文档要求的四舍五入口径。
	rounded := math.Round(f*10) / 10
	// 四舍五入后可能进位到 1024.0（如 1023.96 → 1024.0），升入下一单位。
	if rounded >= 1024 && i < len(binaryUnits)-1 {
		rounded /= 1024
		i++
	}
	return fmt.Sprintf("%.1f %s", rounded, binaryUnits[i])
}
