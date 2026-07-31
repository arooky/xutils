namespace Whichx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例与设计文档逐字一致且有对应测试（示例即契约，conventions §6）。
/// </summary>
public static class HelpText
{
    /// <summary>退出码表（设计文档 §3；v0.2 起加入 --env 相关的 3 / 4）。</summary>
    public const string ExitCodeTable = """
        退出码:
          0   成功（resolve 命中；path 检查未发现问题）
          1   结果为否（resolve 命令未命中；path 发现缺失或重复目录）
          2   用法错误（未知子命令、缺少必需参数、非法 flag）
          3   输入无效（命令名含路径分隔符/盘符/非法字符或为空串；--env 快照格式非法）
          4   资源不存在（--env 快照文件不存在）
        """;

    /// <summary>root 命令的示例段。</summary>
    public const string RootExamples = """
        示例:
          whichx resolve dotnet          # → Selected / Candidates / PATH precedence 三段报告
          whichx path --missing          # 仅缺失目录；发现任意缺失 → 退出码 1
        """;

    /// <summary>resolve 的示例段（含 stdin 批处理与 v0.2 扩展，设计文档 §2.2 / §2.3 / §2.4）。</summary>
    public const string ResolveExamples = """
        示例:
          whichx resolve dotnet          # → Selected / Candidates / PATH precedence 三段报告
          whichx resolve dotnet -q       # → 仅输出 C:\Program Files\dotnet\dotnet.exe（传统 which 形态）
          whichx resolve git --json      # → 标准 envelope（见设计文档 §4.1）
          whichx resolve python --all           # → Candidates 每行标注 selected / shadowed by 1
          whichx resolve python --all -q        # → 全部命中每行一个（GNU which -a 形态）
          whichx resolve python --trace          # → 每个候选附类型与转发目标（shim / symlink / script）
          whichx resolve dotnet --probe-version          # → 每个候选附文件版本（只读探测，可为 null）
          whichx resolve dotnet --env terminal-a.json     # 在快照环境下解析（对比 = 两次调用 + diff）
          Get-Content tools.txt | whichx resolve -        # stdin 逐行批处理
          cat tools.txt | whichx resolve - --json         # 每行一个 JSON 对象（JSONL）
        """;

    /// <summary>path 的示例段（设计文档 §2.2）。</summary>
    public const string PathExamples = """
        示例:
          whichx path                    # 全量报告；无问题 → 退出码 0
          whichx path --missing          # 仅缺失目录；发现任意缺失 → 退出码 1
          whichx path --duplicates --json
        """;

    /// <summary>按命令名取"示例 + 退出码表"附加段。</summary>
    public static string ExtraFor(string commandName)
    {
        string examples = commandName switch
        {
            "resolve" => ResolveExamples,
            "path" => PathExamples,
            _ => RootExamples,
        };
        return $"{examples}\n\n{ExitCodeTable}";
    }
}
