package output

import (
	"bytes"
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
)

func TestTopFiles_HumanEscapingAndExactIntegers(t *testing.T) {
	r := &core.SizeReport{Path: "root", Type: "dir", Bytes: 1<<60 + 1, Human: core.FormatBytes(1<<60 + 1), Children: []*core.SizeReport{{Path: "root/sub", Bytes: 9, Human: "9 B"}}, Errors: []core.WalkError{}, TopFiles: &core.TopFilesReport{Limit: 4, RankBy: "allocated", Entries: []core.FileEntry{
		{Path: "中文 空格/a\nb\tc\x1bd", Bytes: 1<<60 + 1, AllocatedBytes: 1<<60 + 3},
		{Path: "plain/中文 空格", Bytes: 0, AllocatedBytes: 0},
		{Path: "root/line\u2028separator", Bytes: 3, AllocatedBytes: 4},
	}}}
	var out bytes.Buffer
	if err := WriteHuman(&out, []*core.SizeReport{r}, HumanOptions{Bytes: true}); err != nil {
		t.Fatal(err)
	}
	raw := out.String()
	if !strings.Contains(raw, "1152921504606846977\t1152921504606846979") {
		t.Fatalf("精确整数被浮点舍入：%s", raw)
	}
	if !strings.Contains(raw, "\\n") || !strings.Contains(raw, "\\t") || !strings.Contains(raw, "\\x1b") || strings.Contains(raw, "\x1b") || strings.Contains(raw, "\u2028") {
		t.Fatalf("榜单控制字符未安全转义：%q", raw)
	}
	if !strings.Contains(raw, "中文 空格") || !strings.Contains(raw, "plain/中文 空格") {
		t.Fatal("普通中文空格路径应可读")
	}
	summary := strings.Index(raw, "\troot\n")
	child := strings.Index(raw, "\troot/sub\n")
	ranking := strings.Index(raw, "排序指标")
	if summary < 0 || child < summary || ranking < child || !strings.Contains(raw, "allocated_bytes") {
		t.Fatalf("须先原汇总及小计，后双指标榜单：%s", raw)
	}
	out.Reset()
	if err := WriteHuman(&out, []*core.SizeReport{r}, HumanOptions{}); err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(out.String(), "EiB") {
		t.Fatalf("默认人类可读单位丢失：%s", out.String())
	}
	out.Reset()
	if err := WriteHuman(&out, []*core.SizeReport{r}, HumanOptions{Quiet: true, Bytes: true}); err != nil {
		t.Fatal(err)
	}
	if out.String() != "1152921504606846977\troot\n" {
		t.Fatalf("quiet 必须仅顶层汇总：%q", out.String())
	}
	out.Reset()
	if err := WriteJSON(&out, []*core.SizeReport{r}, true, nil); err != nil {
		t.Fatal(err)
	}
	var decoded Envelope
	if err := json.Unmarshal(out.Bytes(), &decoded); err != nil {
		t.Fatal(err)
	}
	entries := decoded.Result.Paths[0].TopFiles.Entries
	if entries[0].Path != r.TopFiles.Entries[0].Path || entries[0].Bytes != 1<<60+1 || entries[0].AllocatedBytes != 1<<60+3 {
		t.Fatal("JSON 须保留模型原字符串与精确整数")
	}
}
