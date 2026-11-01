using System.CommandLine;

namespace Runx;

/// <summary>
/// <c>show</c> 子命令：离线查看一个 <c>--out</c> 目录。示例就近维护，并列入根帮助。
/// </summary>
internal static class ShowCommand
{
    /// <summary>根帮助中的 show 示例行（示例即契约）。</summary>
    public const string Examples = """
          runx --out runx-out -- dotnet --version
          runx show runx-out --json
        """;

    internal static Command Build(GlobalOptions globals, ToolOptions tools, bool hadSeparator)
    {
        var dirArgument = new Argument<string>("dir")
        {
            Description = "含 run.json、stdout 与 stderr 的记录目录",
        };
        var command = new Command("show", "离线查看 --out 目录中的执行记录；不启动进程，不重跑")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        command.Arguments.Add(dirArgument);
        command.SetAction(parseResult =>
        {
            string dir = parseResult.GetRequiredValue(dirArgument);
            return ShowRuntime.Execute(parseResult, globals, tools, hadSeparator, dir);
        });
        return command;
    }
}
