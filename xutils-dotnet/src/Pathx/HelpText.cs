namespace Pathx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都真实可运行且有对应测试（示例即契约，conventions §6）。
/// </summary>
public static class HelpText
{
    /// <summary>退出码表（设计文档 §3；v0.1 实际可能出现的退出码仅 0 / 1 / 2 / 3）。</summary>
    public const string ExitCodeTable = """
        退出码:
          0   成功
          1   结果为否（relative 跨盘符 / 不同 UNC 根无相对路径）
          2   用法错误（未知子命令、缺少必需参数、非法 flag）
          3   输入无效（如空路径）
        """;

    /// <summary>root 命令的示例段。</summary>
    public const string RootExamples = """
        示例:
          pathx normalize "./src/../src/main.cpp"              # → src/main.cpp
          pathx split "D:\Project\src\main.cpp" --json         # 结构拆分的机器轨输出
        """;

    /// <summary>normalize 的示例段。</summary>
    public const string NormalizeExamples = """
        示例:
          pathx normalize "./src/../src/main.cpp"              # → src/main.cpp
          pathx normalize "C:\proj\.\a\..\b\"                  # → C:\proj\b
          pathx normalize "C:/proj/./a/../b" --as windows      # → C:\proj\b
        """;

    /// <summary>absolute 的示例段。</summary>
    public const string AbsoluteExamples = """
        示例:
          pathx absolute "src\Program.cs" --base "D:\Project"  # → D:\Project\src\Program.cs
          pathx absolute "D:\data\..\logs" --base "C:\ignored" # 已带根仅规范化 → D:\logs
        """;

    /// <summary>relative 的示例段。</summary>
    public const string RelativeExamples = """
        示例:
          pathx relative "D:\Project\src" "D:\Project\tests"   # → ..\tests
          pathx relative "/a/b" "/a/c/d"                       # → ../c/d
        """;

    /// <summary>split 的示例段。</summary>
    public const string SplitExamples = """
        示例:
          pathx split "D:\Project\src\main.cpp"                # 人类轨：对齐的键值块
          pathx split "archive.tar.gz" --json                  # extensions 为 ["tar","gz"]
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
            _ => RootExamples,
        };
        return $"{examples}\n\n{ExitCodeTable}";
    }
}
