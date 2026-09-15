using System.CommandLine;

namespace Whichx;

/// <summary>completion 子命令：静态补全脚本模板输出（设计文档 §2.6）。输出是脚本工件而非查询数据。</summary>
internal static class CompletionCommand
{
    /// <summary>completion 的示例段（设计文档 §2.6 completion 代码块）。</summary>
    public const string Examples = """
        示例:
          whichx completion bash          # 输出 Bash 补全脚本
          whichx completion pwsh > whichx-complete.ps1   # 保存到文件
        """;

    public static Command Build(GlobalOptions globals)
    {
        var shellArgument = new Argument<string>("shell")
        {
            Description = "目标 shell：bash / zsh / pwsh",
        };
        // 非法 shell（cmd / fish / powershell 等）→ 解析错误 → 退出码 2（§2.6 completion）
        shellArgument.AcceptOnlyFromAmong(
            CompletionScripts.ShellBash, CompletionScripts.ShellZsh, CompletionScripts.ShellPwsh);
        var command = new Command("completion", "补全脚本生成：输出静态补全模板到 stdout（source 或写入 shell profile 后生效）");
        command.Arguments.Add(shellArgument);

        command.SetAction(parseResult =>
        {
            string shell = parseResult.GetRequiredValue(shellArgument);
            RunContext ctx = RunContext.From(parseResult, globals);
            // 输出是脚本文本而非查询结果：--json 显式传入一律用法错误（§2.6 适用矩阵）
            if (ctx.Json)
            {
                Console.Error.WriteLine(
                    $"{ConsoleMode.ErrorPrefix(ctx.Color)} completion: 不接受 --json（输出是脚本文本，无 JSON 形态）");
                return ExitCodes.Usage;
            }
            if (ctx.Zero)
            {
                Console.Error.WriteLine(
                    $"{ConsoleMode.ErrorPrefix(ctx.Color)} completion: 不接受 -0/--zero（输出是多行脚本工件，不是记录列表）");
                return ExitCodes.Usage;
            }
            Console.Write(CompletionScripts.For(shell));
            return ExitCodes.Ok;
        });
        return command;
    }
}
