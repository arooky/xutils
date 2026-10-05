namespace Whichx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例与设计文档逐字一致且有对应测试（示例即契约，conventions §6）。
/// 子命令示例就近维护于命令类（Cli/Commands/），本类仅做 const 转发（编译期折叠，help 输出不变）。
/// </summary>
public static class HelpText
{
    /// <summary>退出码表（设计文档 §3；v0.2 起加入 --env 相关的 3 / 4；v0.5 起 -0/--zero 与 --json 互斥归入 2）。</summary>
    public const string ExitCodeTable = """
        退出码:
          0   成功（resolve 命中；path 检查未发现问题）
          1   结果为否（resolve 命令未命中；path 发现缺失或重复目录）
          2   用法错误（未知子命令、缺少必需参数、非法 flag、互斥 flag 组合如 -0/--zero × --json）
          3   输入无效（命令名含路径分隔符/盘符/非法字符或为空串；--env 快照格式或编码非法）
          4   资源不存在（--env 快照文件不存在）
        """;

    /// <summary>root 命令的示例段。</summary>
    public const string RootExamples = """
        示例:
          whichx resolve dotnet          # → Selected / Candidates / PATH precedence 三段报告
          whichx path --missing          # 仅缺失目录；发现任意缺失 → 退出码 1
        """;

    /// <summary>resolve 的示例段（转发 ResolveCommand.Examples，就近维护于命令类；含 stdin 批处理与 v0.2 扩展）。</summary>
    public const string ResolveExamples = ResolveCommand.Examples;

    /// <summary>path 的示例段（转发 PathCommand.Examples）。</summary>
    public const string PathExamples = PathCommand.Examples;

    /// <summary>completion 的示例段（转发 CompletionCommand.Examples）。</summary>
    public const string CompletionExamples = CompletionCommand.Examples;

    /// <summary>man 的示例段（转发 ManCommand.Examples）。</summary>
    public const string ManExamples = ManCommand.Examples;

    /// <summary>按命令名取"示例 + 退出码表"附加段。</summary>
    public static string ExtraFor(string commandName)
    {
        string examples = commandName switch
        {
            "resolve" => ResolveExamples,
            "path" => PathExamples,
            "completion" => CompletionExamples,
            "man" => ManExamples,
            _ => RootExamples,
        };
        return $"{examples}\n\n{ExitCodeTable}";
    }
}
