#pragma once

#include <string_view>

namespace proctree::cli {

inline constexpr std::string_view kHelpDescription =
    "proctree — 查看进程之间的父子关系。";

inline constexpr std::string_view kExampleAll = "proctree";

inline constexpr std::string_view kExampleJson = "proctree --json";

inline constexpr std::string_view kExampleName = "proctree --name proctree";

inline constexpr std::string_view kExampleAncestors = "proctree --name proctree --ancestors";

inline constexpr std::string_view kExampleShow = "proctree --name proctree --show path";

inline constexpr std::string_view kExampleDot = "proctree --name proctree --format dot";

inline constexpr std::string_view kExampleWatchOnce = "proctree --watch --once";

inline constexpr std::string_view kExampleWatchJson = "proctree --json --watch --once";

inline constexpr std::string_view kHelpFooter = R"(
查看进程关系：
  proctree                                      查看全部进程树
  proctree --name proctree                       按名称查看子树
  proctree --name proctree --ancestors            查看父进程链
  proctree --name proctree --show path            附带可执行文件路径

保存结果或观察变化：
  proctree --json                                输出 JSON 快照
  proctree --name proctree --format dot           输出 Graphviz 图
  proctree --watch --once                        采集一次监控快照后退出
  proctree --json --watch --once                  输出一行 JSON

持续观察用 --watch，按 Ctrl+C 停止；搭配 --json 时每次快照输出一行 JSON。
按名称查询未匹配时返回 1，指定 PID 不存在时返回 4。
Linux 按 comm 精确匹配，名称最长 15 字节（TASK_COMM_LEN=16 含终止符）。
完整选项说明、平台限制和退出码：proctree --man
)";

}  // namespace proctree::cli
