using System.CommandLine;

namespace Whichx;

/// <summary>
/// resolve 子命令：按平台规则搜索 PATH 中的候选文件（设计文档 §2.2），
/// 含 stdin 批处理、--trace / --probe-version（v0.2）与 --all（v0.3）。
/// </summary>
internal static class ResolveCommand
{
    /// <summary>resolve 的示例段（含 stdin 批处理与 v0.2 扩展，设计文档 §2.2 / §2.3 / §2.4）。</summary>
    public const string Examples = """
        示例:
          whichx resolve dotnet                       # 查看选中路径与其他候选
          whichx resolve dotnet -q                    # 只给路径
          whichx resolve git --json                   # 便于脚本读取
          whichx resolve python --all -q              # 每行一个候选路径
          whichx resolve python --all --why           # 查找同名命令为何被遮蔽
          whichx resolve python --trace               # 查看符号链接、shim 或脚本转发
          whichx resolve dotnet --probe-version       # 读取文件版本，不运行候选
          whichx resolve dotnet --stat                # 查看大小、修改时间
          whichx resolve dotnet --hash                # 比对文件内容指纹
          whichx resolve dotnet --relative            # 查看相对于当前目录的路径
          whichx resolve dotnet --env terminal-a.json # 查询另一环境的 PATH
          cat tools.txt | whichx resolve - --json     # 每条名称输出一行 JSON
        """;

    public static Command Build(GlobalOptions globals, ToolEnvironment env, bool directQuery = false)
    {
        var commandArgument = new Argument<string[]>("command")
        {
            Description = "要查找的一个或多个命令名；- 从 stdin 读取",
            Arity = ArgumentArity.OneOrMore,
        };
        var envOption = CommandRuntime.BuildEnvOption();
        var traceOption = new Option<bool>("--trace")
        {
            Description = "显示候选文件类型与符号链接、shim、脚本的转发链，脚本目标仅作线索",
        };
        var probeVersionOption = new Option<bool>("--probe-version")
        {
            Description = "读取候选文件的版本信息；无法取得时为空，不运行候选",
        };
        // --all（v0.3，设计文档 §2.5）：仅改变人类轨呈现，JSON/JSONL 输出不变
        var allOption = new Option<bool>("--all", "-a")
        {
            Description = "列出全部命中；-q 时每行一个路径",
        };
        var statOption = new Option<bool>("--stat")
        {
            Description = "只读探测每个候选的文件大小与最后修改时间",
        };
        var hashOption = new Option<bool>("--hash")
        {
            Description = "只读计算每个候选的内容指纹（SHA-256 前 8 字节 hex）；大文件可能耗时",
        };
        var relativeOption = new Option<bool>("--relative")
        {
            Description = "追加候选相对于当前工作目录的路径",
        };
        var whyOption = new Option<bool>("--why")
        {
            Description = "解释进程或快照 PATH 的优先次序，不解析调用终端的别名和函数",
        };
        var command = new Command("resolve", "查看命令的选中路径、其他候选与 PATH 优先次序");
        var read0Option = new Option<bool>("--read0") { Description = "从 stdin 按 NUL 分隔读取名称（配合 -）" };
        command.Options.Add(read0Option);
        command.Arguments.Add(commandArgument);
        command.Options.Add(envOption);
        command.Options.Add(traceOption);
        command.Options.Add(probeVersionOption);
        command.Options.Add(allOption);
        command.Options.Add(statOption);
        command.Options.Add(hashOption);
        command.Options.Add(relativeOption);
        command.Options.Add(whyOption);

        command.SetAction(parseResult =>
        {
            string[] names = parseResult.GetRequiredValue(commandArgument);
            bool read0 = parseResult.GetValue(read0Option);
            if ((names.Contains("-") && names.Length != 1) || (read0 && !(names.Length == 1 && names[0] == "-")))
            {
                Console.Error.WriteLine("whichx: - 必须单独作为输入名称；--read0 仅适用于 stdin 查询 -。");
                return ExitCodes.Usage;
            }
            RunContext ctx = RunContext.From(parseResult, globals);
            bool trace = parseResult.GetValue(traceOption);
            bool probeVersion = parseResult.GetValue(probeVersionOption);
            bool all = parseResult.GetValue(allOption);
            bool stat = parseResult.GetValue(statOption);
            bool hash = parseResult.GetValue(hashOption);
            bool relative = parseResult.GetValue(relativeOption);
            bool why = parseResult.GetValue(whyOption);
            var flags = new EnrichmentFlags(trace, probeVersion, stat, hash, relative, why);
            // --env：先加载快照替换环境，失败（不存在 4 / 非法 3）直接结束，不读 stdin
            ToolEnvironment effective;
            try
            {
                string? envFile = parseResult.GetValue(envOption);
                effective = envFile is null ? env : env.WithSnapshot(EnvSnapshot.Load(envFile));
            }
            catch (WhichxException e)
            {
                return CommandRuntime.FailEnvelope(ctx, "resolve", e);
            }
            CommandRuntime.VerboseNote(ctx, effective, resolveMode: true);
            bool pathsOnly = directQuery && !(trace || probeVersion || stat || hash || relative || why);
            return names.Length == 1 && names[0] != "-"
                ? CommandRuntime.RunResolveSingle(ctx, effective, names[0], flags, all, pathsOnly)
                : CommandRuntime.RunResolveBatch(ctx, effective, flags, all,
                    names[0] == "-" ? null : names, pathsOnly, directQuery, read0);
        });
        return command;
    }
}
