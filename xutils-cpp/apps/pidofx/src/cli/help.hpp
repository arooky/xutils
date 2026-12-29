#pragma once

#include <string_view>

namespace pidofx::cli {

inline constexpr std::string_view kHelpDescription = R"(按进程名查询 PID，每行一个。只读，不会终止进程。

示例（查询本次运行的 pidofx，换成目标进程名即可）
  pidofx pidofx
  pidofx --parent pidofx

第二条附加父进程号。同名进程可能有多个，未匹配时退出 1。
结果是查询时的快照，进程退出后 PID 可能被重用。)";

inline constexpr std::string_view kExampleSelf = "pidofx pidofx";

inline constexpr std::string_view kExampleJson = "pidofx --json pidofx";

inline constexpr std::string_view kExampleCommandLine = "pidofx --command-line pidofx";

inline constexpr std::string_view kExampleJsonCommandLine = "pidofx --json --command-line pidofx";

inline constexpr std::string_view kExampleParent = "pidofx --parent pidofx";

inline constexpr std::string_view kExampleJsonParent = "pidofx --json --parent pidofx";

inline constexpr std::string_view kExampleDiagnostics = "pidofx --json --parent --diagnostics pidofx";

inline constexpr std::string_view kExamplePaths = "pidofx --paths pidofx";

inline constexpr std::string_view kExampleJsonPaths = "pidofx --json --paths pidofx";

inline constexpr std::string_view kExampleStarted = "pidofx --started pidofx";

inline constexpr std::string_view kExampleJsonStarted = "pidofx --json --started pidofx";

inline constexpr std::string_view kExampleMemory = "pidofx --memory pidofx";

inline constexpr std::string_view kExampleJsonMemory = "pidofx --json --memory pidofx";

inline constexpr std::string_view kHelpFooter = R"(
更多示例（命令行可能包含敏感参数，分享前请检查）
  pidofx --json pidofx
  pidofx --command-line pidofx
  pidofx --json --command-line pidofx
  pidofx --json --parent pidofx
  pidofx --paths pidofx
  pidofx --json --paths pidofx
  pidofx --started pidofx
  pidofx --json --started pidofx
  pidofx --memory pidofx
  pidofx --json --memory pidofx
  pidofx --json --parent --diagnostics pidofx

只查询当前可见的进程。权限、命名空间或进程退出都可能影响结果。
--parent --diagnostics 在父进程号后附读取状态，JSON 字段为 ppid_status。
available 表示成功读取（可以为 0），unavailable 表示读不到，父进程号以 0 占位。
Linux 按进程名匹配时最多使用 15 字节（TASK_COMM_LEN 含结尾空字符）。
--command-line 也查其他进程的命令行。当前 pidofx 只按进程名匹配。
-v 附进程名。只请求匹配时，文本和 JSON 都不回显命令行或查询词。
--show-command-line 才显示原文，可单独配合按名称查找使用。参数可能含私密信息。
部分命令行不可读会提示覆盖不足，成功 JSON 的 command_line_unavailable 给出数量。
路径、启动时间或内存留空表示无法读取，JSON 中为 null。

退出码：
  0 成功（至少一命中）
  1 零匹配（no_match）、枚举中断或命令行查询失败（io_error）、写出失败
  2 用法错误
  3 输入无效（空名字、非目标平台）
  5 进程枚举或整批命令行查询权限不足
  124 超时（预留）
)";

}  // namespace pidofx::cli
