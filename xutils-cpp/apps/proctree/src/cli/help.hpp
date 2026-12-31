#pragma once

#include <string_view>

namespace proctree::cli {

inline constexpr std::string_view kHelpDescription = R"(按父子关系查看进程树。缩进表示层级，同名进程要看 PID 区分。

示例（查看进程关系，先用本次运行的 proctree 试查）
  proctree --name proctree
  proctree --name proctree --ancestors

第一条查看子树，第二条向上查父进程。进程可能在采集后退出。)";

inline constexpr std::string_view kExampleAll = "proctree";

inline constexpr std::string_view kExampleJson = "proctree --json";

inline constexpr std::string_view kExampleName = "proctree --name proctree";

inline constexpr std::string_view kExampleAncestors = "proctree --name proctree --ancestors";

inline constexpr std::string_view kExampleQuiet = "proctree --name proctree -q";

inline constexpr std::string_view kExampleShow = "proctree --name proctree --show path";

inline constexpr std::string_view kExampleDot = "proctree --name proctree --format dot";

inline constexpr std::string_view kExampleWatchOnce = "proctree --watch --once";

inline constexpr std::string_view kExampleWatchJson = "proctree --json --watch --once";

inline constexpr std::string_view kHelpFooter = R"(
更多查询：
  proctree                                      查看全部进程树
  proctree --name proctree -q                     只列出展示树中的 PID
  proctree --name proctree --show path            附带可执行文件路径

保存结果或观察变化：
  proctree --json                                输出进程关系，保留原名
  proctree --name proctree --json --minimal --show memory --diagnostics
                                                 仅查进程关系和内存，并说明字段状态
  proctree --name proctree --format dot           输出 Graphviz 图
  proctree --watch --once                        采集一次监控快照后退出
  proctree --json --watch --once                  输出一行 JSON

持续观察用 --watch，按 Ctrl+C 停止；搭配 --json 时每次快照输出一行 JSON。
按名称查询未匹配时返回 1，指定 PID 不存在时返回 4。
文本树每个节点一行。名称、路径、账户及诊断中的换行显示为 \n，反斜杠显示为 \\。
枚举中断会丢弃整拍。读取错误返回 1，权限不足返回 5。默认 JSON 仅含关系和所选详情。
默认不采集命令行，按 --show 选列，按 --format dot 附图。
使用 --json --full 可恢复完整输出，Linux 命令行可能含私密参数。
Linux 按 comm 精确匹配，名称最长 15 字节（TASK_COMM_LEN=16 含终止符）。
完整选项说明、平台限制和退出码：proctree --man
)";

}  // namespace proctree::cli
