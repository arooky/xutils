#pragma once

#include <string_view>

namespace watchfile::cli {

inline constexpr std::string_view kHelpDescription =
    "watchfile — 监视本地文件或目录变化；可选防抖后执行命令。默认非递归；目录可加 --recursive；可用 --exclude 丢掉匹配 glob 的事件；可用可重复 --ext 只保留 basename 最后后缀命中的事件。--initial 在进循环前跑一次 --then。--hash 对普通文件附带 SHA-256 并丢掉内容未变的事件。--diff 对普通文本附带有限 unified diff。--poll 显式改用轮询，不自动降级。不做跨机器、不做 nodemon 生态。";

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
日常任务（在新建空临时工作目录中打开两个终端，二者 cwd 相同）：
  1. 收到真实文件变化，8 秒内成功结束：
     准备：mkdir watchfile-demo
     终端 A：watchfile watchfile-demo --once --timeout 8s
     终端 B 在期限内触发：
       PowerShell：Set-Content watchfile-demo/probe.txt changed
       POSIX sh：printf changed > watchfile-demo/probe.txt
     预期：终端 A 输出 probe.txt 事件，退出 0；未触发则 124。
  2. 过滤噪声后执行受控标记（使用同一准备目录）：
     终端 A（PowerShell）：watchfile watchfile-demo --ext txt --once --timeout 8s --then -- cmd.exe /d /c "echo changed>watchfile-demo-marker.txt"
     终端 A（POSIX sh）：watchfile watchfile-demo --ext txt --once --timeout 8s --then -- sh -c 'printf changed > watchfile-demo-marker.txt'
     终端 B 先写 watchfile-demo/noise.log（不触发命令），再写 watchfile-demo/keep.txt：
       PowerShell：Set-Content watchfile-demo/noise.log noise; Set-Content watchfile-demo/keep.txt changed
       POSIX sh：printf noise > watchfile-demo/noise.log; printf changed > watchfile-demo/keep.txt
     预期：仅命中 txt 后输出事件并退出 0，cwd 生成 watchfile-demo-marker.txt。
  两个进程结束后清理本例文件：
    PowerShell：Remove-Item watchfile-demo -Recurse; Remove-Item watchfile-demo-marker.txt -ErrorAction SilentlyContinue
    POSIX sh：rm -r watchfile-demo; rm -f watchfile-demo-marker.txt

有界超时与错误示例（保留为负例）：
  watchfile . --once --timeout 200ms
  watchfile . --json --once --timeout 200ms
  watchfile no-such-watchfile-path
  watchfile . --recursive --once --timeout 200ms
  watchfile . --exclude "*.tmp" --once --timeout 200ms
  watchfile . --initial --once --timeout 200ms
  watchfile . --hash --once --timeout 200ms
  watchfile . --diff --once --timeout 200ms
  watchfile . --ext txt --once --timeout 200ms
  watchfile . --poll 100ms --once --timeout 200ms

退出码：
  0 成功（Ctrl+C 优雅停止，或 --once 收到事件且 --then 未失败）
  1 一般性失败 / 结果为否（--once 下 --then 命令非 0；原成功路径写入或刷新标准流失败）
  2 用法错误（含 --initial 无 --then、--ext 缺值、--poll 缺值）
  3 输入无效（非法 duration，含超出毫秒上限；空路径、空或非法 --exclude glob、空或非法 --ext 后缀、--poll 小于 50ms、非目标平台）
  4 资源不存在（路径或 --then 命令找不到；监视根被删）
  5 权限不足（无法建立内核监视，或 --poll 下列出监视根被拒绝）
  124 超时（--once --timeout 到期无事件；被 --ext 滤掉的不算）
)";

}  // namespace watchfile::cli
