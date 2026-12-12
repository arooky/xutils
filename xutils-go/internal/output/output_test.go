package output

import (
	"bytes"
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
)

// TestWriteJSON_SuccessEnvelope 验证成功 envelope：单数 result 对象包裹 paths 数组，
// tool/version/command/ok/error 字段齐备，error=null（文档 §4.1）。
func TestWriteJSON_SuccessEnvelope(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "tree", Bytes: 4600, Human: "4.5 KiB", Type: "dir", Files: 5, Dirs: 5,
			Children: []*core.SizeReport{}, Errors: []core.WalkError{}},
	}
	var buf bytes.Buffer
	if err := WriteJSON(&buf, reports, true, nil); err != nil {
		t.Fatalf("WriteJSON: %v", err)
	}
	raw := buf.String()

	// 顶层必须是单数 "result"，绝不能是复数 "results"（文档 §4.1 定稿决策）
	if !strings.Contains(raw, `"result":`) {
		t.Errorf("envelope 缺少单数 result 字段：%s", raw)
	}
	if strings.Contains(raw, `"results"`) {
		t.Errorf("envelope 不应出现复数 results：%s", raw)
	}

	var env Envelope
	if err := json.Unmarshal(buf.Bytes(), &env); err != nil {
		t.Fatalf("输出不是合法 JSON：%v", err)
	}
	if env.Tool != "sizex" || env.Version != "0.9.2" || env.Command != "sizex" {
		t.Errorf("envelope 头部错误：tool=%q version=%q command=%q", env.Tool, env.Version, env.Command)
	}
	if !env.OK || env.Error != nil {
		t.Errorf("成功时 ok 应为 true、error 应为 null，实际 ok=%v error=%v", env.OK, env.Error)
	}
	if env.Result == nil || len(env.Result.Paths) != 1 {
		t.Fatalf("result.paths 应含 1 个元素，实际 %+v", env.Result)
	}
	if env.Result.Paths[0].Bytes != 4600 {
		t.Errorf("paths[0].bytes = %d, 期望 4600", env.Result.Paths[0].Bytes)
	}
}

// TestWriteJSON_ErrorEnvelope 验证出错 envelope：result=null、ok=false、error{code,message}（文档 §4.1）。
func TestWriteJSON_ErrorEnvelope(t *testing.T) {
	var buf bytes.Buffer
	errObj := &ErrorObject{Code: core.CodeNotFound, Message: "路径不存在：nope"}
	if err := WriteJSON(&buf, nil, false, errObj); err != nil {
		t.Fatalf("WriteJSON: %v", err)
	}
	var env Envelope
	if err := json.Unmarshal(buf.Bytes(), &env); err != nil {
		t.Fatalf("输出不是合法 JSON：%v", err)
	}
	if env.OK || env.Result != nil {
		t.Errorf("致命失败时 ok 应为 false、result 应为 null，实际 ok=%v result=%v", env.OK, env.Result)
	}
	if env.Error == nil || env.Error.Code != core.CodeNotFound {
		t.Errorf("error.code 应为 not_found，实际 %+v", env.Error)
	}
}

// TestWriteJSON_NonASCIINotEscaped 验证非 ASCII（中文/emoji）与 HTML 敏感字符原样输出，
// 不转义为 \uXXXX（SetEscapeHTML(false)，文档 §5.5）。
func TestWriteJSON_NonASCIINotEscaped(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "中文/emoji-🚀/<a>&b", Bytes: 10, Human: "10 B", Type: "file", Files: 1,
			Children: []*core.SizeReport{}, Errors: []core.WalkError{}},
	}
	var buf bytes.Buffer
	if err := WriteJSON(&buf, reports, true, nil); err != nil {
		t.Fatalf("WriteJSON: %v", err)
	}
	raw := buf.String()
	if !strings.Contains(raw, "中文") || !strings.Contains(raw, "🚀") {
		t.Errorf("中文/emoji 应原样输出：%s", raw)
	}
	if !strings.Contains(raw, "<a>&b") {
		t.Errorf("HTML 敏感字符不应被转义（SetEscapeHTML(false)）：%s", raw)
	}
	if strings.Contains(raw, "\\u") {
		t.Errorf("不应出现 \\u 转义：%s", raw)
	}
}

// TestWriteJSON_PartialFailure 验证部分失败：result 保留（非 null）+ error=partial_failure（文档 §4.1）。
func TestWriteJSON_PartialFailure(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "root", Bytes: 100, Human: "100 B", Type: "dir", Files: 1, Dirs: 2,
			Children: []*core.SizeReport{},
			Errors:   []core.WalkError{{Path: "root/locked", Code: core.CodePermissionDenied, Message: "已跳过"}}},
	}
	var buf bytes.Buffer
	errObj := &ErrorObject{Code: core.CodePartialFailure, Message: "存在被跳过的子项"}
	if err := WriteJSON(&buf, reports, false, errObj); err != nil {
		t.Fatalf("WriteJSON: %v", err)
	}
	var env Envelope
	if err := json.Unmarshal(buf.Bytes(), &env); err != nil {
		t.Fatalf("输出不是合法 JSON：%v", err)
	}
	if env.OK {
		t.Error("部分失败 ok 应为 false")
	}
	if env.Result == nil || len(env.Result.Paths[0].Errors) != 1 {
		t.Errorf("部分失败 result 应保留且含 errors，实际 %+v", env.Result)
	}
	if env.Error == nil || env.Error.Code != core.CodePartialFailure {
		t.Errorf("error.code 应为 partial_failure，实际 %+v", env.Error)
	}
}

