namespace Pathx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都真实可运行且有对应测试（示例即契约，conventions §6）。
/// </summary>
public static class HelpText
{
    /// <summary>退出码表（设计文档 §3；4 / 5 仅由 resolve 与 same --physical 产生）。</summary>
    public const string ExitCodeTable = """
        退出码:
          0   成功（含 same 判定为“相同”、isabs 判定为“绝对”、relative --base 回退输出绝对路径、man 成功输出、--read0 空流 0 条记录、join 拼接成功、dirname 提取成功、is-under 判定为“是 under”、commonpath 计算出公共目录、change-extension 替换或删除扩展名成功）
          1   结果为否（same 不同；isabs 相对；relative 跨根无相对路径，含 --base 下 from/to 跨根；is-under 不是 under；commonpath 无公共目录）
          2   用法错误（未知子命令、缺少必需参数、非法 flag、互斥选项组合含 -0 与 --json 并用、向不适用命令传 --as/-0/--json、--strip 空值或重复、非批处理或不适用命令传 --read0、man 多余参数、join 少于 2 段或 --as 非法值、dirname/is-under --as 非法值、is-under 缺少 --base、commonpath 少于 2 条、change-extension 缺少 --to）
          3   输入无效（空路径或空 base、--read0 空记录、join 空段、dirname/is-under 空路径、commonpath 空路径或混用绝对/相对、change-extension 空路径或非法扩展名、不支持的转换组合、非 file URI、非法 URI 编码、符号链接循环、cmd 下不可引用）
          4   资源不存在（resolve / same --physical 的路径含中间组件不存在）
          5   权限不足（resolve / same --physical 遇到无权访问的中间目录）
        """;

    /// <summary>root 命令的示例段。</summary>
    public const string RootExamples = """
        示例:
          pathx normalize "./src/../src/main.cpp"              # → src/main.cpp
          pathx split "D:\Project\src\main.cpp" --json         # 结构拆分的机器轨输出
        """;

    /// <summary>normalize 的示例段（转发 NormalizeCommand.Examples，就近维护于命令类）。</summary>
    public const string NormalizeExamples = NormalizeCommand.Examples;

    /// <summary>absolute 的示例段（转发 AbsoluteCommand.Examples）。</summary>
    public const string AbsoluteExamples = AbsoluteCommand.Examples;

    /// <summary>relative 的示例段（转发 RelativeCommand.Examples）。</summary>
    public const string RelativeExamples = RelativeCommand.Examples;

    /// <summary>split 的示例段（转发 SplitCommand.Examples）。</summary>
    public const string SplitExamples = SplitCommand.Examples;

    /// <summary>isabs 的示例段（转发 IsAbsCommand.Examples）。</summary>
    public const string IsAbsExamples = IsAbsCommand.Examples;

    /// <summary>same 的示例段（转发 SameCommand.Examples）。</summary>
    public const string SameExamples = SameCommand.Examples;

    /// <summary>resolve 的示例段（转发 ResolveCommand.Examples）。</summary>
    public const string ResolveExamples = ResolveCommand.Examples;

    /// <summary>convert 的示例段（转发 ConvertCommand.Examples）。</summary>
    public const string ConvertExamples = ConvertCommand.Examples;

    /// <summary>uri 的示例段（转发 UriCommand.Examples）。</summary>
    public const string UriExamples = UriCommand.Examples;

    /// <summary>quote 的示例段（转发 QuoteCommand.Examples）。</summary>
    public const string QuoteExamples = QuoteCommand.Examples;

    /// <summary>basename 的示例段（转发 BasenameCommand.Examples）。</summary>
    public const string BasenameExamples = BasenameCommand.Examples;

    /// <summary>join 的示例段（转发 JoinCommand.Examples，唯一事实源在命令类）。</summary>
    public const string JoinExamples = JoinCommand.Examples;

    /// <summary>dirname 的示例段（转发 DirnameCommand.Examples）。</summary>
    public const string DirnameExamples = DirnameCommand.Examples;

    /// <summary>is-under 的示例段（转发 IsUnderCommand.Examples）。</summary>
    public const string IsUnderExamples = IsUnderCommand.Examples;

    /// <summary>commonpath 的示例段（转发 CommonPathCommand.Examples）。</summary>
    public const string CommonPathExamples = CommonPathCommand.Examples;

    /// <summary>change-extension 的示例段（转发 ChangeExtensionCommand.Examples）。</summary>
    public const string ChangeExtensionExamples = ChangeExtensionCommand.Examples;

    /// <summary>completion 的示例段（转发 CompletionCommand.Examples）。</summary>
    public const string CompletionExamples = CompletionCommand.Examples;

    /// <summary>man 的示例段（转发 ManCommand.Examples）。</summary>
    public const string ManExamples = ManCommand.Examples;

    /// <summary>
    /// 不接受 --as 的命令在帮助中显式声明：全局 --as 对所有子命令可见（以支持
    /// `pathx --as unix normalize ...` 的前置写法），但向不适用命令传入仍以退出码 2 报错（§2.3 适用矩阵）。
    /// </summary>
    public const string AsUnsupportedNote = """
        注意:
          本命令不接受 --as（全局选项对所有子命令可见）：显式传入将以退出码 2 报用法错误。
        """;

    /// <summary>completion 不接受任何输入/输出形态选项：输出是脚本工件而非路径数据（§2.4/§2.6 适用矩阵）。</summary>
    public const string CompletionUnsupportedNote = """
        注意:
          本命令不接受 --json / --as / -0 / --read0（输出是脚本工件）：显式传入将以退出码 2 报用法错误。
        """;

    /// <summary>man 同 completion 同组同规则：输出是文档工件而非路径数据（§2.6 适用矩阵）。</summary>
    public const string ManUnsupportedNote = """
        注意:
          本命令不接受 --json / --as / -0 / --read0（输出是文档工件）：显式传入将以退出码 2 报用法错误。
        """;

    /// <summary>按命令名取"示例 + 退出码表"附加段。</summary>
    public static string ExtraFor(string commandName)
    {
        string examples = commandName switch
        {
            "normalize" => NormalizeExamples,
            "absolute" => AbsoluteExamples,
            "relative" => RelativeExamples,
            "split" => SplitExamples,
            "isabs" => IsAbsExamples,
            "same" => SameExamples,
            "resolve" => ResolveExamples,
            "convert" => ConvertExamples,
            "uri" => UriExamples,
            "quote" => QuoteExamples,
            "basename" => BasenameExamples,
            "join" => JoinExamples,
            "dirname" => DirnameExamples,
            "is-under" => IsUnderExamples,
            "commonpath" => CommonPathExamples,
            "change-extension" => ChangeExtensionExamples,
            "completion" => CompletionExamples,
            "man" => ManExamples,
            _ => RootExamples,
        };
        // resolve / convert / uri / quote 不接受 --as（same 仅 --physical 模式不接受，已写入选项描述）；
        // completion / man 连 --json / -0 / --read0 也不接受（§2.4/§2.6 适用矩阵）
        string note = commandName switch
        {
            "resolve" or "convert" or "uri" or "quote" => $"\n\n{AsUnsupportedNote}",
            "completion" => $"\n\n{CompletionUnsupportedNote}",
            "man" => $"\n\n{ManUnsupportedNote}",
            _ => "",
        };
        return $"{examples}{note}\n\n{ExitCodeTable}";
    }
}
