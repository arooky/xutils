namespace Gitwhy;

internal static class ManPage
{
    internal static string Text => ($".mso zh.tmac\n.TH GITWHY 1 \"2026-12-13\" \"gitwhy {JsonOut.ToolVersion}\" \"xutils\"\n" + Body + "\n.SH EXAMPLES\n.nf\n" + RootCommand.Examples + "\n.fi\n.SH EXIT STATUS\n.nf\n" + HelpText.ExitCodeTable + "\n.fi\n").ReplaceLineEndings("\n");
    private const string Body = """
        .ad l
        .SH NAME
        .ad l
        gitwhy \- 查看文件或行的提交归属
        .SH SYNOPSIS
        .ad l
        .B gitwhy
        .ad l
        [options] <path>
        .br
        .B gitwhy \-\-completion
        .ad l
        bash|zsh|pwsh
        .br
        .B gitwhy \-\-man
        .ad l
        .SH DESCRIPTION
        .ad l
        查询一个路径最近一次变更；不写仓库、不联网、不读取标准输入。
        文件或目录相对当前目录定位，查询Git工作树。无历史返回4。
        .br
        摘要、历史、行归属和诊断转义标题、作者和路径中的控制字符与反斜杠。用 \-\-json 读取原字段。
        .br
        路径为gitwhy或gitwhy.exe仍是操作数。物理 \-\- 后路径逐字保留；减号或@开头的文件可用此方式消歧。
        .br
        响应文件保留官方逐行分词、引号、整行#注释、BOM和嵌套相对cwd；循环、缺失或非普通文件返回2。
        .SH OPTIONS
        .ad l
        .TP
        .B \-\-show\-files
        .ad l
        按定位到的提交列出所有变化路径，可与单行或修订查询同用。归属提交可能早于快照。
        与history、lines和非JSON的quiet互斥。
        .br
        根提交与空树比较，合并与第一父提交比较，改名列出新旧路径。包含已删除路径。
        路径相对仓库根，按原文去重排序。含控制字符的路径按JSON字符串显示。
        .br
        JSON仅在启用时增加result.files字符串数组；没有变化时为空数组。
        最多10000条路径，关联查询两流合计最多64MiB。超限返回output_limit/3。
        .TP
        .B \-\-stat
        .ad l
        显示新增与删除行数；JSON始终保留对应字段。blame没有增删统计。
        .TP
        .B \-\-follow
        .ad l
        追踪文件重命名；可与history组合，与line和lines互斥。
        .TP
        .B \-\-line N
        .ad l
        单行查询默认使用已保存的工作树，第一个行号为 1。尚未提交的行返回 4。
        要和区间查询核对同一坐标，指定 \fB\-\-revision HEAD\fR。插入或删除行会改变行号。
        单行摘要的 revision 标为工作树或完整提交号。未指定修订时单行 JSON 省略 revision。
        .TP
        .B \-\-history [N]
        .ad l
        查询路径最近N次提交，默认10。独立的下一token只有纯十进制数字才是N；其余作为路径。
        与 line 组合时从指定提交或默认的 HEAD 查询行历史，忽略未提交内容。
        .TP
        .B \-\-compare REV
        与lines同用，按相同行号比较基准与目标提交（默认HEAD）的归属。
        区分归属相同、归属变化、仅基准有、仅目标有、两侧均无。
        插入和删除会使后续行错位。比较成功即返回0，两端都无文件返回4。
        quiet输出行号、状态及两侧短提交号，以制表符分隔，缺失写减号。
        .TP
        .B \-\-revision REV
        .ad l
        把查询固定到Git提交，附注标签剥为提交OID；不改变工作区、不检出文件。
        .TP
        .B \-\-lines START:END
        .ad l
        查询历史快照闭区间每行归属，默认HEAD。与 line / history / follow 互斥，不读取未提交内容。
        .TP
        .B \-\-json
        .ad l
        输出与人类轨同源的JSON；command恒为gitwhy。既有 WhyReport 与 LineRangeReport 模型保留。
        .TP
        .B \-q, \-\-quiet
        .ad l
        只输出短提交号；history每行一个。与verbose同时使用时quiet优先。
        .TP
        .B \-v, \-\-verbose
        .ad l
        完整提交号、时间、作者邮箱及增删行数。
        .TP
        .B \-\-no\-color
        .ad l
        禁用颜色；也尊重NO_COLOR，非TTY自动禁用。
        .TP
        .B \-h, \-\-help / \-V, \-\-version
        .ad l
        查看用法示例或版本，不访问Git。
        .TP
        .B \-\-completion SHELL / \-\-man
        .ad l
        独立生成静态补全或手册，不与路径/查询/JSON混用，不写profile，不执行候选。
        .SH LIMITS
        .ad l
        每次Git调用及两路管道排空共用30秒期限；lines的stdout+stderr合计上限64MiB，超限为output_limit/3，无半截报告。
        两路Git输出严格UTF8，非法字节为git_failed/1。取消只清本次登记Git树，不保证脱离daemon生命周期。
        .br
        只读单路径，不做仓库摘要、写操作、交互历史编辑或整文件blame。macOS和ARM未实跑；PowerShell零候选时宿主仍可能回退文件建议。
        """;
}
