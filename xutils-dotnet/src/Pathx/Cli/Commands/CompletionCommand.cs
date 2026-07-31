using System.CommandLine;

namespace Pathx;

/// <summary>completion 子命令：静态补全脚本模板输出（设计文档 §2.4）。输出是脚本工件而非路径数据。</summary>
internal static class CompletionCommand
{
    /// <summary>completion 的示例段（设计文档 §2.4 completion 代码块）。</summary>
    public const string Examples = """
        示例:
          pathx completion bash >> ~/.bashrc        # 写入 profile
          pathx completion pwsh >> $PROFILE         # PowerShell 7+ profile
        """;

    public static Command Build(GlobalOptions globals)
    {
        var shellArgument = new Argument<string>("shell")
        {
            Description = "目标 shell：bash / zsh / pwsh",
        };
        // 非法 shell（cmd / fish / powershell 等）→ 解析错误 → 退出码 2（§2.4 completion）
        shellArgument.AcceptOnlyFromAmong(
            CompletionScripts.ShellBash, CompletionScripts.ShellZsh, CompletionScripts.ShellPwsh);
        var command = new Command("completion", "补全脚本生成：输出静态补全模板到 stdout（source 或写入 shell profile 后生效）");
        command.Arguments.Add(shellArgument);

        command.SetAction(parseResult =>
        {
            string shell = parseResult.GetRequiredValue(shellArgument);
            RunContext ctx = RunContext.From(parseResult, globals);
            // 输出是脚本文本而非路径结果：--json / -0 / --as 显式传入一律用法错误（§2.4 适用矩阵）
            if (ctx.Json)
            {
                return CommandRuntime.UsageError(ctx, "completion: 不接受 --json（输出是脚本文本，无 JSON 形态）");
            }
            if (ctx.Zero)
            {
                return CommandRuntime.UsageError(ctx, "completion: 不接受 -0/--zero（输出是多行脚本，不是路径列表）");
            }
            if (CliValidation.AsSpecified(parseResult))
            {
                return CommandRuntime.UsageError(ctx, "completion: 不接受 --as（脚本内容与路径风格无关）");
            }
            Console.Write(CompletionScripts.For(shell));
            return ExitCodes.Ok;
        });
        return command;
    }
}
