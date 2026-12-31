namespace Diffline;
internal static class ManPage
{
 internal const string Text=$"""
.TH DIFFLINE 1 "2026-11-24" "diffline {JsonOut.ToolVersion}" "xutils"
.mso zh.tmac
.SH NAME
diffline \- 比较两个文本的行级变化
.SH SYNOPSIS
.B diffline
[options] <left> <right>
.br
.B diffline
\-\-completion <bash|zsh|pwsh>
.br
.B diffline
\-\-man
.SH DESCRIPTION
比较两个文本的行序列，汇总新增、删除、修改块数和首次变化位置。
必须明确给两个输入；默认不读取标准输入。
精确的一个减号表示读取标准输入，最多一侧；文件 ./\- 仍是普通文件。
两个减号在读取前拒绝。一侧来自标准输入时先读并严格解码普通文件，再读标准输入。
两个文件按左读解码、再右读解码，保留错误优先级。
摘要和诊断将反斜杠、换行、制表符和方向控制符等转义显示。
路径各占一行。JSON 解码后保留原路径，差异块和行号不受显示方式影响。
.SH OPTIONS
.TP
.B \-\-json
输出JSON比较报告。有差异时退出1，result保留差异摘要，error.code为different。
.TP
.B \-q, \-\-quiet
人类输出一行四个整数，依次为增、删、改块数和首次变化行号；相同时首次位置为0。
.TP
.B \-v, \-\-verbose
摘要前逐行列出差异块类型与左右起始行。可重复，当前明细层级相同。
.TP
.B \-\-ignore-space
比较前去掉每行首尾Unicode空白。
.TP
.B \-\-collapse-space
把行内连续空格和TAB折为一个空格；不自行去首尾。
.TP
.B \-\-ignore-case
按OrdinalIgnoreCase比较，不受区域文化影响。
.TP
.B \-\-no-color
禁用颜色；其次尊重NO_COLOR，非终端自动无色。
.TP
.B \-\-completion <shell>
生成Bash、Zsh或PowerShell补全；独立使用，不组合两侧、比较选项、JSON或手册。
.TP
.B \-\-man
输出本手册；独立使用。补全和手册允许quiet/verbose/no-color，生成内容不变。
.TP
.B \-h, \-\-help
查看用法和真实示例。
.TP
.B \-V, \-\-version
输出diffline {JsonOut.ToolVersion}。
.SH INPUT
UTF8严格解码，剥离唯一前导BOM。非法字节返回3，不替换成U+FFFD。
LF、CRLF、CR分行；末尾换行不凭空增加一行。
三个预处理可组合，顺序为去首尾、折空格TAB、最后按大小写规则比较。
Windows真实控制台读取Unicode文字；重定向和Unix终端保留原始UTF8字节。
布尔选项保留true/false附加值或独立值；非布尔任意字符串不会作为选项取值下沉成文件。
布尔选项后文件名若恰为true/false，可写./名称或放在双减号后。
verbose不接收等级取值，文件路径须独立给出。
特殊路径放在物理双减号后，包括减号或@开头的文件名。
只有精确的减号为标准输入标记，实际单减号文件用./\-。
名为completion/man的文件是普通位置输入，不是子命令。
.SH RESULTS
人类和JSON由同一DiffReport生成。
JSON字段left/right保留原始输入名，identical表示相同；added/deleted/changed为块数。
first_line是首次变化的1基行号，相同时null；hunks含kind、left_start、left_count、right_start、right_count。
诊断写标准错误；JSON成功或业务差异只有一份标准输出报告。
.SH EXIT STATUS
0表示相同；1表示有差异、资源不足、取消或标准流失败。
2为用法错误，3为非法路径/非普通输入/非法UTF8，4为资源不存在，5为权限不足。
错误码different、resource_limit、cancelled、io_error、usage、invalid_encoding、invalid_path、not_a_file、not_found、permission_denied。
资源不足、取消和输入I/O失败的result为null；正常差异result非空。
.SH LIMITS
保持精确Myers、既有tie-break和检查点重放；不改为启发式近似。
算法工作区上限64MiB，输入行、分段缓冲和结果另有1GiB估算预算。两项均不保证进程总内存上限。
相同或少差异不按最坏编辑距离预拒绝。资源不足时可分段比较。
Ctrl+C取消读取、比较或准备输出，退出1且报告cancelled。已经开始写出的报告会继续写完。
未完成的同步底层读取可留在后台直到进程退出。
普通文件打开后按同一句柄核定类型，不跟随最终链接；保留共享读锁与平台路径错误分类。
Linux的exec前关闭fd0可能被AOT启动复用成有效设备，本工具无法由当前句柄推断其历史。
本工具不额外禁止既有设备stdin；真实不可读句柄报告io_error，不能以空输入代替。
不做完整diff正文、目录比较、三路合并或补丁应用。
.SH EXAMPLES
.nf
diffline before.txt before.txt
diffline \-\-json before.txt after.txt
diffline \-\-ignore-space \-\-collapse-space \-\-ignore-case before.txt normalized.txt
diffline \- after.txt
diffline before.txt \-
diffline \-v before.txt after.txt
diffline \-\-completion bash > diffline-completion.bash
diffline \-\-man > diffline.1
.fi
""";
}
