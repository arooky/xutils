namespace Kvx;

/// <summary>
/// man 子命令的内嵌静态 roff 模板（设计文档 §2.7）。
/// 二进制自包含、离线可用、AOT 零反射。正文中文，段落标题保留 man 英文惯例形态。
/// 行尾固定 LF。连字符按 roff 写成 \-。命令面漂移由 ManGuardTests 封堵。
/// </summary>
internal static class ManPage
{
    /// <summary>
    /// 完整 roff 源文本。.TH 行版本串与 JsonOut.ToolVersion 同源
    /// （拼接而非硬编码，与 --version 一致）。
    /// </summary>
    public static readonly string Text =
        ($".TH KVX 1 \"2026-12-13\" \"kvx {JsonOut.ToolVersion}\" \"xutils\"\n" + Body)
            .ReplaceLineEndings("\n");

    private const string Body = """
        .mso zh.tmac
        .SH NAME
        kvx \- 简单 key=value 配置只读检查
        .SH SYNOPSIS
        .B kvx
        .I subcommand
        [\fIargs\fR] [\fIflags\fR]
        .br
        .B kvx inspect
        [\fB\-\-format\fR \fItoml|auto|yaml\fR] \fIfile\fR
        .br
        .B kvx get
        [\fB\-\-format\fR \fItoml|auto|yaml\fR] [\fB\-\-section\fR \fIname\fR] \fIfile\fR \fIkey\fR
        .br
        .B kvx diff
        [\fB\-\-keys\-only\fR] [\fB\-\-format\fR \fItoml|auto|yaml\fR] \fIleft\fR \fIright\fR
        .br
        .B kvx check
        \-\-template \fItemplate\fR \fIfile\fR [\-\-non\-empty] [\-\-reject\-extra] [\-\-type \fIkey:type\fR]
        .br
        .B kvx check
        \-\-rules \fIrules.json\fR \fIfile\fR
        .br
        .B kvx completion
        .I bash|zsh|pwsh
        .br
        .B kvx man
        .SH DESCRIPTION
        .B kvx
        只读检查简单配置文件（.env / .properties / 带 [section] 的 INI 子集；
        显式 \fB\-\-format toml\fR 时为 TOML 标量子集；\fB\-\-format auto\fR 只按文件名后缀推断）：inspect 列出键、get 取一键、
        diff 只读比较两份文档，最多一侧从 stdin 读取整份文档。不是 jq，禁止 set / 写回，也不做合并。
        .PP
        \fBcompletion\fR 与 \fBman\fR 输出脚本/文档工件而非查询数据，
        不适用双轨输出原则（无机器轨）、不参与 stdin。
        模板是编译期常量，不做运行时生成。
        .SH COMMANDS
        .TP
        \fBinspect\fR \fIfile\fR
        列出文件中的键（默认不打印值）。\fIfile\fR 为 \fB\-\fR 时从 stdin 读取整个文档。
        .TP
        \fBget\fR \fIfile\fR \fIkey\fR
        读取一个键。键不存在时退出码 1。
        .TP
        \fBdiff\fR \fIleft\fR \fIright\fR
        只读比较两份映射。有差异时退出码 1。
        参数精确为 \fB\-\fR 时，这一侧从 stdin 读取整份文档；最多一侧可以是 \fB\-\fR。
        两侧都是 \fB\-\fR 时在读取前拒绝（退出码 2）。\fB./\-\fR 仍是普通文件。
        .TP
        \fBcheck\fR \fIfile\fR
        以模板限定名逐键检查目标。缺失、任一侧重复均返回 1。默认允许额外键和空值。
        最多一侧可以是 \fB\-\fR，两侧共用一种格式，auto 要求文件名后缀可识别且方言一致。
        先读模板再读目标，不写回。详细模式和 JSON 也只显示键、次数与问题，不显示值。
        精简模式仅输出 valid 或 invalid。不能与 \fB\-\-reveal\fR 同用。
        .TP
        \fBcompletion\fR \fIbash|zsh|pwsh\fR
        补全脚本生成：输出静态补全模板到 stdout（不接受 \fB\-\-json\fR / \fB\-\-format\fR / \fB\-\-reveal\fR）。
        .TP
        \fBman\fR
        Man 手册页输出：输出本 roff 源到 stdout（不接受 \fB\-\-json\fR / \fB\-\-format\fR / \fB\-\-reveal\fR）。
        .SH OPTIONS
        \fB\-\-json\fR、\fB\-q\fR/\fB\-\-quiet\fR、\fB\-v\fR/\fB\-\-verbose\fR、\fB\-\-no\-color\fR
        对所有子命令可见。工件命令传入 \fB\-\-json\fR 以退出码 2 报用法错误；
        \fB\-q\fR / \fB\-v\fR / \fB\-\-no\-color\fR 在工件命令上静默无效果。
        \fB\-\-format\fR 支持所有数据命令，\fB\-\-reveal\fR 只支持 inspect / get / diff。
        .TP
        .B \-\-json
        机器可读输出（envelope）。与人类轨来自同一结果模型。
        .TP
        \fB\-q\fR, \fB\-\-quiet\fR
        只输出结果本身（inspect/diff 仅键；get 仅值）。与 \fB\-v\fR / \fB\-\-reveal\fR 同现时 \fB\-q\fR 优先。
        .TP
        \fB\-v\fR, \fB\-\-verbose\fR
        inspect 显示最后赋值行号和出现次数，普通 diff 显示分类计数。详细模式不打开值显示。
        .TP
        .B \-\-keys\-only
        仅 diff。只比较限定键和出现次数，缺键或次数不等返回 1，忽略值差异。
        两侧重复次数相同仍列出重复，精简模式只列差异。JSON 和详细模式均不含原值。
        与 \fB\-\-reveal\fR 同用在读取前返回 2。
        .TP
        .B \-\-no\-color
        禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）。
        .TP
        .B \-\-reveal
        inspect 和普通 diff 在文本或 JSON 中显示原值，包括敏感值。
        默认 JSON 省略 entries[].value 及 different[].left 和 right。get 始终查询指定键的值。
        来源路径与键名仍然可见。check 和仅比较键时不能使用此选项。
        .TP
        \fB\-\-format\fR \fItoml|auto|yaml\fR
        输入方言。仅允许小写 toml、auto 或 yaml。缺省走 env/INI，不看文件名。toml 与 yaml 不看后缀。
        yaml 只接受单文档根映射、嵌套映射和字符串叶子；键段不含点，父路径投影为 section.key。
        拒绝序列、复杂键、anchor/alias、merge key、显式 tag、plain null 与省略值、多文档。
        深度最多 64（根为 1）、叶子赋值最多 100000（含重复）；无部分结果，结构错误退出码 3。
        标量保留解码文本；重复标量首次顺序、最后值与行号、总次数；重复映射及形状冲突拒绝。
        auto 只按文件名后缀推断，不嗅探内容：.yaml / .yml → 有限 YAML；.toml → TOML 子集；.env / .ini → env/INI（大小写不敏感，
        含文件名恰为 .env）。
        .br
        \&.env.local、无后缀与其他后缀返回
        .B unsupported_format
        （退出码 3），不回退。
        auto 遇到精确 \fB\-\fR（含 diff 任一侧）在读取前退出码 2；diff 两侧推断方言不同也在读取前退出码 2。
        get 的 \fB\-\-section\fR 按推断后的方言校验。未知取值 → 退出码 2。
        可写在数据子命令前或后。completion / man 不注册本选项。
        .TP
        \fB\-h\fR, \fB\-\-help\fR
        显示帮助（含示例与退出码表）。
        .TP
        \fB\-V\fR, \fB\-\-version\fR
        显示版本号（kvx 与语义化版本）。
        .SS check 专属选项
        .TP
        .B \-\-rules file
        指定 UTF-8 JSON 规则文件。必须列出 required 数组，可选 types 对象和 non_empty、reject_extra 布尔值。
        不能同时指定模板、非空、额外键或类型选项。仅目标可用标准输入，格式选项只作用于目标。
        .TP
        .B \-\-template file
        指定一次必需键模板。模板中的示例值不影响判断。
        .TP
        .B \-\-non\-empty
        模板声明的键在目标中的最后一次赋值不得为空串或纯空白。
        .TP
        .B \-\-reject\-extra
        禁止目标出现模板外的键。
        .TP
        .B \-\-type key:type
        对模板中的限定键设定目标文本类型，可重复指定不同键。按最后一次赋值判断，不推断模板类型。
        integer 为有符号十进制 Int64，number 为有限 Double（小数点或指数可选），
        boolean 仅小写 true 或 false，string 允许任意文本。数值不接受空白、分组符或 NUL。
        .SS get 专属选项
        .TP
        \fB\-\-section\fR \fIname\fR
        节名，与 \fIkey\fR 组成限定名 section.key。YAML 为合法键段组成的点分父路径，TOML 表名不含点。
        仅 get。inspect / diff / completion / man 不注册。
        .SH EXIT STATUS
        .TP
        .B 0
        成功（inspect 解析成功；get 键存在；diff 映射相同；check 通过；completion/man 正常输出）。
        .TP
        .B 1
        结果为否（get 键不存在；diff 映射不同；check 未通过）。completion/man 不使用。
        .TP
        .B 2
        用法错误（未知子命令、缺少或多余参数、未知 flag、未知 \-\-format；
        completion 缺 shell 或 shell 非法；man 多余参数；
        向工件命令传入 \-\-json 或未注册的 \-\-format / \-\-reveal / \-\-section；
        diff 两侧都是 \-；\-\-format auto 遇到 \- 或 diff 两侧推断方言不同）。
        .TP
        .B 3
        输入无效（非法 UTF-8、非法行、空路径、非普通文件、空键名、非法节名、\-\-format auto 不支持的后缀）。
        .TP
        .B 4
        资源不存在（文件不存在）。
        .TP
        .B 5
        权限不足（无权读取该文件）。
        .TP
        .B 10\-63
        工具自定义（暂无占用）。
        .TP
        .B 124
        超时（预留，当前无超时控制）。
        .SH EXAMPLES
        .nf
        kvx inspect app.env
        kvx get app.env DB_HOST
        kvx inspect \-\-format toml app.toml
        kvx inspect \-\-format auto app.toml
        kvx inspect \-\-format yaml app.yaml
        kvx get \-\-format yaml \-\-section database.connection app.yaml host
        kvx diff \-\-format yaml left.yaml right.yml
        kvx diff dev.env prod.env
        kvx diff \-\-keys\-only dev.env prod.env
        kvx diff \- right.env
        kvx diff left.env \-
        kvx check \-\-rules rules.json .env \-\-json
        kvx check \-\-template .env.example .env
        kvx check \-\-template .env.example .env \-\-non\-empty \-\-reject\-extra \-\-type PORT:integer \-\-json
        kvx completion bash
        kvx man
        .fi
        .SH SEE ALSO
        .BR envx (1)
        .PP
        项目仓库：xutils（设计文档 docs/tools/kvx.md）。

        """;
}
