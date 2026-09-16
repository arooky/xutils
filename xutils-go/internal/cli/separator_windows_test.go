//go:build windows

package cli

import (
	"bytes"
	"strconv"
	"strings"
	"testing"
)

// TestRun_PathSeparatorEcho 验证路径分隔符跨平台契约（#8）：对同一夹具分别以 '\' 与 '/' 传参，
// 退出码均 0、bytes 相同，且**顶层行回显字符串与输入逐字相同**（该断言绕开 normalizeSep，
// 只对子行归一化——顶层 Path 直接用输入串，不做分隔符归一）。
func TestRun_PathSeparatorEcho(t *testing.T) {
	tree := buildTreeFixture(t) // 含反斜杠的绝对路径
	back := tree
	fwd := strings.ReplaceAll(tree, "\\", "/")
	if back == fwd {
		t.Skip("路径不含反斜杠，无法对照，跳过")
	}

	runRaw := func(path string) (string, int) {
		var out, errb bytes.Buffer
		exit := run([]string{"--bytes", path}, &out, &errb, false, false)
		return out.String(), exit
	}

	outB, exitB := runRaw(back)
	outF, exitF := runRaw(fwd)
	if exitB != 0 || exitF != 0 {
		t.Fatalf("两种分隔符退出码均应为 0，实际 back=%d fwd=%d", exitB, exitF)
	}

	lineB := strings.TrimRight(outB, "\n")
	lineF := strings.TrimRight(outF, "\n")

	// bytes 相同（分隔符不影响统计结果）。
	if bB, bF := sizeField(t, lineB), sizeField(t, lineF); bB != bF {
		t.Errorf("bytes 应相同：back=%d fwd=%d", bB, bF)
	}
	// 顶层行回显与输入逐字相同（反斜杠/正斜杠各自原样保留）。
	if !strings.HasSuffix(lineB, "\t"+back) {
		t.Errorf("反斜杠输入应逐字回显：%q 期望以 %q 结尾", lineB, "\t"+back)
	}
	if !strings.HasSuffix(lineF, "\t"+fwd) {
		t.Errorf("正斜杠输入应逐字回显：%q 期望以 %q 结尾", lineF, "\t"+fwd)
	}
}

// sizeField 解析人类轨（--bytes）行的 size 段为整数。
func sizeField(t *testing.T, line string) int64 {
	t.Helper()
	f := strings.SplitN(line, "\t", 2)
	if len(f) != 2 {
		t.Fatalf("行格式异常（应为 size\\tpath）：%q", line)
	}
	n, err := strconv.ParseInt(f[0], 10, 64)
	if err != nil {
		t.Fatalf("size 段非整数：%q", line)
	}
	return n
}
