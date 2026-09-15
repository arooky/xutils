using System.CommandLine;

namespace Whichx;

/// <summary>
/// resolve 子命令：命令解析（设计文档 §2.2）——执行与操作系统一致的 PATH 搜索，
/// 含 stdin 批处理、--trace / --probe-version（v0.2）与 --all（v0.3）。
/// </summary>
internal static class ResolveCommand
{
    /// <summary>resolve 的示例段（含 stdin 批处理与 v0.2 扩展，设计文档 §2.2 / §2.3 / §2.4）。</summary>
    public const string Examples = """
        示例:
          whichx resolve dotnet          # → Selected / Candidates / PATH precedence 三段报告
          whichx resolve dotnet -q       # → 仅输出 C:\Program Files\dotnet\dotnet.exe（传统 which 形态）
          whichx resolve git --json      # → 标准 envelope（见设计文档 §4.1）
          whichx resolve python --all           # → Candidates 每行标注 selected / shadowed by 1
          whichx resolve python --all -q        # → 全部命中每行一个（GNU which -a 形态）
          whichx resolve python --trace          # → 每个候选附类型与转发目标（shim / symlink / script）
          whichx resolve dotnet --probe-version          # → 每个候选附文件版本（只读探测，可为 null）
          whichx resolve dotnet --stat                   # → 每个候选附文件大小与修改时间（只读探测）
          whichx resolve dotnet --hash                   # → 每个候选附内容指纹 SHA-256/64（只读计算）
          whichx resolve dotnet --relative               # → 每个候选附相对于当前工作目录的路径
          whichx resolve python --why                    # → 选中原因、遮蔽分类与查找范围（本进程 PATH，非父 shell）
          whichx resolve python --all --why              # → --all 标注附带遮蔽原因
          whichx resolve python --why --json             # → candidates[].shadow + selection + lookup
          whichx resolve dotnet --env terminal-a.json     # 在快照环境下解析（对比 = 两次调用 + diff）
          Get-Content tools.txt | whichx resolve -         # stdin 逐行批处理
          cat tools.txt | whichx resolve - --json         # 每行一个 JSON 对象（JSONL）
        """;

    public static Command Build(GlobalOptions globals, ToolEnvironment env)
    {
        var commandArgument = new Argument<string>("command")
        {
            Description = "要解析的命令名；使用 - 从 stdin 逐行读入",
        };
        var envOption = CommandRuntime.BuildEnvOption();
        var traceOption = new Option<bool>("--trace")
        {
            Description = "对每个候选做只读类型判定（binary / symlink / shim / script / unknown）并展示转发链，绝不执行候选",
        };
        var probeVersionOption = new Option<bool>("--probe-version")
        {
            Description = "只读探测每个候选的文件版本（Windows 读 PE VERSIONINFO 资源；无法获取 → null），绝不执行目标命令",
        };
        // --all（v0.3，设计文档 §2.5）：仅改变人类轨呈现，JSON/JSONL 输出不变
        var allOption = new Option<bool>("--all", "-a")
        {
            Description = "人类轨展示全部命中：候选行标注 selected / shadowed by 1；-q 时全部命中每行一个（GNU which -a 形态）",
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
            Description = "解释选中原因、候选遮蔽分类与查找范围（本进程 PATH，非父 shell 的 alias/function/builtin）",
        };
        var command = new Command("resolve", "命令解析：执行与操作系统一致的 PATH 搜索，输出 Selected / Candidates / PATH precedence（只探测、不执行）");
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
            string name = parseResult.GetRequiredValue(commandArgument);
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
            return name == "-"
                ? CommandRuntime.RunResolveBatch(ctx, effective, flags, all)
                : CommandRuntime.RunResolveSingle(ctx, effective, name, flags, all);
        });
        return command;
    }
}
