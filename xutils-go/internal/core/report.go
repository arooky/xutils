// Package core 是 sizex 的统计核心层（文件系统遍历是 I/O）（对应设计文档 §7.2 的 Core 层）。
//
// 约束（文档 §7.1）：本包禁止依赖 pflag 与 internal/output，只做遍历、求和、
// 深度展开、排序、人类可读格式化与错误分类；用 error 返回值传递错误，不 panic。
// 这样核心可脱离 CLI 独立单测（conventions §6 第一层）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：C# 线用异常（PathxException/TimexException）
// 承载错误、在 Program 里 catch 转退出码；Go 线用 error 返回值向上传递，在 main 末尾
// os.Exit(退出码)。因此本包的对外失败一律以 *Error（带 machine code）返回，而非 panic。
package core

// 工具元信息常量：双轨同源，envelope 与 --version 都从这里取值，避免第二份字面量。
const (
	// ToolName 是工具名，envelope 的 tool 字段与 --version 前缀。
	ToolName = "sizex"
	// Version 是当前版本，envelope 的 version 字段与 -V/--version 输出。
	Version = "0.9.3"
	// CommandName 是 envelope 的 command 字段。sizex 为平坦式工具，command 恒等于工具名
	// （对齐 timex 惯例，文档 §4.1）。
	CommandName = "sizex"
)

// 退出码常量（严格对齐 conventions §2 与文档 §3）。
const (
	ExitOK           = 0 // 成功：所有顶层路径统计完成，无跳过项
	ExitFail         = 1 // 一般性失败/部分失败：深层子项被跳过
	ExitUsage        = 2 // 用法错误：非法 flag / --max-depth 负值 / `-` 混用 / 无 `-` 的 --read0
	ExitInvalidInput = 3 // 输入无效：空字符串路径、`--jobs n` 且 n<1 等
	ExitNotFound     = 4 // 资源不存在：顶层路径不存在
	ExitPermission   = 5 // 权限不足：顶层路径本身无权限访问
)

// machine code（对齐文档 §4.3）。这些字符串同时用于 envelope 的 error.code 与
// SizeReport.Errors[].code，双轨同源。
const (
	CodeNotFound         = "not_found"
	CodePermissionDenied = "permission_denied"
	CodeInvalidInput     = "invalid_input"
	CodeUsageError       = "usage_error"
	CodePartialFailure   = "partial_failure"
	// CodeSymlinkLoop 表示符号链接环：既用于 --follow 环检测跳过的 errors[].code，
	// 也用于顶层路径自身成环时的致命错误码（退出码 1，语义见文档 §5.3）。
	CodeSymlinkLoop = "symlink_loop"
	// CodeIOError 是统一分类器 classifyErr 的兜底码（D1/D2 新增）：涵盖 EIO/ESTALE/
	// ENAMETOOLONG/ENOTDIR 等既非「不存在」也非「权限」的 I/O 错误。它取代了修复前
	// 顶层兜底 not_found、深层兜底 permission_denied 的不一致，使顶层与深层同码。
	// 顶层致命时映射退出码 1，深层子项时跳过并计入 errors[]（退出码 1，部分失败）。
	CodeIOError = "io_error"
	// CodeMaxVisitedExceeded 表示 --max-visited 限制已触发：-L 模式下 visited 目录总数
	// 超出上限，跳过该子树并计入 errors[]（退出码 1，部分失败）。
	CodeMaxVisitedExceeded = "max_visited_exceeded"
)

// Error 是 core 对外返回的结构化错误，携带 machine code 与人类可读消息。
// cli 层据 Code 映射退出码，output 层据 Code/Message 填充 envelope.error。
type Error struct {
	Code    string
	Message string
}

// Error 实现 error 接口，返回人类可读消息（与写入 stderr / envelope 的消息同源）。
func (e *Error) Error() string { return e.Message }

// ExitCode 把 machine code 映射为进程退出码（文档 §3、固化决策 D1）。
// 映射：not_found→4、permission_denied→5、invalid_input→3、usage_error→2；
// symlink_loop→1、io_error→1、partial_failure→1（均属「一般性/部分失败」）。
func (e *Error) ExitCode() int {
	switch e.Code {
	case CodeNotFound:
		return ExitNotFound
	case CodePermissionDenied:
		return ExitPermission
	case CodeInvalidInput:
		return ExitInvalidInput
	case CodeUsageError:
		return ExitUsage
	case CodeSymlinkLoop, CodeIOError, CodePartialFailure:
		return ExitFail
	default:
		return ExitFail
	}
}

// WalkError 记录遍历过程中被跳过的子项（深层无权限/出错/环），进入 SizeReport.Errors。
type WalkError struct {
	Path    string `json:"path"`
	Code    string `json:"code"`
	Message string `json:"message"`
}

// SizeReport 是双轨同源的唯一数据模型（conventions §3.1、文档 §4.2）。
// human 轨与 json 轨都从它出发渲染，禁止两套结构（文档 §4.2、§7）。
//
// JSON tag 一律 snake_case，字段顺序即 envelope.result.paths[] 元素的序列化顺序。
// Children 与 Errors 恒非 nil（无内容时为 []），保证 JSON 输出 [] 而非 null，
// 与文档 §4.2「默认 []」一致。
type SizeReport struct {
	Path             string          `json:"path"`
	Bytes            int64           `json:"bytes"`             // 精确逻辑字节数（apparent size），JSON 轨恒为整数
	AllocatedBytes   int64           `json:"allocated_bytes"`   // 磁盘占用（allocated size，§5.2）；JSON 轨始终输出
	Human            string          `json:"human"`             // 人类可读形式，与缺省人类轨同源（按 bytes 格式化）
	Type             string          `json:"type"`              // "file" | "dir" | "symlink"
	Files            int64           `json:"files"`             // 子树内文件数（type=file 时为 1）
	Dirs             int64           `json:"dirs"`              // 子树内目录数（type=dir 时含自身）
	HardlinksDeduped int64           `json:"hardlinks_deduped"` // v0.4：因 --dedupe-hardlinks 未计入体积的额外硬链接次数；未开启时为 0
	Children         []*SizeReport   `json:"children"`
	Errors           []WalkError     `json:"errors"`
	TopFiles         *TopFilesReport `json:"top_files,omitempty"` // 仅启用时出现在顶层路径
}

// resultType 常量，避免散落的字符串字面量。
const (
	TypeFile    = "file"
	TypeDir     = "dir"
	TypeSymlink = "symlink"
)
