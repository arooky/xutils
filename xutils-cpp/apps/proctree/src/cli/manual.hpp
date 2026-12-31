#pragma once

#include "version.hpp"
#include <string>

namespace proctree::cli {
inline std::string manual() {
    return std::string(".TH PROCTREE 1 \"2026-12-31\" \"proctree ") + kToolVersion + R"MAN(" "用户命令"
.SH NAME
proctree \- 查看进程之间的父子关系
.SH SYNOPSIS
.B proctree
[options]
.br
.B proctree \-\-completion
bash|zsh|pwsh
.br
.B proctree \-\-man
.SH DESCRIPTION
不带选项时显示当前进程森林。
查询只读取快照，不终止进程、不调整优先级。
进程可能在采集期间退出或改变；
结果不保证是同一时刻的原子快照。
文本树按需读取附加列，默认视图和 \-q 不主动查询路径、内存或账户。
JSON 和 JSONL 默认只保留节点关系和所选字段。祖先链因深度限制未显示目标时，target_truncated 为 true。
.PP
可用 pidofx 核实同名进程，或用 ownx 确认本机端口的监听者，
再用 \-\-pid 查询树。每次查询的时间不同，应核对名称和路径以防 PID 已被重用。
.SH QUERY
.TP
.BI \-\-pid " PID"
显示指定进程及其子进程。与按名称查询互斥。
.TP
.BI \-\-name " NAME"
按名称匹配，每个命中进程各自成为一棵树；匹配树之间可有重复节点。
Windows 忽略 ASCII 大小写及末尾 .exe；Linux 区分大小写，按内核 comm 匹配。
.TP
.B \-\-ancestors
同时显示目标的父进程链。必须与 \-\-pid 或 \-\-name 一起使用。
.TP
.BI \-\-depth " N"
限制从展示根开始的层数，0 只显示根。省略时不限制深度。
.TP
.BI \-\-show " path,memory,user"
附加可执行路径、常驻内存字节数、用户信息，
可选其中一项或多项。
无权限或进程退出时，字段可能不可用；
不要将缺失内存字段当成零。
.TP
.BI \-\-format " dot"
输出 Graphviz DOT，缺省为文本树。可将结果交给 dot 渲染。
.SH WATCH
.TP
.B \-\-watch
重复采集。交互终端显示文本时清屏刷新；重定向时顺序输出。
与 \-\-json 同用时输出 JSONL，每行一个快照。
.TP
.BI \-\-interval " DURATION"
刷新间隔，默认 1s。支持非负整数及 ms、s、m 单位；间隔必须大于零。
实际周期还包含采集和输出耗时。
.TP
.B \-\-once
只采集一次后退出，必须与 \-\-watch 同用。
.TP
.BI \-\-timeout " DURATION"
限制第一拍的采集等待时间，必须与 \-\-watch \-\-once 同用。
0 表示立即超时；未指定时不设超时。
不是持续监控的总运行时限。
采集返回后也会检查超时，
不能强制打断正在执行的系统快照调用。
.SH OUTPUT
文本树每个节点一行。名称、路径、账户和诊断中的换行、制表和反斜杠分别显示为
\en、\et 和 \e\e。其他控制字符也会转义，如 \ex1b 和 \eu202e。
名称匹配和 JSON 保留原值，DOT 使用自己的引号串规则。
.TP
.B \-\-json
输出结构化 JSON；监控时改为 JSONL。包含 tool、version、command、ok、result、error。
.TP
.B \-\-minimal
须配合 \-\-json，显式选择默认模式。节点仅保留 pid、ppid、name、children。
仅按 \-\-show 增加本平台路径、内存或用户名，按 \-\-format dot 生成图。
不采集命令行，\-v 和 \-q 不改变精简字段。
.TP
.B \-\-full
须配合 \-\-json，不能与 \-\-minimal 同用。恢复全部节点字段和 result.dot。
Linux 会尝试读取并输出完整命令行，分享前请检查敏感参数。
.TP
.B \-\-diagnostics
按节点说明字段状态。JSON 放在 field_status，文本和图写入标准错误，\-q 抑制文本诊断。
available 表示已取得，empty 表示值为空，unavailable 表示无法取得，
not_requested 表示未请求，not_applicable 表示平台不适用。
Linux 命令行无法读取时返回 null，成功读到空内容时返回空字符串。
.TP
.B \-q, \-\-quiet
文本输出仅保留 PID，每行一个；不改变 JSON 输出。
.TP
.B \-v, \-\-verbose
文本树附加可执行路径；叠加到 \-vv 时另向标准错误输出进程数与平台。
quiet 优先；不改变 JSON 数据模型。
.TP
.B \-\-no\-color
禁用颜色。NO_COLOR 或非终端输出也禁用颜色。
.TP
.B \-h, \-\-help
显示用法和常见任务。
.TP
.B \-V, \-\-version
显示版本。
.SH SHELL SUPPORT
.B \-\-completion bash|zsh|pwsh
输出当前 shell 的补全脚本；只生成文本，不修改配置。
.PP
.B \-\-man
输出本 roff 手册，可保存为 proctree.1 后用 man 查看。
这两个入口必须独立使用，不接受查询、输出或帮助选项。
脚本和手册均为 UTF-8、LF、无 BOM。
.SH EXAMPLES
.nf
proctree
proctree --name proctree --ancestors
proctree --name proctree -q
proctree --name proctree --show path
proctree --name proctree --format dot
proctree --watch --interval 1s
proctree --json --watch --once
proctree --name proctree --json --minimal --show memory --diagnostics
proctree --completion bash > proctree.bash
proctree --man > proctree.1
.fi
.SH EXIT STATUS
.TP
.B 0
查询成功；持续监控收到 Ctrl+C 后正常停止。
.TP
.B 1
名称没有匹配、枚举中途发生 I/O 错误，或本程序无法写入输出。
.TP
.B 2
选项、参数或组合用法错误。
.TP
.B 3
输入无效，包括空名称、无效时长、非正间隔和不支持的运行平台。
.TP
.B 4
指定 PID 不在快照中。
.TP
.B 5
无法取得进程快照，或枚举中途权限不足。
.TP
.B 124
一次监控在首个快照完成前超时。
.PP
Unix 输出管道关闭时保留 SIGPIPE 行为；不能将它解释成没有匹配进程。
.SH LIMITATIONS
支持 Windows 与 Linux。Linux 内核的 comm 名称最多 15 字节
（TASK_COMM_LEN=16 含终止符），长名称会截断；
换行等名称字节不作为分隔符丢弃。
父进程缺失的节点成为根；
检测到环时截断环并给出诊断。
枚举中断时丢弃该拍的全部进程。持续监控在下一拍重新查询。
权限不足的附加字段不等于整个查询失败。
)MAN";
}
}  // namespace proctree::cli
