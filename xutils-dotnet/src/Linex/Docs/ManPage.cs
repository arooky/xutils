namespace Linex;

/// <summary>
/// man 的静态 roff（设计文档 §2.5）。编译期常量，输出时去掉 CR 与 BOM。
/// 正文中文，段标题用 man 的英文惯例。连字符写成 \-。
/// </summary>
internal static class ManPage
{
    /// <summary>.TH 版本与 <see cref="JsonOut.ToolVersion"/> 拼接，不单独硬编码。</summary>
    internal static readonly string Text = ArtifactText.Normalize(
        $".TH LINEX 1 \"2026-11-24\" \"linex {JsonOut.ToolVersion}\" \"xutils\"\n.mso zh.tmac\n" + Body);

    private const string Body = """
        .SH NAME
        linex \- 统计文本行
        .SH USAGE
        .B linex
        [\fIoptions\fR] [\fIpath\fR...]
        .br
        .B linex \-\-completion
        .I bash|zsh|pwsh
        .br
        .B linex \-\-man
        .br
        .B linex completion
        .I bash|zsh|pwsh
        .br
        .B linex man
        .SH DESCRIPTION
        .B linex
        统计文本的总行、空行、非空行和最长行，并可按扩展名过滤目录、列出超长行或输出固定四桶直方图。
        \fB\-\-text\-metrics\fR 在同一次读取上附加 UTF\-8 字节数、Unicode 标量数和空白分词数。
        它不是 cloc，不做语言识别，也不宣称兼容 POSIX/GNU wc。
        .PP
        默认入口仍是
        .B linex
        [\fIoptions\fR] [\fIpath\fR...]。
        省略路径时统计当前目录。单独的
        .B \-
        表示把 stdin 整份当作一份文本。
        .PP
        \fBcompletion\fR 与 \fBman\fR 只把静态脚本或本页 roff 写到 stdout。
        它们不扫描、不读 stdin、不修改 shell profile。
        名为 man 或 completion 的路径要写成 \fB./man\fR、\fB./completion\fR，或放在 \fB\-\-\fR 之后。
        \fB\-e\fR / \fB\-\-extensions\fR 与 \fB\-\-longer\-than\fR 的参数值不是命令。
        .SH OPTIONS
        .TP
        .B \-\-completion bash|zsh|pwsh / \-\-man
        推荐的补全或完整手册生成入口，单独使用；不读stdin/统计路径，不与JSON或统计选项同用。
        旧completion/man裸命令继续兼容，同名路径仍须./或物理 \-\- 消歧。
        .TP
        .B \-\-files0\-from file|-
        从普通文件或标准输入读取严格 UTF8 路径清单。每个路径以 NUL 结束，不剥 BOM 或空白。
        清单中的单独减号是文件名。路径相对工作目录，仍按绝对路径去重。空清单统计零个文件。
        空项、缺少终止符或坏编码返回 3。不能重复指定或与位置路径、工件命令同用。
        .TP
        .B \-\-json
        统计结果的机器可读 envelope。与 completion / man 同现时退出码 2，不输出 JSON。
        .TP
        \fB\-q\fR, \fB\-\-quiet\fR
        统计时只输出结果本身。对工件命令无效果，不改变其字节。
        .TP
        \fB\-v\fR, \fB\-\-verbose\fR
        在汇总前列出每个文件。摘要的 longest_at 给出最长行的路径和行号。
        并列时按显示路径顺序取首个有该行的文件，再取最小行号。
        空文件没有行号，单个换行符构成长度为零的第一行。末行没有换行也计入。
        JSON 报告的 longest_at 含 path、line 和 length，无行时为 null。
        对工件命令无效果，不改变其字节。
        .TP
        .B \-\-no\-color
        禁用颜色（同时尊重 NO_COLOR 与非 TTY）。对工件字节无影响。
        .TP
        \fB\-e\fR, \fB\-\-extensions\fR \fIlist\fR
        目录展开时按扩展名过滤（逗号分隔，可重复）。不作用于显式文件与 stdin。
        出现在 completion / man 之前或之后都以退出码 2 拒绝。
        .TP
        \fB\-\-longer\-than\fR \fIN\fR
        列出 rune 个数大于 N 的行。N 为非负整数。与 \fB\-\-histogram\fR、\fB\-\-text\-metrics\fR 互斥。
        出现在 completion / man 之前或之后都以退出码 2 拒绝。
        .TP
        .B \-\-histogram
        按 rune 长度输出固定四桶：0\-40、41\-80、81\-120、121+。含空行。
        与 \fB\-\-text\-metrics\fR 互斥。出现在 completion / man 之前或之后都以退出码 2 拒绝。
        .TP
        .B \-\-text\-metrics
        附加成功解码输入的 UTF\-8 字节数（含前导 BOM 与换行）、去掉唯一前导 BOM 后的 Unicode 标量数，
        以及按 Unicode 空白划分的词数。CRLF 计两个标量。连续中文是一个词；组合字符与 ZWJ 不另起一词。
        这是空白分词，不是自然语言分词，也不统计磁盘分配或任意二进制大小。
        与 \fB\-\-histogram\fR、\fB\-\-longer\-than\fR 互斥，读取输入前退出码 2。
        出现在 completion / man 之前或之后都以退出码 2 拒绝。
        .TP
        \fB\-h\fR, \fB\-\-help\fR
        显示帮助。优先于工件输出和解析错误。
        .TP
        \fB\-V\fR, \fB\-\-version\fR
        显示版本。优先于工件输出和解析错误。
        .SH ENCODING AND RESOURCES
        输入严格UTF8，唯一前导BOM接受并剥离计行，bytes量度仍含BOM和换行。
        真实Windows控制台按Unicode读取，bytes按文字的UTF8投影计；重定向保留原始字节。
        .br
        真实Windows输出用Unicode，其余无BOM UTF8；两输出通道独立判断，不改宿主CP或模式。
        标准流读写失败返回1，错误通道不可写时不输出异常栈。CtrlC保留系统信号退出类别。
        .br
        文件非阻塞且不跟随最终链接打开，核定同一句柄为普通文件后分块读取。
        重定向文本同样分块统计，清单先整份校验。Unix 路径中的 .. 按实际目录解释。
        目录按深度持有祖先句柄；Windows读共享保护目录节点，Unix用自有fd别名枚举。
        Linux需要/proc/self/fd可访问，不可用时不回退到可切换路径。macOS与ARM未实跑。
        .br
        Linux 在扩展名筛选前跳过非 UTF\-8 名称，保留其余统计并返回 1。
        errors 每项以 invalid_encoding 标记所在目录。合法的 U+FFFD 照常统计。
        .SH EXIT STATUS
        .TP
        .B 0
        统计、列表或直方图完成且无跳过项；或 completion / man 已写出工件。
        .TP
        .B 1
        目录展开中部分文件被跳过或读取失败，已统计的部分仍然输出。
        .TP
        .B 2
        用法错误。包括未知 flag、非法组合、工件命令的非法 shell 或多余参数，
        以及工件命令上的 \fB\-\-json\fR、\fB\-\-extensions\fR、\fB\-\-longer\-than\fR、\fB\-\-histogram\fR、\fB\-\-text\-metrics\fR。
        .TP
        .B 3
        输入无效：非法 UTF\-8、空路径、非普通文件、非法扩展名、负的 \fB\-\-longer\-than\fR，或单文件行数、行长或文本量度汇总溢出（metrics_overflow）。
        .TP
        .B 4
        顶层路径不存在。
        .TP
        .B 5
        无权读取顶层路径。
        .TP
        .B 10\-63
        保留。linex 未占用。
        .TP
        .B 124
        保留。linex 无超时控制。
        .SH EXAMPLES
        将 notes.txt 换成自己的 UTF\-8 文本文件。
        .nf
        linex notes.txt
        linex \-\-histogram notes.txt
        linex \-\-text\-metrics notes.txt
        linex \-q \-\-text\-metrics notes.txt
        linex completion bash
        linex man
        .fi
        """;
}
