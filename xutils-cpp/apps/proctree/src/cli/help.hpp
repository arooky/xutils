#pragma once

#include <string_view>

namespace proctree::cli {

inline constexpr std::string_view kHelpDescription =
    "proctree — 只读进程树查询（pstree 现代版）。可选 --ancestors 从目标走到森林根；可选 --show 追加 path/memory/user；可选 --format dot 输出 Graphviz；可选 --watch 定时刷新快照。不杀进程、不改优先级。";

inline constexpr std::string_view kExampleAll = "proctree";

inline constexpr std::string_view kExampleJson = "proctree --json";

inline constexpr std::string_view kExampleName = "proctree --name proctree";

inline constexpr std::string_view kExampleAncestors = "proctree --name proctree --ancestors";

inline constexpr std::string_view kExampleShow = "proctree --name proctree --show path";

inline constexpr std::string_view kExampleDot = "proctree --name proctree --format dot";

inline constexpr std::string_view kExampleWatchOnce = "proctree --watch --once";

inline constexpr std::string_view kExampleWatchJson = "proctree --json --watch --once";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  proctree
  proctree --json
  proctree --name proctree
  proctree --name proctree --ancestors
  proctree --name proctree --show path
  proctree --name proctree --format dot
  proctree --watch --once
  proctree --json --watch --once

注意：
  Linux 内核将进程名（comm）限制为 15 字节（TASK_COMM_LEN=16 含 '\0'），
  超过 15 字符的名字会被截断，--name 匹配时须注意。

退出码：
  0 成功（含 --watch --once 第一拍成功；长跑 Ctrl+C 优雅停止）
  1 一般性失败 / 结果为否（--name 零匹配）
  2 用法错误
  3 输入无效（空名字、非目标平台、非法或超出可表示范围的 duration、非正 --interval）
  4 资源不存在（--pid 不在快照）
  5 权限不足（无法取得进程快照）
  124 超时（--watch --once --timeout 到期未写出第一拍）
)";

}  // namespace proctree::cli
