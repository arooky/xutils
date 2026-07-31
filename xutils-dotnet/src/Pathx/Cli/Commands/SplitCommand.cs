using System.CommandLine;

namespace Pathx;

/// <summary>split 子命令：结构拆分（设计文档 §2.2）。示例常量与命令定义就近维护。</summary>
internal static class SplitCommand
{
    /// <summary>split 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx split "D:\Project\src\main.cpp"                # 人类轨：对齐的键值块
          pathx split "archive.tar.gz" --json                  # extensions 为 ["tar","gz"]
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要拆分的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("split", "结构拆分：kind / root / dir / components / file_name / stem / extension / extensions");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = RunContext.From(parseResult, globals);

            SplitResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input);
                return PathLexical.Split(input, ctx.Style, sep);
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, Compute)
                : CommandRuntime.RunSingle("split", ctx, () => Compute(path));
        });
        return command;
    }
}
