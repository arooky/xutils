// Package core 是 urlx 的核心层：URI 词法解析、百分号编解码、相对引用解析、query 覆盖、可选规范化与报告数据模型。
//
// 独立于 sizex 的 internal/core 与 dnsx/exitx 的 internal/*/core。禁止依赖 cli/output。
package core

const (
	ToolName      = "urlx"
	Version       = "0.12.1"
	CommandName   = "urlx"
	CommandEncode = "encode"
	CommandDecode = "decode"
	CommandJoin   = "join"
	CommandSet    = "set"
)

const (
	ExitOK           = 0
	ExitIO           = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
)

const (
	CodeUsageError   = "usage_error"
	CodeInvalidInput = "invalid_input"
	CodeIOError      = "io_error"
)

// QueryPair 是一条保序查询项。
type QueryPair struct {
	Key   string `json:"key"`
	Value string `json:"value"`
}

// ParseReport 是 parse 的 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type ParseReport struct {
	Input       string      `json:"input"`
	Scheme      string      `json:"scheme"`
	User        string      `json:"user"`
	Password    string      `json:"password"`
	Host        string      `json:"host"`
	HostUnicode *string     `json:"host_unicode"`
	Port        string      `json:"port"`
	HostPort    string      `json:"host_port"`
	Path        string      `json:"path"`
	Opaque      string      `json:"opaque"`
	RawQuery    string      `json:"raw_query"`
	Query       []QueryPair `json:"query"`
	Fragment    string      `json:"fragment"`
	Normalized  string      `json:"normalized"`
	quietURL    string      // 仅供显式 -q 输出，不随分解报告序列化。
}

// QuietURL 保留可用于后续请求的地址；分解报告的 normalized 已遮蔽密码。
func (r *ParseReport) QuietURL() string {
	if r.quietURL != "" {
		return r.quietURL
	}
	return r.Normalized
}

// CodecReport 是 encode/decode 的 envelope.result（设计文档 §4.3）。
type CodecReport struct {
	Input      string `json:"input"`
	Output     string `json:"output"`
	OutputUTF8 *bool  `json:"output_utf8,omitempty"` // 仅 decode，false 也要输出。
	OutputHex  string `json:"output_hex,omitempty"`
}

// JoinReport 是 join 的 envelope.result（设计文档 §4.4）。
type JoinReport struct {
	Base        string  `json:"base"`
	Ref         string  `json:"ref"`
	Resolved    string  `json:"resolved"`
	HostUnicode *string `json:"host_unicode"`
}

// SetReport 是 set 的 envelope.result（设计文档 §4.5）。
type SetReport struct {
	Input       string      `json:"input"`
	Set         []QueryPair `json:"set"`
	Href        string      `json:"href"`
	HostUnicode *string     `json:"host_unicode"`
}

// Error 是 urlx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// Outcome 是一次运行的退出码、报告与顶层错误。
type Outcome struct {
	Command  string
	ExitCode int
	Report   *ParseReport
	Codec    *CodecReport
	Join     *JoinReport
	Set      *SetReport
	Err      *Error
}

// Result 返回写入 JSON envelope.result 的同源对象；失败时为 nil。
func (o Outcome) Result() any {
	if o.Set != nil {
		return o.Set
	}
	if o.Join != nil {
		return o.Join
	}
	if o.Codec != nil {
		return o.Codec
	}
	if o.Report != nil {
		return o.Report
	}
	return nil
}
