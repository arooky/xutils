// Package core 是 dnsx 的核心层：名字与类型解析、一次 DNS 查找与 LookupReport 数据模型。
//
// 独立于 portcheck/waitx/retryx/sizex 的 internal 包。禁止依赖 cli/output；
// 系统通道通过 LookupFunc 注入，--server 通道走报文或 ExchangeFunc。
package core

import "time"

const (
	ToolName    = "dnsx"
	Version     = "0.12.1"
	CommandName = "dnsx"
)

const (
	ExitOK           = 0
	ExitNo           = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitNotFound     = 4
	ExitTimeout      = 124
	ExitInterrupted  = 130
	ExitSigTerm      = 143
)

const (
	CodeNotFound     = "not_found"
	CodeNoRecords    = "no_records"
	CodeLookupFailed = "lookup_failed"
	CodeMismatch     = "mismatch"
	CodeTimeout      = "timeout"
	CodeUsageError   = "usage_error"
	CodeInvalidInput = "invalid_input"
	CodeIOError      = "io_error"
)

const DefaultTimeout = 5 * time.Second

// Record 是一条 DNS 记录。
// A/AAAA 的 Value 是 IP；MX 为 "<preference> <host>"；TXT 为文本；NS 为 host；CNAME 为目标名；PTR 为目标域名。
// SOA 的 Value 为规范 RDATA 一行；另有 mname/rname/serial/refresh/retry/expire/minimum。
// TTL 仅 --ttl 且 --server 通道填写（秒）；未开 flag 或系统通道为 nil，JSON 省略。
type Record struct {
	Type    string  `json:"type"`
	Value   string  `json:"value"`
	TTL     *uint32 `json:"ttl,omitempty"`
	MName   string  `json:"mname,omitempty"`
	RName   string  `json:"rname,omitempty"`
	Serial  *uint32 `json:"serial,omitempty"`
	Refresh *uint32 `json:"refresh,omitempty"`
	Retry   *uint32 `json:"retry,omitempty"`
	Expire  *uint32 `json:"expire,omitempty"`
	Minimum *uint32 `json:"minimum,omitempty"`
}

// SOAData 是一条 SOA 权威记录（系统通道注入与默认实现共用）。
type SOAData struct {
	MName   string
	RName   string
	Serial  uint32
	Refresh uint32
	Retry   uint32
	Expire  uint32
	Minimum uint32
}

// Attempt 是 --repeat 的一次查询（设计文档 §4.2 attempts[]）。
type Attempt struct {
	Records []Record `json:"records"`
}

// LookupReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type LookupReport struct {
	history   *recordStore
	Name      string    `json:"name"`
	Types     []string  `json:"types"`
	Records   []Record  `json:"records"`
	ElapsedMs float64   `json:"elapsed_ms"`
	TimeoutMs float64   `json:"timeout_ms"`
	Server    string    `json:"server,omitempty"`
	System    *[]Record `json:"system,omitempty"`   // 仅 --compare-system；指针以便空切片仍序列化
	Attempts  []Attempt `json:"attempts,omitempty"` // 仅 --repeat；长度 n
	Match     *bool     `json:"match,omitempty"`    // --compare-system 或 --repeat
	CNAME     *[]string `json:"cname,omitempty"`    // 仅 --cname 且 A/AAAA + --server；指针以便空切片仍序列化
}

// Error 是 dnsx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// DurationMs 把 duration 转为毫秒浮点。
func DurationMs(d time.Duration) float64 {
	return float64(d) / float64(time.Millisecond)
}
