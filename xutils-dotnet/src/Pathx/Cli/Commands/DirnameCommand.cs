using System.CommandLine;

namespace Pathx;

/// <summary>dirname 子命令：父目录提取（设计文档 §2.8，v0.6）。纯词法，不访问文件系统。</summary>
internal static class DirnameCommand
{
    /// <summary>dirname 的示例段（设计文档 §2.8 dirname 代码块）。</summary>
    public const string Examples = """
        示例:
          pathx dirname a/b/c.txt                              # → a/b
          pathx dirname /foo/bar/                              # → /foo
          pathx dirname file.txt                               # → .
          printf 'a/b\nc/d\n' | pathx dirname -                # → a\nc
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要提取父目录的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("dirname", "父目录提取：从路径中取最后一个组件之前的部分（纯词法，不访问文件系统）");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = RunContext.From(parseResult, globals);

            DirnameResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input);
                return PathLexical.Dirname(input, ctx.Style, sep);
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, Compute)
                : CommandRuntime.RunSingle("dirname", ctx, () => Compute(path));
        });
        return command;
    }
}
