package core

// catalogEntry 是离线小表的一行（设计文档 §2.2；v0.2 不扩表）。
type catalogEntry struct {
	bits    uint32
	domain  string
	name    string
	meaning string
}

var catalog = []catalogEntry{
	// POSIX/shell
	{0, DomainPOSIX, "success", "成功。"},
	{1, DomainPOSIX, "general_error", "一般性错误（结果为否）。"},
	{2, DomainPOSIX, "misuse_of_shell_builtin", "用法错误（shell 内建误用）。"},
	{124, DomainPOSIX, "timeout", "超时（对齐 GNU timeout）。"},
	{126, DomainPOSIX, "command_not_executable", "找到命令但无法执行。"},
	{127, DomainPOSIX, "command_not_found", "命令未找到。"},
	{128, DomainPOSIX, "invalid_exit_argument", "无效的 exit 参数。"},
	{130, DomainPOSIX, "SIGINT", "按 Shell 约定可表示 SIGINT（Ctrl+C，信号 2），仅凭数字无法确认。"},
	{137, DomainPOSIX, "SIGKILL", "按 Shell 约定可表示 SIGKILL（信号 9），仅凭数字无法确认。"},
	{139, DomainPOSIX, "SIGSEGV", "按 Shell 约定可表示 SIGSEGV（信号 11），仅凭数字无法确认。"},
	{143, DomainPOSIX, "SIGTERM", "按 Shell 约定可表示 SIGTERM（信号 15），仅凭数字无法确认。"},
	{255, DomainPOSIX, "out_of_range", "退出码超出范围（常为 -1 截断为 8 位）。"},

	// Win32（一小撮；9009 是 cmd.exe 惯例，不是 winerror.h 官方码）
	{0, DomainWin32, "ERROR_SUCCESS", "操作成功完成。"},
	{1, DomainWin32, "ERROR_INVALID_FUNCTION", "不正确的函数。"},
	{2, DomainWin32, "ERROR_FILE_NOT_FOUND", "系统找不到指定的文件。"},
	{3, DomainWin32, "ERROR_PATH_NOT_FOUND", "系统找不到指定的路径。"},
	{5, DomainWin32, "ERROR_ACCESS_DENIED", "拒绝访问。"},
	{6, DomainWin32, "ERROR_INVALID_HANDLE", "句柄无效。"},
	{32, DomainWin32, "ERROR_SHARING_VIOLATION", "另一个程序正在使用此文件，进程无法访问。"},
	{87, DomainWin32, "ERROR_INVALID_PARAMETER", "参数错误。"},
	{183, DomainWin32, "ERROR_ALREADY_EXISTS", "当文件已存在时，无法创建该文件。"},
	{267, DomainWin32, "ERROR_DIRECTORY", "目录名无效。"},
	{1223, DomainWin32, "ERROR_CANCELLED", "操作已被用户取消。"},
	{9009, DomainWin32, "CMD_COMMAND_NOT_FOUND", "cmd.exe 找不到命令（批处理常见惯例，不是 winerror.h 官方码）。"},

	// NTSTATUS
	{0x00000000, DomainNTStatus, "STATUS_SUCCESS", "操作成功。"},
	{0xC0000001, DomainNTStatus, "STATUS_UNSUCCESSFUL", "操作失败。"},
	{0xC0000005, DomainNTStatus, "STATUS_ACCESS_VIOLATION", "进程试图读写无效内存。"},
	{0xC0000008, DomainNTStatus, "STATUS_INVALID_HANDLE", "句柄无效。"},
	{0xC0000017, DomainNTStatus, "STATUS_NO_MEMORY", "虚拟内存不足。"},
	{0xC0000022, DomainNTStatus, "STATUS_ACCESS_DENIED", "拒绝访问。"},
	{0xC0000034, DomainNTStatus, "STATUS_OBJECT_NAME_NOT_FOUND", "对象名未找到。"},
	{0xC000013A, DomainNTStatus, "STATUS_CONTROL_C_EXIT", "进程被 Ctrl+C 中断。"},
	{0xC0000135, DomainNTStatus, "STATUS_DLL_NOT_FOUND", "找不到所需的 DLL。"},
	{0xC0000142, DomainNTStatus, "STATUS_DLL_INIT_FAILED", "DLL 初始化例程失败。"},
	{0xC0000409, DomainNTStatus, "STATUS_STACK_BUFFER_OVERRUN", "安全检查发现栈缓冲区溢出。"},
	{0x80000003, DomainNTStatus, "STATUS_BREAKPOINT", "遇到断点。"},
	{0x80000004, DomainNTStatus, "STATUS_SINGLE_STEP", "单步执行陷阱。"},
}

// POSIX 128+n 合成用的信号名（n=1..31）。空字符串表示只用 signal_<n>。
var posixSignals = [32]string{
	1:  "SIGHUP",
	2:  "SIGINT",
	3:  "SIGQUIT",
	4:  "SIGILL",
	5:  "SIGTRAP",
	6:  "SIGABRT",
	7:  "SIGBUS",
	8:  "SIGFPE",
	9:  "SIGKILL",
	10: "SIGUSR1",
	11: "SIGSEGV",
	12: "SIGUSR2",
	13: "SIGPIPE",
	14: "SIGALRM",
	15: "SIGTERM",
	16: "SIGSTKFLT",
	17: "SIGCHLD",
	18: "SIGCONT",
	19: "SIGSTOP",
	20: "SIGTSTP",
	21: "SIGTTIN",
	22: "SIGTTOU",
	23: "SIGURG",
	24: "SIGXCPU",
	25: "SIGXFSZ",
	26: "SIGVTALRM",
	27: "SIGPROF",
	28: "SIGWINCH",
	29: "SIGIO",
	30: "SIGPWR",
	31: "SIGSYS",
}
