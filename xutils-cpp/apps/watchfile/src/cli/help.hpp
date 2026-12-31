#pragma once

#include <string_view>

namespace watchfile::cli {

inline constexpr std::string_view kHelpDescription = R"(监视文件或目录变化。默认只显示事件，不执行命令，不进入子目录。

示例（在空临时目录中打开两个终端，先运行 mkdir watchfile-demo）
  watchfile watchfile-demo --once --timeout 8s

启动后在另一个终端或编辑器里新建 watchfile-demo/probe.txt。
收到变化时显示时间、事件和路径，退出 0。8 秒内无变化则退出 124。
去掉 --once 和 --timeout 8s 可持续观察，按 Ctrl+C 停止。

默认合并连续变化，路径取本批最后一条。--debounce 0 可逐条查看。
事件摘要、差异标题及诊断中的换行显示为 \n，反斜杠显示为 \\。
-q 输出原路径，--diff 正文保留原文。文件名可能含换行时，用 --json 读取路径。
监视事件可能遗漏时，先向 stderr 警告再执行 --then。请重新扫描目录。
--json 的 result.overflowed 表示本批是否收到溢出通知。
--json 要求监视路径和报告的新旧路径均为有效 UTF-8，否则退出 3，本批不执行 --then。)";

inline constexpr std::string_view kExampleIdle = "watchfile . --once --timeout 200ms";

inline constexpr std::string_view kExampleJson = "watchfile . --json --once --timeout 200ms";

inline constexpr std::string_view kExampleMissing = "watchfile no-such-watchfile-path";

inline constexpr std::string_view kExampleRecursive = "watchfile . --recursive --once --timeout 200ms";

inline constexpr std::string_view kExampleExclude = "watchfile . --exclude \"*.tmp\" --once --timeout 200ms";

inline constexpr std::string_view kExampleInitial = "watchfile . --initial --once --timeout 200ms";

inline constexpr std::string_view kExampleHash = "watchfile . --hash --once --timeout 200ms";

inline constexpr std::string_view kExampleDiff = "watchfile . --diff --once --timeout 200ms";

inline constexpr std::string_view kExampleExt = "watchfile . --ext txt --once --timeout 200ms";

inline constexpr std::string_view kExamplePoll = "watchfile . --poll 100ms --once --timeout 200ms";
inline constexpr std::string_view kExampleEvent = "watchfile watchfile-demo --once --timeout 8s";
inline constexpr std::string_view kExampleThenWindows =
    "watchfile watchfile-demo --ext txt --once --timeout 8s --then -- cmd.exe /d /c \"echo changed>watchfile-demo-marker.txt\"";
inline constexpr std::string_view kExampleThenPosix =
    "watchfile watchfile-demo --ext txt --once --timeout 8s --then -- sh -c 'printf changed > watchfile-demo-marker.txt'";

inline constexpr std::string_view kHelpFooter = R"(
再试一次（沿用上面的临时目录）
下列命令会启动子进程并写入 watchfile-demo-marker.txt。
只在准备好的临时目录运行。加 --dry-run 可以先看事件，不执行命令。
     终端 A（PowerShell）：watchfile watchfile-demo --ext txt --once --timeout 8s --then -- cmd.exe /d /c "echo changed>watchfile-demo-marker.txt"
     终端 A（POSIX sh）：watchfile watchfile-demo --ext txt --once --timeout 8s --then -- sh -c 'printf changed > watchfile-demo-marker.txt'
     终端 B 先写 watchfile-demo/noise.log（不触发命令），再写 watchfile-demo/keep.txt：
       PowerShell：Set-Content watchfile-demo/noise.log noise; Set-Content watchfile-demo/keep.txt changed
       POSIX sh：printf noise > watchfile-demo/noise.log; printf changed > watchfile-demo/keep.txt
     预期：仅命中 txt 后输出事件并退出 0，cwd 生成 watchfile-demo-marker.txt。
结束后可删除本例创建的临时目录和标记文件。

排查等待和用法错误（在空目录试验）
  watchfile . --once --timeout 200ms
  watchfile . --json --once --timeout 200ms
  watchfile no-such-watchfile-path
  watchfile . --recursive --once --timeout 200ms
  watchfile . --exclude "*.tmp" --once --timeout 200ms
  --initial 必须搭配 --then，单独使用会退出 2：
  watchfile . --initial --once --timeout 200ms
  watchfile . --hash --once --timeout 200ms
  watchfile . --diff --once --timeout 200ms
  watchfile . --ext txt --once --timeout 200ms
  watchfile . --poll 100ms --once --timeout 200ms

退出码：
  0 成功（Ctrl+C 优雅停止，或 --once 收到事件且 --then 未失败）
  1 一般性失败 / 结果为否（--once 下 --then 命令非 0；原成功路径写入或刷新标准流失败）
  2 用法错误（含 --initial 无 --then、--ext 缺值、--poll 缺值）
  3 输入无效（含 --json 路径编码错误、非法或超出毫秒上限的 duration、空路径、空或非法 --exclude glob、空或非法 --ext 后缀、--poll 小于 50ms、非目标平台）
  4 资源不存在（路径或 --then 命令找不到；监视根被删）
  5 权限不足（无法建立内核监视，或 --poll 下列出监视根被拒绝）
  124 超时（--once --timeout 到期无事件；被 --ext 滤掉的不算）
)";

}  // namespace watchfile::cli
