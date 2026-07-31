using System.CommandLine;

namespace Pathx;

/// <summary>isabs 子命令：绝对性判定（设计文档 §2.3）。判定结果以退出码表达。</summary>
internal static class IsAbsCommand
{
    /// <summary>isabs 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx isabs "C:\proj\a"                              # → true（退出码 0）
          pathx isabs "../x"                                   # → false（退出码 1）
          pathx isabs "C:\a" --as unix                         # → false（POSIX 规则下是单一相对组件）
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要判定的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("isabs", "绝对性判定：路径是否带根（纯词法；退出码 0=绝对，1=相对）");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = RunContext.From(parseResult, globals);
            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, line => PathLexical.IsAbs(line, ctx.Style))
                : CommandRuntime.RunSingle("isabs", ctx, () => PathLexical.IsAbs(path, ctx.Style));
        });
        return command;
    }
}
