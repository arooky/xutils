using System.CommandLine;

namespace Kvx;

/// <summary>completion 子命令：静态补全脚本模板输出（设计文档 §2.7）。输出是脚本工件而非查询数据。</summary>
internal static class CompletionCommand
{
    public const string Examples = """
        示例:
          kvx completion bash          # 输出 Bash 补全脚本
          kvx completion pwsh > kvx-complete.ps1   # 保存到文件
        """;

    public static Command Build(GlobalOptions globals)
    {
        var shellArgument = new Argument<string>("shell")
        {
            Description = "目标 shell：bash / zsh / pwsh",
        };
        // 非法 shell（cmd / fish / powershell 等）→ 解析错误 → 退出码 2（§2.7）
        shellArgument.AcceptOnlyFromAmong(
            CompletionScripts.ShellBash, CompletionScripts.ShellZsh, CompletionScripts.ShellPwsh);
        var command = new Command("completion", "补全脚本生成：输出静态补全模板到 stdout（source 或写入 shell profile 后生效）");
        command.Arguments.Add(shellArgument);

        command.SetAction(parseResult =>
        {
            if (ArtifactCommands.Reject(parseResult, globals, "completion", "脚本文本") is int rejected)
            {
                return rejected;
            }

            string shell = parseResult.GetRequiredValue(shellArgument);
            Console.Write(CompletionScripts.For(shell));
            return ExitCodes.Ok;
        });
        return command;
    }
}
