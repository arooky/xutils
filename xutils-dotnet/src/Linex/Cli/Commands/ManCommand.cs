using System.CommandLine;

namespace Linex;

/// <summary>man 命令：把静态 roff 手册页写到 stdout（设计文档 §2.5）。</summary>
internal static class ManCommand
{
    internal static Command Build(GlobalOptions globals)
    {
        var command = new Command("man", "输出 linex 的 roff 手册页（不扫描、不安装）")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        CompletionCommand.UseLinexHelp(command);
        command.SetAction(parseResult =>
        {
            if (ArtifactGate.Reject(parseResult, globals, "man", "手册页") is int rejected)
            {
                return rejected;
            }

            ArtifactText.Write(ManPage.Text);
            return ExitCodes.Ok;
        });
        return command;
    }
}
