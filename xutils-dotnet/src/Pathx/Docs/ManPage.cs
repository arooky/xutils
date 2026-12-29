namespace Pathx;

/// <summary>
/// man 子命令的内嵌静态 roff 模板（设计文档 §2.6 man，方案 b）：
/// 二进制自包含（单文件即完整交付物）、离线可用、AOT 零反射；发布产物中的 pathx.1
/// 由 CI 执行 `pathx man` 重定向生成（§9.2），单一事实来源在二进制内。
/// 语言裁决：正文中文，段落标题保留 man 英文惯例形态（NAME/SYNOPSIS/…）——NAME 段
/// 的 `pathx \- 描述` 行形态供 lexgrog/apropos 解析建 whatis 库；模板为 UTF-8，
/// 面向 man-db/groff 现代版本（经 preconv 支持，不作古老 troff 兼容性承诺）。
/// 维护约定：任何命令面变更（新增/改名子命令、选项、枚举值）必须同步更新本模板，
/// 漂移由 ManGuardTests 封堵（对齐 CompletionGuardTests 思路，§2.6 漂移守护）。
/// </summary>
public static class ManPage
{
    /// <summary>
    /// 完整 roff 源文本。.TH 行版本串与 JsonOut.ToolVersion 同源
    /// （拼接而非硬编码，ManGuardTests 断言与 --version 一致，§2.6）；
    /// .TH 日期为设计文档的修订日（docs/tools/pathx.md 顶部「修订」字段，v0.8 为 2026-11-24），
    /// 发版时需随之更新（man 惯例：.TH 第三参为最后一次实质修订日期）。
    /// 行尾固定为 LF：原始字符串字面量会携带源文件的行尾（本仓库为 CRLF），
    /// 而 roff 源的消费端是 Linux 的 man-db/groff（CI 导出的 pathx.1 亦在 linux runner 上冒烟），
    /// CR 会产生 ^M 伪影；输出不随源文件行尾漂移。
    /// </summary>
    public static readonly string Text =
        ($".TH PATHX 1 \"2026-11-24\" \"pathx {JsonOut.ToolVersion}\" \"xutils\"\n" + Body)
            .ReplaceLineEndings("\n");

