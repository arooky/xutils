using System.CommandLine;

namespace Whichx;

/// <summary>
/// path 子命令：PATH 诊断（设计文档 §2.2）——健康检查（缺失目录、重复目录），
/// 无 flag 时输出全量报告（存在问题时人类轨按严重性分组，设计文档 §2.5）。
/// </summary>
internal static class PathCommand
{
    /// <summary>path 的示例段（设计文档 §2.2）。</summary>
    public const string Examples = """
        示例:
          whichx path                    # 全量报告；无问题 → 退出码 0
          whichx path --missing          # 仅缺失目录；发现任意缺失 → 退出码 1
          whichx path --duplicates --json
        """;

    public static Command Build(GlobalOptions globals, ToolEnvironment env)
    {
        var missingOption = new Option<bool>("--missing")
        {
            Description = "仅列不存在的目录",
        };
        var duplicatesOption = new Option<bool>("--duplicates")
        {
            Description = "仅列重复目录（纯词法规范化判定）",
        };
        var envOption = CommandRuntime.BuildEnvOption();
        var command = new Command("path", "PATH 诊断：健康检查（缺失目录、重复目录）；无 flag 时输出全量报告");
        command.Options.Add(missingOption);
        command.Options.Add(duplicatesOption);
        command.Options.Add(envOption);

        command.SetAction(parseResult =>
        {
            RunContext ctx = RunContext.From(parseResult, globals);
            bool filterMissing = parseResult.GetValue(missingOption);
            bool filterDuplicates = parseResult.GetValue(duplicatesOption);
            // --env：在快照环境下诊断 PATH（设计文档 §2.3：resolve 与 path 均接受）
            ToolEnvironment effective;
            try
            {
                string? envFile = parseResult.GetValue(envOption);
                effective = envFile is null ? env : env.WithSnapshot(EnvSnapshot.Load(envFile));
            }
            catch (WhichxException e)
            {
                return CommandRuntime.FailEnvelope(ctx, "path", e);
            }
            return CommandRuntime.RunPath(ctx, effective, filterMissing, filterDuplicates);
        });
        return command;
    }
}
