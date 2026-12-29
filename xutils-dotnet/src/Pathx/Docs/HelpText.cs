namespace Pathx;

/// <summary>
/// --help 附加段落：示例与必要的业务结果说明（conventions §1.3 / §2）。
/// 每条示例都真实可运行且有对应测试（示例即契约，conventions §6）。
/// </summary>
public static class HelpText
{
    internal static string TaskGroup(string name) => name switch
    {
        "normalize" or "same" or "resolve" => "整理写法、核对文件身份或确认实际位置",
        "absolute" or "relative" or "isabs" or "is-under" or "commonpath" => "判断和换算路径关系",
        "split" or "basename" or "dirname" or "change-extension" or "join" => "拆分和拼接文件名",
        "convert" or "uri" or "quote" => "转换路径和引用格式",
        "completion" or "man" => "补全和手册",
        _ => "其他",
    };

    internal static bool OptionApplies(string command, string option)
    {
        if (command is "completion" or "man") return option == "--help";
        if (option == "--as" && command is "resolve" or "convert" or "uri" or "quote") return false;
        if (option == "--read0" && command is "relative" or "same" or "join") return false;
        return true;
    }

    private static string BusinessResultFor(string command) => command switch
    {
        "same" => "结果：0 路径相同，1 路径不同。",
        "isabs" => "结果：0 绝对路径，1 相对路径。",
        "is-under" => "结果：0 位于基准目录内，1 不在目录内。",
        "relative" => "结果：0 已生成路径，1 两条路径跨根且无法相对化。",
        "commonpath" => "结果：0 找到公共目录，1 没有公共目录。",
        _ => "",
    };

    /// <summary>root 命令的示例段。</summary>
    public const string RootExamples = """
        示例:
          以下两条命令只处理路径文字，无需准备文件。
          pathx normalize "./src/../src/main.cpp"              # → src/main.cpp
          pathx split "D:\Project\src\main.cpp" --json         # 输出 JSON 路径组件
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
          本命令不接受 --as；直接按本任务的路径规则处理。
        """;

    /// <summary>completion 不接受任何输入/输出形态选项：输出是脚本工件而非路径数据（§2.4/§2.6 适用矩阵）。</summary>
    public const string CompletionUnsupportedNote = """
        注意:
          将输出保存为脚本文件，再由对应 shell 加载。
        """;

    /// <summary>man 同 completion 同组同规则：输出是文档工件而非路径数据（§2.6 适用矩阵）。</summary>
    public const string ManUnsupportedNote = """
        注意:
          保存后可用 man -l pathx.1 阅读。
        """;

    /// <summary>按命令名取示例、明确限制与业务结果说明。</summary>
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
            "convert" or "uri" or "quote" => $"\n\n{AsUnsupportedNote}",
            "completion" => $"\n\n{CompletionUnsupportedNote}",
            "man" => $"\n\n{ManUnsupportedNote}",
            "normalize" or "absolute" => "\n\n只整理路径写法，不检查是否存在，也不解析符号链接。",
            "same" => "\n\n默认比较路径写法。--physical 会访问文件系统并比较实际文件身份。\n硬链接指向同一个文件，内容相同的独立副本仍是两个文件。",
            "is-under" => "\n\n只判断路径写法，不解析符号链接，不能据此授予访问权限。",
            "commonpath" => "\n\n只按路径写法查找公共目录，不解析符号链接，不能当安全边界。",
            "resolve" => $"\n\n路径必须存在；会访问文件系统并跟随符号链接。\n{AsUnsupportedNote}",
            "change-extension" => "\n\n只改变路径文字，不重命名文件。",
            _ => "",
        };
        string result = BusinessResultFor(commandName);
        return $"{examples}{note}" + (result.Length == 0 ? "" : $"\n\n{result}");
    }
}
