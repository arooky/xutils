#pragma once

#include <string_view>

namespace pidofx::cli {

inline constexpr std::string_view kHelpDescription =
    "pidofx — 按进程名列出匹配 PID。只读，不杀进程、不组树。";

inline constexpr std::string_view kExampleSelf = "pidofx pidofx";

inline constexpr std::string_view kExampleJson = "pidofx --json pidofx";

inline constexpr std::string_view kExampleCommandLine = "pidofx --command-line pidofx";

inline constexpr std::string_view kExampleJsonCommandLine = "pidofx --json --command-line pidofx";

inline constexpr std::string_view kExampleParent = "pidofx --parent pidofx";

inline constexpr std::string_view kExampleJsonParent = "pidofx --json --parent pidofx";

inline constexpr std::string_view kExamplePaths = "pidofx --paths pidofx";

inline constexpr std::string_view kExampleJsonPaths = "pidofx --json --paths pidofx";

inline constexpr std::string_view kExampleStarted = "pidofx --started pidofx";

inline constexpr std::string_view kExampleJsonStarted = "pidofx --json --started pidofx";

inline constexpr std::string_view kExampleMemory = "pidofx --memory pidofx";

inline constexpr std::string_view kExampleJsonMemory = "pidofx --json --memory pidofx";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  pidofx pidofx
  pidofx --json pidofx
  pidofx --command-line pidofx
  pidofx --json --command-line pidofx
  pidofx --parent pidofx
  pidofx --json --parent pidofx
  pidofx --paths pidofx
  pidofx --json --paths pidofx
  pidofx --started pidofx
  pidofx --json --started pidofx
  pidofx --memory pidofx
  pidofx --json --memory pidofx

注意：
  Linux 内核将进程名（comm）限制为 15 字节（TASK_COMM_LEN=16 含 '\0'），
  超过 15 字节的名字会被截断，按名匹配时须注意；名称自身的 CR/LF 保留。
  --command-line 按 cmdline 子串匹配（Windows 不区分 ASCII 大小写；Linux 区分），
  并在 -v 下附加一列命令行。Windows 用 WMI 只读 CommandLine，读不到则为空。
  --parent 在每个命中旁附带 ppid（Windows Toolhelp；Linux /proc/<pid>/stat），不组树。
  --paths 在每个命中旁附带可执行路径（Windows QueryFullProcessImageName / Toolhelp；
  Linux /proc/<pid>/exe）。读不到则为空；JSON 字段为 exe_path（string 或 null）。
  --started 在每个命中旁附带启动时刻（UTC RFC3339 秒级，Z 后缀）。Windows 用
  GetProcessTimes；Linux 用 /proc/<pid>/stat 的 starttime 换算墙钟。读不到则为空；
  JSON 字段为 started_at（string 或 null），不因此变成退出码 5。
  --memory 在每个命中旁附带 RSS 字节。Windows 用 GetProcessMemoryInfo 的 WorkingSetSize；
  Linux 用 /proc/<pid>/statm 第二字段（驻留页）× 页大小。读不到则为空；JSON 字段为
  rss_bytes（整数或 null），不因此变成退出码 5。
  人类轨默认一行一个 PID（管道友好），与经典 pidof 的空格分隔不同；-v 附名称。

退出码：
  0 成功（至少一命中）
  1 一般性失败 / 结果为否（零匹配）
  2 用法错误
  3 输入无效（空名字、非目标平台）
  5 权限不足（无法取得进程快照）
  124 超时（预留）
)";

}  // namespace pidofx::cli
