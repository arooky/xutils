namespace Envx;

/// <summary>完整离线手册，与工具版本同源，文本由标准UTF8输出路径写出。</summary>
internal static class ManPage
{
    internal static string Text => ($".TH ENVX 1 \"2026-12-31\" \"envx {JsonOut.ToolVersion}\" \"xutils\"\n" + Body).ReplaceLineEndings("\n");
    private const string Body = """
        .SH NAME
        envx \- 查询变量、读取配置和检查PATH
        .SH SYNOPSIS
        .B envx
        [options] [name]
        .br
        .B envx \-\-check
        [\-\-non\-empty] [options] name [name ...]
        .br
        .B envx \-\-check
        [\-\-non\-empty] \-\-names\-from path
        .br
        .B envx \-\-completion
        bash|zsh|pwsh
        .br
        .B envx \-\-man
        .SH DESCRIPTION
        指定名称时查询一个变量。省略名称且未开启检查时只列名称，JSON 同样隐藏值。
        .br
        只读查询，不设置环境变量，也不把配置注入进程环境。
        .TP
        .B \-\-file path
        从KEY=VALUE文本查询；path精确为 \- 时读标准输入至EOF。
        .br
        文件和重定向输入严格按UTF8解码，可有UTF8 BOM，不替换坏字节。
        .br
        Windows真实控制台使用Unicode输入；Ctrl+Z后回车结束，Ctrl+C取消。
        .TP
        .B \-\-target process|user|machine
        默认process；与 \-\-file 互斥。系统不支持的目标会明确拒绝。
        .TP
        .B \-\-reveal
        仅列出时使用。文本输出 NAME=value，JSON 在每项中加入 value，可能含敏感值。
        .br
        不能与变量名、检查或拆分同时使用。精简文本仍只列名称。
        .TP
        .B \-\-check
        按顺序检查一个或多个名称是否存在，保留重复项。不能和 \-\-split 同用。
        .br
        每行状态和名称以制表符隔开。missing 缺失，empty 空值，non_empty 非空。
        .br
        不显示原值或长度。加 \-q 仅列未通过的名称，\-v 仅追加来源，\-q 优先。
        .br
        Windows 环境忽略大小写，Linux 环境和两端的配置文本区分大小写。
        .TP
        .B \-\-names\-from path
        仅与 \-\-check 同用，每行一个名字，检查当前进程。path 为 \- 时读标准输入。
        .br
        不得附带位置名称、\-\-file、\-\-target 或 \-\-split。整份有效才查询。
        .br
        严格 UTF-8，可带 BOM，分行用 LF 或 CRLF。不裁剪空白，不接受空清单、空白行、赋值、NUL 或单独的 \-。
        .br
        最多 1 MiB、65536 项。每项最多 32767 个 UTF-16 代码单元。
        .br
        清单检查追加总数、缺失、空值和通过数。重复项单独计数，\-q 隐藏汇总。
        .TP
        .B \-\-non\-empty
        仅与 \-\-check 同用，要求每个名字都存在且值非空，空格也算内容。
        .TP
        .B \-\-split
        把指定变量按当前平台PATH分隔符拆开，标注缺失和重复目录。
        .br
        目录检查不代表可执行文件查找顺序；本工具不执行其中任何内容。
        .TP
        .B \-q, \-\-quiet
        列出时每行一个名称，检查时只列未通过的名称。
        .br
        显示名称、值和拆分条目时转义控制字符与反斜杠。
        单名查询加 \-q 直接输出原值或拆分条目，可能含控制字符。
        .TP
        .B \-v, \-\-verbose
        显示来源与长度等信息。
        .TP
        .B \-\-json
        输出JSON；结果与默认文本来自同一模型。
        .br
        单名包含name、exists、value、target、file、split和entries。
        .br
        检查结果含 target、file、non_empty 和 checks。每项含 name、state、passed。
        .br
        仅清单检查另含 summary，记录 total、missing、empty、passed 四个计数。
        .br
        有未通过项时返回 check_failed 和全部检查结果。
        .br
        整表结果包含target、file及variables。每项含name，仅显式请求原值时另含value。
        .TP
        .B \-\-no\-color
        不使用颜色；也支持NO_COLOR，重定向时自动不使用颜色。
        .TP
        .B \-\-completion bash|zsh|pwsh
        生成对应shell补全；单独使用，不查询环境或配置。
        .TP
        .B \-\-man
        输出本手册。可保存为envx.1后用man读取。
        .TP
        .B \-h, \-\-help; \-V, \-\-version
        显示帮助或版本。
        .SH CONFIGURATION
        空行和以#开头的注释忽略，每条非空配置必须为KEY=VALUE。
        .br
        名称按Ordinal区分大小写；重复键以后出现者覆盖。
        .br
        配置键去掉两端空白后不能为空，不能含 NUL。坏行会使整份配置无效。
        .br
        减号开头的名称放在 \-\- 后。单独的 \- 仅可作配置键，用 \-\-file .env \-\- \- 查询，检查时也这样写。
        .br
        不接受export前缀；引号按原文保留，不插值、不递归包含其他文件。
        .br
        配置中的值按原文保存；它们不会被当成命令执行。
        .SH EXIT STATUS
        .TP
        .B 0
        全部检查通过、已设置（包括空值），或整表列出/文档输出完成。
        .TP
        .B 1
        有检查未通过、未设置，或标准流读写失败。输入失败不返回部分配置。
        .TP
        .B 2
        用法错误或选项组合不适用。
        .TP
        .B 3
        无效名称、目标、配置行、编码或超限清单。
        .TP
        .B 4
        文件不存在或不是普通文件。
        .TP
        .B 5
        无权读取文件。
        .SH EXAMPLES
        .nf
        envx PATH
        envx --check PATH ENVX_DEMO
        envx --check --names-from names.txt
        envx --check --non-empty --names-from - --json
        envx --check --non-empty --file .env FOO EMPTY
        envx --file .env FOO
        envx --file - FOO
        envx --split PATH
        envx -q
        envx --completion bash > envx-completion.bash
        envx --man > envx.1
        .fi
        """;
}
