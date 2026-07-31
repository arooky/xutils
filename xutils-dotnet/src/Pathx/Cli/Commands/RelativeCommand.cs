using System.CommandLine;

namespace Pathx;

/// <summary>relative 子命令：词法相对化（设计文档 §2.2，v0.3 增补 --base 回退阈 §2.4）。</summary>
internal static class RelativeCommand
{
    /// <summary>relative 的示例段（v0.3 追加 --base 两条，设计文档 §2.4）。</summary>
    public const string Examples = """
        示例:
          pathx relative "D:\Project\src" "D:\Project\tests"   # → ..\tests
          pathx relative "/a/b" "/a/c/d"                       # → ../c/d
          pathx relative "D:\proj\src" "D:\proj\docs" --base "D:\proj"   # → ..\docs（to 在 base 下）
          pathx relative "D:\proj\src" "D:\other\lib" --base "D:\proj"   # → D:\other\lib（回退绝对，退出码 0）
        """;

    public static Command Build(GlobalOptions globals)
    {
        var fromArgument = new Argument<string>("from") { Description = "起点路径" };
        var toArgument = new Argument<string>("to") { Description = "终点路径" };
        var baseOption = new Option<string?>("--base")
        {
            Description = "相对化回退阈：仅当 to 位于该目录之下才输出相对路径，否则回退为 to 的绝对路径（§2.4）",
            HelpName = "dir",
        };
        var command = new Command("relative", "词法相对化：计算从 from 到 to 的相对路径（两参数先各自绝对化再比较）");
        command.Arguments.Add(fromArgument);
        command.Arguments.Add(toArgument);
        command.Options.Add(baseOption);

        command.SetAction(parseResult =>
        {
            string from = parseResult.GetRequiredValue(fromArgument);
            string to = parseResult.GetRequiredValue(toArgument);
            string? thresholdBase = parseResult.GetValue(baseOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            return CommandRuntime.RunSingle("relative", ctx, () =>
            {
                // auto 分隔符判定扫描顺序：from → to → 显式 --base（§2.1/§2.4）
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, from, to, thresholdBase);
                CommandRuntime.VerboseNote(ctx, sep);
                return PathLexical.RelativeWithBase(
                    from, to, thresholdBase, ctx.Style, Environment.CurrentDirectory, PathLexical.NativeStyle, sep);
            });
        });
        return command;
    }
}
