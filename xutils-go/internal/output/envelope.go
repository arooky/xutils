// Package output 是 sizex 的双轨输出层（对应设计文档 §7.2 的 Output 层）。
//
// human 轨与 json 轨共用 core.SizeReport 这唯一数据模型（conventions §3.1、文档 §4.2/§7），
// 禁止两套结构。stdout 只放结果数据，警告/进度/跳过提示由 cli 层写 stderr（文档 §4.2）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：C# 线 JSON 必须用 System.Text.Json 源生成
// （JsonSerializerContext，Native AOT 约束）；Go 线用标准库 encoding/json，无源生成约束，
// 但同样需 SetEscapeHTML(false) 保证非 ASCII 原样输出（文档 §5.5）。
package output

import "github.com/xutils/xutils-go/internal/core"

// Envelope 是 JSON 机器轨的顶层包装（conventions §3.2、文档 §4.1）。
// 顶层字段名为单数 result（对象），而非复数 results 数组——见文档 §4.1「定稿决策」。
// Result / Error 用指针，nil 序列化为 JSON null（成功时 error=null；致命失败时 result=null）。
type Envelope struct {
	Tool    string       `json:"tool"`
	Version string       `json:"version"`
	Command string       `json:"command"`
	OK      bool         `json:"ok"`
	Result  *Result      `json:"result"`
	Error   *ErrorObject `json:"error"`
}

// Result 是 envelope.result 对象，包裹 paths 数组（文档 §4.1/§4.2）。
type Result struct {
	Paths []*core.SizeReport `json:"paths"`
}

// ErrorObject 是 envelope.error 对象（出错时 ok=false，文档 §4.1）。
type ErrorObject struct {
	Code    string `json:"code"`
	Message string `json:"message"`
}
