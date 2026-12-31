namespace Whichx;

/// <summary>
/// man 子命令的内嵌静态 roff 模板（设计文档 §2.6 man）：
/// 二进制自包含（单文件即完整交付物）、离线可用、AOT 零反射；发布产物中的 whichx.1
/// 由 CI 执行 `whichx man` 重定向生成，单一事实来源在二进制内。
/// 语言裁决：正文中文，段落标题保留 man 英文惯例形态（NAME/SYNOPSIS/…）——NAME 段
/// 的 `whichx \- 描述` 行形态供 lexgrog/apropos 解析建 whatis 库；模板为 UTF-8，
/// 面向 man-db/groff 现代版本（经 preconv 支持，不作古老 troff 兼容性承诺）。
/// 维护约定：任何命令面变更（新增/改名子命令、选项、枚举值）必须同步更新本模板，
/// 漂移由 ManGuardTests 封堵（对齐 CompletionGuardTests 思路，§2.6 漂移守护）。
/// </summary>
public static class ManPage
{
    /// <summary>
    /// 完整 roff 源文本。.TH 行版本串与 JsonOut.ToolVersion 同源
    /// （拼接而非硬编码，ManGuardTests 断言与 --version 一致，§2.6）。
    /// 行尾固定为 LF：原始字符串字面量会携带源文件的行尾（本仓库为 CRLF），
    /// 而 roff 源的消费端是 Linux 的 man-db/groff（CI 导出的 whichx.1 亦在 linux runner 上冒烟），
    /// CR 会产生 ^M 伪影；输出不随源文件行尾漂移。
    /// </summary>
    public static readonly string Text =
        ($".TH WHICHX 1 \"2026-12-12\" \"whichx {JsonOut.ToolVersion}\" \"xutils\"\n" + Body)
            .ReplaceLineEndings("\n");