    /// <summary>.TH 之后的正文（静态常量；roff 中 `\-` 为字面连字符转义）。</summary>
    private const string Body = """
        .SH NAME
        pathx \- 路径解释与转换工具
        .SH SYNOPSIS
        .B pathx
        .I subcommand
        [\fIargs\fR] [\fIflags\fR]
        .br
        .B pathx normalize
        .I path
        .br
        .B pathx absolute
        .I path
        [\fB\-\-base\fR \fIdir\fR]
        .br
        .B pathx relative
        .I from to
        [\fB\-\-base\fR \fIdir\fR]
        .br
        .B pathx split
        .I path
        .br
        .B pathx isabs
        .I path
        .br
        .B pathx same
        .I a b
        [\fB\-\-physical\fR] [\fB\-\-ci\fR]
        .br
        .B pathx resolve
        .I path
        [\fB\-P\fR|\fB\-\-physical\fR] [\fB\-L\fR|\fB\-\-logical\fR]
        .br
        .B pathx convert
        .I path
        \fB\-\-to\fR \fIwindows|unix|wsl\fR [\fB\-\-preserve\-case\fR]
        .br
        .B pathx uri
        .I path\-or\-uri
        [\fB\-\-decode\fR]
        .br
        .B pathx quote
        .I path
        [\fB\-\-shell\fR \fIauto|bash|powershell|cmd\fR] [\fB\-\-raw\fR]
        .br
        .B pathx basename
        .I path
        [\fB\-\-strip\fR \fIsuffix\fR]
        .br
        .B pathx join
        .I segment segment...
        .br
        .B pathx dirname
        .I path
        .br
        .B pathx is\-under
        .I target
        \fB\-\-base\fR \fIpath\fR [\fB\-\-or\-self\fR]
        .br
        .B pathx commonpath
        .I path path...
        .br
        .B pathx change\-extension
        .I path
        \fB\-\-to\fR \fIextension\fR
        .br
        .B pathx completion
        .I bash|zsh|pwsh
        .br
        .B pathx man
        .SH DESCRIPTION
        .B pathx
        对路径字符串做纯词法的解释、比较与转换，默认不触碰文件系统：
        任何平台都能处理任何风格的路径（盘符、UNC、\e\e?\e 前缀、POSIX），
        解释规则可用全局 \fB\-\-as\fR 强制。
        仅 \fBresolve\fR 与 \fBsame \-\-physical\fR 属物理命令（触碰文件系统、
        要求路径存在）；\fBcompletion\fR 与 \fBman\fR 输出脚本/文档工件而非路径数据。
        \fBis\-under\fR 与 \fBcommonpath\fR 是词法结果，不是文件系统安全边界
        （符号链接 / junction / 8.3 短名 / 卷大小写 / TOCTOU 均可绕过）。
        .SH COMMANDS
        .TP
        \fBnormalize\fR \fIpath\fR
        词法规范化：折叠 . 与 ..、合并重复分隔符（不触碰文件系统）。
        重定向输入必须为 UTF-8。读取并写出 NUL 清单时，单独的短横线路径写为 ./\-
        以免后续程序将其当成标准输入。
        .TP
        \fBabsolute\fR \fIpath\fR [\fB\-\-base\fR \fIdir\fR]
        词法绝对化：以 \fB\-\-base\fR（默认当前工作目录）为基准拼接并规范化，不解析符号链接。
        .TP
        \fBrelative\fR \fIfrom\fR \fIto\fR [\fB\-\-base\fR \fIdir\fR]
        词法相对化：计算从 from 到 to 的相对路径；\fB\-\-base\fR 为相对化回退阈
        （to 不在其下时回退输出绝对路径，退出码 0）。
        .TP
        \fBsplit\fR \fIpath\fR
        结构拆分：kind / root / dir / components / file_name / stem / extension / extensions。
        .TP
        \fBisabs\fR \fIpath\fR
        绝对性判定：路径是否带根（退出码 0=绝对，1=相对）。
        .TP
        \fBsame\fR \fIa\fR \fIb\fR [\fB\-\-physical\fR] [\fB\-\-ci\fR]
        同一性判断：词法（默认，\fB\-\-ci\fR 强制忽略大小写）或 \fB\-\-physical\fR
        物理身份比较（退出码 0=相同，1=不同；两选项互斥）。
        硬链接指向同一个文件。内容相同的独立副本具有不同的文件身份。
        .TP
        \fBresolve\fR \fIpath\fR [\fB\-P\fR|\fB\-\-physical\fR] [\fB\-L\fR|\fB\-\-logical\fR]
        物理解析：跟随符号链接与 junction，还原真实大小写并展开 8.3 短名（要求路径存在；
        \fB\-P\fR 先解析链接后折叠 ..（默认），\fB\-L\fR 反序，两者互斥）。
        .TP
        \fBconvert\fR \fIpath\fR \fB\-\-to\fR \fIwindows|unix|wsl\fR [\fB\-\-preserve\-case\fR]
        格式转换：windows / unix / wsl 三种风格互转（纯词法，先规范化再转换；
        \fB\-\-preserve\-case\fR 保留盘符原大小写）。
        .TP
        \fBuri\fR \fIpath\-or\-uri\fR [\fB\-\-decode\fR]
        file URI 互转（RFC 8089 + RFC 3986；缺省路径 → URI，\fB\-\-decode\fR 反向）。
        .TP
        \fBquote\fR \fIpath\fR [\fB\-\-shell\fR \fIauto|bash|powershell|cmd\fR] [\fB\-\-raw\fR]
        shell 引用：输出可安全粘贴到目标 shell 的引用/转义形式
        （\fB\-\-raw\fR 仅转义不加外层引号，cmd 下不支持）。
        .TP
        \fBbasename\fR \fIpath\fR [\fB\-\-strip\fR \fIsuffix\fR]
        末组件提取：剥除尾部分隔符后取最后一个组件，可选移除后缀（Ordinal 大小写敏感）。
        .TP
        \fBjoin\fR \fIsegment\fR \fIsegment\fR...
        词法拼接：各段之间插入符合风格的单个分隔符后套用与 normalize 相同的规范化
        （至少 2 段，少于 2 段退出码 2；根来自第一段，后段前导分隔符不重置整条路径；
        折叠 . 与 ..，根之上的 .. 吸收；空段退出码 3；
        多段参数命令，不支持 stdin 批处理，\- 视为普通字面段，传入 \fB\-\-read0\fR 退出码 2）。
        .TP
        \fBdirname\fR \fIpath\fR
        父目录提取：拆根 + 折叠组件 + 去掉最后一个组件后渲染输出（纯词法，不访问文件系统；
        无目录部分输出 \fB.\fR，纯根路径输出根本身；
        支持 stdin 批处理与 \fB\-\-read0\fR）。
        .TP
        \fBis\-under\fR \fItarget\fR \fB\-\-base\fR \fIpath\fR [\fB\-\-or\-self\fR]
        路径包含判定：目标路径是否位于基准路径之下（纯词法，不访问文件系统；
        退出码 0=是 under，1=不是 under；默认严格子目录语义，
        \fB\-\-or\-self\fR 含自身；支持 stdin 批处理与 \fB\-\-read0\fR；
        不是文件系统安全边界）。
        .TP
        \fBcommonpath\fR \fIpath\fR \fIpath\fR...
        最长公共目录：拆根 + 折叠组件后取公共前缀（纯词法，对标 Python os.path.commonpath
        的组件前缀而非字符前缀；至少 2 条；唯一参数为 \- 时从 stdin 读入全部记录再计算一次，
        产出一条结果而不是 JSONL；跨根或相对无公共组件退出码 1；混用绝对/相对退出码 3；
        不是文件系统安全边界）。
        .TP
        \fBchange\-extension\fR \fIpath\fR \fB\-\-to\fR \fIextension\fR
        替换或删除最后一个扩展名（纯词法，不访问文件系统，不做真实重命名；
        .br
        扩展名不带点，空字符串表示删除，非空不得含 . / \e；
        只改末组件，保留前缀中的 . / .. 与重复分隔符；
        纯根与末组件 . / .. 不追加扩展；支持 stdin 批处理与 \fB\-\-read0\fR）。
        .TP
        \fBcompletion\fR \fIbash|zsh|pwsh\fR
        补全脚本生成：输出静态补全模板到 stdout（不接受 \fB\-\-json\fR / \fB\-\-as\fR /
        \fB\-0\fR / \fB\-\-read0\fR）。
        .TP
        \fBman\fR
        Man 手册页输出：输出本 roff 源到 stdout（不接受 \fB\-\-json\fR / \fB\-\-as\fR /
        \fB\-0\fR / \fB\-\-read0\fR）。
        cmd 引用仅用于直接调用原生程序；含 %、!、双引号、NUL、CR/LF 返回 unquotable（3），不适用于 CALL、二次解析或内建命令。
        .SH OPTIONS
        全局 flag 对所有子命令可见；向不适用命令显式传入以退出码 2 报用法错误
        （适用矩阵见设计文档 §2.6）。
        .TP
        .B \-\-json
        机器可读输出（envelope；stdin 批处理时为 JSONL）。与 \fB\-0\fR 互斥。
        .TP
        \fB\-q\fR, \fB\-\-quiet\fR
        只输出结果本身，抑制提示性信息。
        .TP
        \fB\-v\fR, \fB\-\-verbose\fR
        详细模式（词法处理说明写 stderr）。
        .TP
        .B \-\-no\-color
        禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）。
        .TP
        \fB\-\-as\fR \fIauto|windows|unix\fR
        平台风格：输入解释规则 + 输出分隔符（resolve / convert / uri / quote 不接受）。
        .TP
        \fB\-0\fR, \fB\-\-zero\fR
        人类轨输出以 NUL（\e0）结尾代替换行（与 \fB\-\-json\fR 互斥）。
        .TP
        .B \-\-read0
        stdin 批处理时以 NUL 为记录终止符读取（对接 find \-print0；
        仅路径参数为 \- 触发批处理时可用，否则退出码 2）。
        最后一条非空记录缺少 NUL 也会处理。normalize 配合 \-0 会为输出补上 NUL，
        normalize 遇到空记录会报错并继续。先检查生产者退出状态和原始清单，转换后的输出无法证明清单完整。
        按行或按 NUL 逐条处理时，诊断标明从 1 开始的输入记录号。NUL 记录中的换行不另计。
        .TP
        \fB\-h\fR, \fB\-\-help\fR
        显示帮助（含示例与退出码表）。
        .TP
        \fB\-V\fR, \fB\-\-version\fR
        显示版本号。
        .SH EXIT STATUS
        .TP
        .B 0
        成功（含 same 判定为“相同”、isabs 判定为“绝对”、relative \-\-base 回退输出绝对路径、man 成功输出、\-\-read0 空流 0 条记录、join 拼接成功、dirname 提取成功、is\-under 判定为“是 under”、commonpath 计算出公共目录、change\-extension 替换或删除扩展名成功）。
        .TP
        .B 1
        结果为否（same 不同；isabs 相对；relative 跨根无相对路径；is\-under 不是 under；commonpath 无公共目录），或标准流读写失败。
        .TP
        .B 2
        用法错误（未知子命令、缺少必需参数、非法 flag、互斥选项组合、向不适用命令传选项、非批处理传 \-\-read0、man 多余参数、join 少于 2 段或 \-\-as 非法值、dirname/is\-under \-\-as 非法值、is\-under 缺少 \-\-base、commonpath 少于 2 条、change\-extension 缺少 \-\-to）。
        .TP
        .B 3
        输入无效（空路径或空记录、join 空段、dirname/is\-under 空路径、commonpath 空路径或混用绝对/相对、change\-extension 空路径或非法扩展名、不支持的转换组合、非 file URI、非法 URI 编码、符号链接循环、cmd 下不可引用）。
        .TP
        .B 4
        资源不存在（resolve / same \-\-physical 的路径含中间组件不存在）。
        .TP
        .B 5
        权限不足（resolve / same \-\-physical 遇到无权访问的中间目录）。
        .TP
        .B 124
        超时（预留，当前无长耗时操作）。
        .SH EXAMPLES
        .nf
        pathx normalize "./src/../src/main.cpp"        # → src/main.cpp
        pathx split "D:\eProject\esrc\emain.cpp" \-\-json
        pathx convert "C:\eUsers\eUser\eProject" \-\-to wsl   # → /mnt/c/Users/User/Project
        pathx join \-\-as unix usr local bin          # → usr/local/bin
        pathx dirname a/b/c.txt                        # → a/b
        pathx is\-under \-\-base /usr /usr/local/bin   # → true（退出码 0）
        pathx commonpath /usr/lib /usr/local/lib       # → /usr
        pathx change\-extension a.tar.gz \-\-to txt    # → a.tar.txt
        find . \-name '*.cpp' \-print0 | pathx normalize \- \-\-read0 \-0 | xargs \-0 \-n1 echo
        pathx man > pathx.1                            # 生成 man 页源文件
        .fi
        .SH SEE ALSO
        .BR realpath (1),
        .BR basename (1),
        .BR cygpath (1),
        .BR xargs (1)
        .PP
        项目仓库：xutils（设计文档 docs/tools/pathx.md）。

        """;
}
