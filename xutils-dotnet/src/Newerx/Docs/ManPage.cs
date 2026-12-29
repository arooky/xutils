namespace Newerx;
internal static class ManPage
{
 internal const string Text=$"""
.TH NEWERX 1 "2026-12-29" "newerx {JsonOut.ToolVersion}" "用户手册"
.mso zh.tmac
.SH 名称
newerx \- 比较两个路径谁更新
.br
.SH 用法
.B newerx
[options] first second
.br
.SH 任务
默认只比较两个节点自身的UTC修改时间，
.br
不读内容或标准输入。
.br
第一项更新且时间差超过容差时返回 0。
.br
第二项更新、相等或处于容差内时返回 1。
.br
只有这两种退出码表示比较完成，结果区分 first、second、equal。
.br
路径缺失返回 4，无权读取返回 5。检查失败时不要跳过构建或盲目执行。
.br
首次构建由调用方先确认输入存在、产物路径正确且尚未生成。
.br
单独减号是普通路径；
.br
减号开头路径放在双减号之后。
.br
.SH 选项
.TP
.B --tolerance duration
把差值不超过指定时长视为相同。
.br
接受500ms、1s、1.5s、1m30s、0s；
.br
可组合ms/s/m。
.br
负值、缺单位、未知单位及溢出无效。
.br
.TP
.B --recursive
两侧必须为目录。
.br
比较根和非链接后代中最大的修改时间，
.br
并输出两侧证据绝对路径。
.br
并列优先根，
.br
否则按相对路径（分隔符/）Ordinal选最小值。
.br
隐藏项及可读取元数据的特殊节点参与，
.br
不打开文件内容。
.br
后代链接不参与，
.br
显式根链接拒绝。
.br
Linux 遇到非 UTF-8 名称时停止递归，返回 3 和 invalid_path，指出所在目录。
.br
合法的 U+FFFD 照常比较。默认只比较两侧根节点时不检查后代名称。
.br
.TP
.B --json
输出JSON报告。
.br
固定tool、version、command、ok、result、error；
.br
result包含first、second、first_mtime、second_mtime、newer。
.br
递归另含first_evidence_path、second_evidence_path。
.br
时间为UTC七位小数。
.br
业务结果为否时result仍保留；
.br
输入或扫描错误result为null。
.br
error包含code及message。
.br
.TP
.B -q, --quiet
只输出一行first、second或equal；
.br
与verbose同用时quiet优先。
.br
.TP
.B -v, --verbose
另外列出两侧UTC ticks。
.br
.TP
.B --no-color
不使用颜色；
.br
NO_COLOR和非终端输出也禁用颜色。
.br
.TP
.B --completion bash|zsh|pwsh
单独生成补全脚本；
.br
source或导入后生效，
.br
不写profile、不执行工具或候选。
.br
PowerShell无候选时宿主可能回退文件补全，
.br
脚本本身只提供两位置参数。
.br
.TP
.B --man
单独输出本手册。
.br
.TP
.B -h, --help
查看用法和示例。
.TP
.B -V, --version
查看版本。
.SH 边界
恰好两个路径，
.br
不做glob多源、构建规则或最近文件列表。
.br
默认允许文件、目录或可读取元数据的特殊节点混合。
.br
只读mtime，
.br
不读取内容，
.br
不加文件锁、不重试，
.br
不承诺树快照；
.br
扫描消失或权限失败整次失败，
.br
不用部分结果宣布赢家。
.br
Windows与Linux使用同句柄读取元数据，
.br
并以父目录句柄打开后代；
.br
其他平台沿用路径实现，
.br
未验证同等竞态保证。
.br
扫描期间可观察到合法更改。
.br
.SH 输入与输出
不消费stdin，
.br
单独减号不表示stdin。
.br
响应文件按System.CommandLine的逐行分词、整行#注释、引号和.NET文本BOM识别读取，
.br
嵌套路径相对进程cwd。
.br
每个规范化路径只读取一次；
.br
循环引用或非普通配置文件是用法错误2。
.br
合法配置文件链接保留。
.br
此处读取参数文本，
.br
比较路径仍不读内容。
.br
物理双减号后的argv是原样路径。
.br
Windows真实控制台Unicode，
.br
其余stdout/stderr为无BOM UTF8，
.br
不改宿主代码页或模式。
.br
输出失败返回1并尽量在stderr报告。
.br
.SH 退出码与错误
0 第一严格更新；
.br
1 第二更新、相同或容差内，
.br
或输出失败；
.br
2 usage，
.br
用法错误；
.br
3 invalid_path、not_a_file、invalid_duration，
.br
输入无效；
.br
4 not_found；
.br
5 permission_denied。
.br
扫描错误result为null。
.br
没有自定义退出码或超时协议。
.br
.SH 示例
.nf
newerx source.txt build.txt
newerx --tolerance 1s source.txt build.txt
newerx --recursive src build
newerx --json src build
.fi
""";
}