    /// <summary>.TH 之后的正文（静态常量；roff 中 `\-` 为字面连字符转义）。</summary>
    private const string Body = """
        .SH NAME
        whichx \- 命令解析与 PATH 诊断工具
        .SH SYNOPSIS
        .B whichx
        [\fIoptions\fR] \fIname\fR...
        .br
        .B whichx \-\-
        \fIname\fR...
        .br
        .B whichx resolve
        .I command
        [\fB\-\-env\fR \fIfile\fR] [\fB\-\-trace\fR] [\fB\-\-probe\-version\fR] [\fB\-\-all\fR|\fB\-a\fR] [\fB\-\-stat\fR] [\fB\-\-hash\fR] [\fB\-\-relative\fR] [\fB\-\-why\fR]
        .br
        .B whichx path
        [\fB\-\-missing\fR] [\fB\-\-duplicates\fR] [\fB\-\-env\fR \fIfile\fR]
        .br
        .B whichx completion
        .I bash|zsh|pwsh
        .br
        .B whichx man
        .SH DESCRIPTION
        .B whichx
        按 PATH 顺序查找命令，检查缺失或重复的目录。不修改 PATH，不执行候选命令。
        .PP
        Windows 按 PATHEXT 顺序尝试扩展名。Unix 只列出当前用户有权执行的普通文件，
        符号链接按目标文件判断。跳过不可用的候选后继续查找。
        查询不包含 shell 别名、函数和内建命令，也不保证文件内容有效。
        .PP
        \fBcompletion\fR 与 \fBman\fR 输出脚本/文档工件而非查询数据，
        不适用双轨输出原则（无机器轨）、不参与 stdin 批处理。
        .SH DEFAULT QUERY
        无管理动作时直接查询名称，默认每个名称只输出首个命中路径；
        \fB\-a\fR/\fB\-\-all\fR 输出全部命中。多个名称按输入次序处理。
        同名 resolve/path/completion/man 用 \fB\-\-\fR 消歧。
        显式请求 trace/stat/hash/relative/why/probe-version 时显示详情，quiet 时仍只输出路径。
        单名称 JSON 保持 resolve 对象；多名称与 stdin 按既有 JSONL 格式逐条输出。
        .TP
        .B \-\-read0
        仅用于 stdin 名称 \fB\-\fR，按 NUL 分帧；保留记录原文，跳过空记录，末条无需 NUL。
        \fB\-\fR 不得与其他名称混用；默认逐行输入跳过空白行。stdout 路径以 \fB\-0\fR 逐条 NUL 终止。
        .SH COMMANDS
        .TP
        \fBresolve\fR \fIcommand\fR [\fB\-\-env\fR \fIfile\fR] [\fB\-\-trace\fR] [\fB\-\-probe\-version\fR] [\fB\-\-all\fR|\fB\-a\fR] [\fB\-\-stat\fR] [\fB\-\-hash\fR] [\fB\-\-relative\fR] [\fB\-\-why\fR]
        按 PATH 顺序搜索，输出 Selected / Candidates / PATH precedence
        （只探测、不执行）。\fIcommand\fR 为 \fB\-\fR 时从 stdin 逐行批处理。
        .TP
        \fBpath\fR [\fB\-\-missing\fR] [\fB\-\-duplicates\fR] [\fB\-\-env\fR \fIfile\fR]
        PATH 诊断：健康检查（缺失目录、重复目录）；无 flag 时输出全量报告，
        存在问题时人类轨按严重性分组。
        .TP
        \fBcompletion\fR \fIbash|zsh|pwsh\fR
        补全脚本生成：输出静态补全模板到 stdout（不接受 \fB\-\-json\fR）。
        .TP
        \fBman\fR
        Man 手册页输出：输出本 roff 源到 stdout（不接受 \fB\-\-json\fR）。
        .SH OPTIONS
        全局 flag 对所有子命令可见；工件命令（completion / man）传入 \fB\-\-json\fR
        或 \fB\-0\fR/\fB\-\-zero\fR 以退出码 2 报用法错误。
        .TP
        .B \-\-json
        机器可读输出（envelope；stdin 批处理时为 JSONL）。
        .TP
        \fB\-q\fR, \fB\-\-quiet\fR
        只输出结果本身：resolve 仅打印 Selected 单行；path 仅打印目录路径本身。
        .TP
        \fB\-v\fR, \fB\-\-verbose\fR
        详细模式（说明写 stderr），可叠加 \fB\-vv\fR：级别 1 输出 PATH/PATHEXT 统计，
        级别 \(>=2 追加 resolve 逐目录探测说明。
        .TP
        .B \-\-no\-color
        禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）。
        .TP
        \fB\-0\fR, \fB\-\-zero\fR
        人类轨输出以 NUL 结尾（对接 xargs \-0）；与 \fB\-\-json\fR 互斥。
        .TP
        \fB\-h\fR, \fB\-\-help\fR
        显示帮助（含示例与退出码表）。
        .TP
        \fB\-V\fR, \fB\-\-version\fR
        显示版本号。
        .SS resolve 专属选项
        .TP
        \fB\-\-env\fR \fIfile\fR
        从 JSON 快照读取 path 原始字符串和可选 pathext 字符串（只读，普通文件含 BOM 最多 8 MiB）。
        这两个顶层字段名在 JSON 转义解码后不区分大小写，各自不能重复。重复时退出 3。
        driftx 的 path 是目录数组，不能直接用于本选项。应在原环境单独保存 PATH 原文。
        无 BOM 按 UTF-8；带 BOM 的 UTF-8、UTF-16（含 Windows PowerShell 重定向）与 UTF-32 仍可读。
        畸形或截断字节拒绝（退出码 3），不替换为 U+FFFD。
        .TP
        .B \-\-trace
        对每个候选做只读类型判定（binary / symlink / shim / script / unknown）并展示转发链。
        脚本的 call 或 exec 目标仅作线索，不验证目标是否存在，也不执行脚本。
        .TP
        .B \-\-probe\-version
        只读探测每个候选的文件版本（Windows 读 PE VERSIONINFO 资源；无法获取 → null）。
        .TP
        \fB\-a\fR, \fB\-\-all\fR
        人类轨展示全部命中：候选行标注 selected / shadowed by 1；
        \fB\-q\fR 时全部命中每行一个（GNU which \-a 形态）。
        .TP
        .B \-\-stat
        只读探测每个候选的文件大小与最后修改时间。
        .TP
        .B \-\-hash
        只读计算每个候选的内容指纹（SHA-256 前 8 字节 hex）；大文件可能耗时。
        .TP
        .B \-\-relative
        追加候选相对于当前工作目录的路径；跨根无有效相对路径时输出 null。
        .TP
        .B \-\-why
        解释进程或快照 PATH 的首选与遮蔽原因。别名和函数可能优先。
        在原终端用 PowerShell 的 Get\-Command \-Name git \-All 或 Bash 的 type \-t \-\- git 核对。
        .SS path 专属选项
        .TP
        .B \-\-missing
        仅列不存在的目录。
        .TP
        .B \-\-duplicates
        仅列重复目录（纯词法规范化判定）。
        .TP
        \fB\-\-env\fR \fIfile\fR
        从 JSON 快照文件读取 path / pathext 替代当前环境。字段和编码规则同 resolve。
        .SH EXIT STATUS
        .TP
        .B 0
        成功（resolve 命中；path 检查未发现问题；completion/man 正常输出）。
        .TP
        .B 1
        结果为否（resolve 命令未命中；path 发现缺失或重复目录）。
        .TP
        .B 2
        用法错误（管理动作的多余参数、缺少必需名称/参数、非法 flag、向工件命令传 \-\-json）。
        .TP
        .B 3
        输入无效（命令名含路径分隔符/盘符/非法字符或为空串；\-\-env 快照超限、格式或编码非法）。
        .TP
        .B 4
        资源不存在（\-\-env 快照文件不存在）。
        .TP
        .B 5
        权限不足（预留；当前对无法读取的 PATH 目录按不存在处理）。
        .TP
        .B 10\-63
        工具自定义（暂无占用）。
        .TP
        .B 124
        超时（预留，当前无长耗时操作）。
        .SH EXAMPLES
        .nf
        whichx git
        whichx \-a git
        whichx \-\- path
        .fi
        .nf
        whichx resolve dotnet                        # Selected / Candidates / PATH precedence 三段报告
        whichx resolve dotnet \-q                     # 仅输出命中路径（传统 which 形态）
        whichx resolve python \-\-all                  # 全部命中，候选行标注 selected / shadowed
        whichx resolve dotnet \-\-stat                   # 每个候选附文件大小与修改时间（只读探测）
        whichx resolve dotnet \-\-hash                   # 每个候选附内容指纹 SHA-256/64（只读计算）
        whichx resolve dotnet \-\-relative               # 每个候选附相对于 cwd 的路径
        whichx resolve python \-\-why                    # selection / shadow / lookup
        whichx \-a \-\-why \-\-trace git                  # 查看优先次序和转发线索
        whichx path \-\-missing                        # 仅缺失目录；发现任意缺失 → 退出码 1
        whichx completion bash >> ~/.bashrc           # 写入 Bash profile
        whichx man | man \-l \-                        # Linux 下直接预览（man\-db 的 \-l 读 stdin）
        .fi
        .SH SEE ALSO
        .BR which (1),
        .BR whereis (1),
        .BR type (1),
        .BR pathx (1),
        PowerShell \fBGet\-Command\fR
        .PP
        项目仓库：xutils（设计文档 docs/tools/whichx.md）。

        """;
}
