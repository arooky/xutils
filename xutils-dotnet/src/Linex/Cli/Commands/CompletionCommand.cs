using System.CommandLine;
using System.CommandLine.Help;

namespace Linex;

/// <summary>completion 命令：把静态补全脚本写到 stdout（设计文档 §2.5）。</summary>
internal static class CompletionCommand
{
    internal static Command Build(GlobalOptions globals, System.CommandLine.RootCommand root)
    {
        var shellArgument = new Argument<string>("shell")
        {
            Description = "目标 shell：bash、zsh 或 pwsh",
        };
        shellArgument.AcceptOnlyFromAmong(
            CompletionScripts.ShellBash, CompletionScripts.ShellZsh, CompletionScripts.ShellPwsh);

        var command = new Command("completion", "生成Bash、Zsh或PowerShell补全脚本。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        command.Arguments.Add(shellArgument);
        UseLinexHelp(command, root);

        command.SetAction(parseResult =>
        {
            if (ArtifactGate.Reject(parseResult, globals, "completion", "补全脚本") is int rejected)
            {
                return rejected;
            }

            ArtifactText.Write(CompletionScripts.For(parseResult.GetRequiredValue(shellArgument)));
            return ExitCodes.Ok;
        });
        return command;
    }

    internal static void UseLinexHelp(Command command, System.CommandLine.RootCommand root)
    {
        // 子命令默认不带 HelpOption（只有 RootCommand 自带）。显式挂上后，
        // completion --help / man -h 才能走 LinexHelpAction，并在入口按 help 短路。
        var help = new HelpOption();
        help.Description = "查看用法和示例";
        help.Action = new LinexHelpAction(root);
        command.Options.Add(help);
    }
}
