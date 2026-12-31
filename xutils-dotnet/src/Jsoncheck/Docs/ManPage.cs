namespace Jsoncheck;

/// <summary>完整手册与任务帮助分开，版本同源。</summary>
internal static class ManPage
{
    internal static string Text => ($".TH JSONCHECK 1 \"2026-12-31\" \"jsoncheck {JsonOut.ToolVersion}\" \"xutils\"\n" + Body + "\n.SH EXIT STATUS\n.nf\n" + HelpText.ExitCodeTable + "\n.fi\n").ReplaceLineEndings("\n");
    private const string Body = """
        .SH NAME
        jsoncheck \- 检查JSON配置和逐行记录
        .SH SYNOPSIS
        .B jsoncheck
        [options] [file...]
        .br
        .B jsoncheck diff
        before.json after.json \-\-structure [\-\-pointer pointer]
        .br
        .B jsoncheck \-\-completion
        bash|zsh|pwsh
        .br
        .B jsoncheck \-\-man
        .SH DESCRIPTION
        省略文件或单独 \- 读取标准输入；多个文件依次检查，错误后继续。
        .br
        以 \- 开头的文件名可放在 \-\- 后，或使用 ./\-file。
        .br
        只读取输入并输出结果，不写回文件。合法性检查采用RFC8259和System.Text.Json。
        .br
        普通校验和只检查根类型时分块处理，JSONL 每行独立。整份 JSON 即使有语法错误也要等到输入结束，
        以便统计字节数并检查后续编码。确定 UTF-8 无效时返回 3。JSONL 仍读到行尾并继续下一行。
        .br
        取值、非根节点断言、内容规则、重复键、美化和结构比较需要完整文档或记录。
        超出连续数组长度时返回 3（input_too_large），可拆成独立记录再检查。
        .SH OPTIONS
        .TP
        .B diff \-\-structure
        比较两个普通 JSON 文件，显示缺失、新增和类型变化。对象忽略顺序，数组按下标比较。
        .br
        忽略同型值变化。路径含键名，输出隐藏值和出错行。安静模式只输出 equal 或 different。
        .br
        不与校验选项或标准输入混用。不加结构选项时 diff 仍是普通文件名。
        .TP
        .B \-\-quality
        与 \-\-input\-format jsonl 同用，按 \-\-assert 的指针汇总所有输入，省略断言时统计根类型。
        每个指针只声明一次。支持检查重复键和根类型。不能与结构比较、取值、美化、排序同用。
        机器轨只输出一份 quality 报告。失败行按记录计数，样本按问题计数。
        样本仅含从 1 开始的输入序号、物理行号、声明的指针及错误码，输入错误无行号。
        声明的指针可能敏感。详细模式也不显示原始值和文件名。
        .TP
        .B \-\-rules file
        仅配合显式 JSONL 质量汇总。先读取一个本地普通文件，不能用标准输入或与
        \-\-assert、\-\-expect\-type、\-\-duplicate\-keys 混用。
        .br
        严格 UTF-8 JSON 对象，最多 64 KiB（含可选开头 BOM）。schema 必为 jsoncheck.rules.v1，
        assertions 为 1 至 256 个断言字符串，每项写法同 \-\-assert，指针不重复且最多 64 段。
        可选 expect_type 指定根类型，默认不限。布尔值 duplicate_keys 默认 false，设为 true 检查重名。
        min_records 为整批最低物理记录数（0 至 9223372036854775807 的整数），空行和坏行也计入。
        不足时 min_records_met 为 false，返回 1，不增计失败行。混合错误取最大退出码。
        .br
        non_empty 为不重复的指针数组，要求字符串长度大于零，保留空格。
        enums 为指针到非空字符串数组的映射，成员按序数精确匹配，不能重复。
        两者只引用 assertions 已声明的 string: 指针，引用时省略类型，根写 ""。
        先判缺失、歧义或类型不符，再判空串和枚举。同一指针只计首个原因。
        仅启用时增加 empty_strings 或 enum_mismatches 计数，不显示值。
        拒绝未知或重复字段。规则无效返回 3，不读取待查数据。
        .TP
        .B \-\-sample\-limit N
        仅用于质量报告。最多展示前 N 个问题，默认 10，可选 0 至 100，0 表示只统计。
        .TP
        .B \-\-baseline file
        用一个普通 JSON 文件作基准，逐项比较输入文件或标准输入。可选子树，基准侧必须存在。
        显式使用 \-\-input-format jsonl 才逐行比较，禁 BOM 和空行，坏行后继续。
        路径显示键名，隐藏值。安静模式每项输出 equal、different 或 error。
        机器输出每项一行，command 为 baseline，另含 source 和 record_line，沿用 diff 的 result 和 error。
        .TP
        .B \-\-pointer pointer
        选择两侧同一 JSON Pointer 子树，默认比较根。路径仅一侧存在时报告该处变化。
        .br
        路径有歧义、两侧都没有该节点、所选子树有重复对象键均返回 3。
        .TP
        .B \-\-input\-format json|jsonl
        默认json校验整份文档。jsonl按LF分记录，逐条输出并继续处理坏记录。
        .br
        接受CRLF和末行无LF，空流为零记录；空行非法，不按扩展名猜格式。
        .TP
        .B \-\-get pointer
        按RFC6901读取节点，例如/name。空指针取整份值，~0表示~，~1表示/。
        .br
        路径不存在或引用的成员不唯一时校验未通过，不选取最后值。
        .br
        JSON仅用于单文档；JSONL可逐记录/跨文件取值。输出仍是JSON值。
        .TP
        .B \-\-assert [type:]pointer
        检查节点存在或类型，每次一条，可重复，按顺序列出所有结果。
        .br
        空指针表示根，null也算存在。类型同下方根类型选项，例如string:/name。
        .br
        缺失、成员不唯一或类型不符时返回1。不能与取值、美化、排序同用。
        .TP
        .B \-\-expect\-type type
        要求原文档根类型：object、array、string、number、boolean或null。
        .br
        类型断言在Pointer取值前执行，true/false都为boolean。
        .TP
        .B \-\-duplicate\-keys
        显式检查全篇重复对象键，发现则校验未通过。默认允许重复键。
        .br
        诊断中的键名、指针、文件名和摘录会转义控制字符与反斜杠。
        用 \-\-json 读取原始字段。行列仍按输入计算。
        .TP
        .B \-\-pretty
        美化单份JSON，不修改输入；不能与get、多文件或JSONL同用。
        .TP
        .B \-\-sort\-keys
        必须配合pretty。对象按解码键名Ordinal稳定排序；数组不重排。
        .TP
        .B \-\-json
        输出JSON报告；质量汇总只输出一份报告，普通多文件或JSONL每份/条一行完整报告，不包成数组。
        .TP
        .B \-q, \-\-quiet
        质量汇总只显示整批的valid或invalid。普通检查每份/条显示valid或invalid；资源读取失败显示error。
        .TP
        .B \-v, \-\-verbose
        普通检查失败时在错误通道摘录最多 256 个 UTF-8 字节，列按原行的字节位置从 1 计数。
        原位置已移出窗口时只提示位置。质量汇总不显示摘录。
        .TP
        .B \-\-no\-color
        不使用颜色；也尊重NO_COLOR和非终端输出。
        .TP
        .B \-\-completion bash|zsh|pwsh
        单独生成补全脚本，不读输入、不执行候选、不写profile。
        .TP
        .B \-\-man
        单独输出本手册。
        .TP
        .B \-h, \-\-help / \-V, \-\-version
        \-h 查看检查和取值示例，\-\-help 查看完整选项、示例和退出码。另可查看版本。
        .SH INPUT AND LIMITS
        重定向或文件输入严格UTF8，坏字节返回3，不用替代字符隐藏错误。
        .br
        JSON接受前导UTF8 BOM；JSONL每条记录拒绝BOM。禁注释和尾逗号。
        .br
        解析深度上限64；仅校验时可分块，结构比较等操作整份读入，JSONL内存随当前记录增长。
        .br
        Windows真实控制台输入按Unicode读取，JSONL在EOF前逐条处理。
        .br
        输出终端Unicode，管道/文件无BOM UTF8，不改变宿主代码页或模式。
        .br
        目录、FIFO、设备及指向它们的链接不是普通输入文件；普通文件链接可用。
        .br
        不按输入Schema校验文档，不提供JSONC、查询语言或写回。
        .br
        PowerShell无候选时可能继续显示宿主文件补全；脚本不执行候选。
        .SH EXAMPLES
        .nf
        jsoncheck config.json
        jsoncheck a.json b.json
        jsoncheck --json -
        jsoncheck --pretty --sort-keys config.json
        jsoncheck --get /name config.json
        jsoncheck --assert /name --assert string:/name config.json
        jsoncheck --input-format jsonl --get /ok events.jsonl
        jsoncheck --input-format jsonl --quality --assert boolean:/ok --sample-limit 5 events.jsonl --json
        # 将 {"schema":"jsoncheck.rules.v1","assertions":["boolean:/ok"]} 保存为 rules.json。
        jsoncheck --input-format jsonl --quality --rules rules.json events.jsonl
        jsoncheck --baseline before.json first.json second.json --json
        jsoncheck --baseline before.json --input-format jsonl --pointer /api rows.jsonl
        jsoncheck diff before.json after.json --structure
        jsoncheck diff before.json after.json --structure --pointer /api --json
        jsoncheck --completion bash > jsoncheck-completion.bash
        jsoncheck --man > jsoncheck.1
        .fi
        """;
}