// TestWriteHuman_Default 验证人类轨默认输出「<human>\t<path>」，children 递归展开。
func TestWriteHuman_Default(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "tree", Bytes: 4600, Human: "4.5 KiB", Type: "dir",
			Children: []*core.SizeReport{
				{Path: "tree/other", Bytes: 2000, Human: "2.0 KiB", Type: "dir", Children: []*core.SizeReport{}},
				{Path: "tree/sub", Bytes: 1500, Human: "1.5 KiB", Type: "dir", Children: []*core.SizeReport{}},
			}, Errors: []core.WalkError{}},
	}
	var buf bytes.Buffer
	if err := WriteHuman(&buf, reports, HumanOptions{}); err != nil {
		t.Fatalf("WriteHuman: %v", err)
	}
	want := "4.5 KiB\ttree\n2.0 KiB\ttree/other\n1.5 KiB\ttree/sub\n"
	if buf.String() != want {
		t.Errorf("human 输出 =\n%q\n期望\n%q", buf.String(), want)
	}
	// 默认无色：不应含 ANSI 转义
	if strings.Contains(buf.String(), "\x1b[") {
		t.Error("Color=false 时不应含 ANSI 转义")
	}
}

// TestWriteHuman_Bytes 验证 --bytes 输出精确整数字节（文档 §2.2）。
func TestWriteHuman_Bytes(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "tree", Bytes: 4600, Human: "4.5 KiB", Type: "dir", Children: []*core.SizeReport{}, Errors: []core.WalkError{}},
	}
	var buf bytes.Buffer
	if err := WriteHuman(&buf, reports, HumanOptions{Bytes: true}); err != nil {
		t.Fatalf("WriteHuman: %v", err)
	}
	if buf.String() != "4600\ttree\n" {
		t.Errorf("--bytes 输出 = %q, 期望 %q", buf.String(), "4600\ttree\n")
	}
}

// TestWriteHuman_Allocated 验证 --allocated 打印 AllocatedBytes 而非 Bytes。
func TestWriteHuman_Allocated(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "tree", Bytes: 4600, AllocatedBytes: 8192, Human: "4.5 KiB", Type: "dir",
			Children: []*core.SizeReport{}, Errors: []core.WalkError{}},
	}
	var buf bytes.Buffer
	if err := WriteHuman(&buf, reports, HumanOptions{Allocated: true, Bytes: true}); err != nil {
		t.Fatalf("WriteHuman: %v", err)
	}
	if buf.String() != "8192\ttree\n" {
		t.Errorf("--allocated --bytes 输出 = %q, 期望 %q", buf.String(), "8192\ttree\n")
	}
	buf.Reset()
	if err := WriteHuman(&buf, reports, HumanOptions{Allocated: true}); err != nil {
		t.Fatalf("WriteHuman: %v", err)
	}
	if buf.String() != "8.0 KiB\ttree\n" {
		t.Errorf("--allocated 人类可读 = %q, 期望 %q", buf.String(), "8.0 KiB\ttree\n")
	}
}

// TestWriteHuman_Quiet 验证 -q 只输出顶层汇总行，抑制 children 明细（文档 §2.1）。
func TestWriteHuman_Quiet(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "tree", Bytes: 4600, Human: "4.5 KiB", Type: "dir",
			Children: []*core.SizeReport{
				{Path: "tree/sub", Bytes: 1500, Human: "1.5 KiB", Type: "dir", Children: []*core.SizeReport{}},
			}, Errors: []core.WalkError{}},
	}
	var buf bytes.Buffer
	if err := WriteHuman(&buf, reports, HumanOptions{Quiet: true}); err != nil {
		t.Fatalf("WriteHuman: %v", err)
	}
	if buf.String() != "4.5 KiB\ttree\n" {
		t.Errorf("-q 输出 = %q, 期望只含顶层行", buf.String())
	}
}

// TestWriteHuman_Color 验证着色仅在 Color=true 时出现 ANSI，且无色时信息不丢失（conventions §3.3）。
func TestWriteHuman_Color(t *testing.T) {
	reports := []*core.SizeReport{
		{Path: "tree", Bytes: 4600, Human: "4.5 KiB", Type: "dir", Children: []*core.SizeReport{}, Errors: []core.WalkError{}},
	}
	var buf bytes.Buffer
	if err := WriteHuman(&buf, reports, HumanOptions{Color: true}); err != nil {
		t.Fatalf("WriteHuman: %v", err)
	}
	if !strings.Contains(buf.String(), "\x1b[") {
		t.Error("Color=true 时应含 ANSI 转义")
	}
	// 去除 ANSI 后仍应含完整信息（size + path）
	if !strings.Contains(buf.String(), "4.5 KiB") || !strings.Contains(buf.String(), "tree") {
		t.Errorf("着色不应丢失信息：%q", buf.String())
	}
}
