using System.CommandLine;

namespace Pathx;

/// <summary>normalize 子命令：词法规范化（设计文档 §2.2）。示例常量与命令定义就近维护。</summary>
internal static class NormalizeCommand
{
    /// <summary>normalize 的示例段（v0.4 追加全 NUL 管道一条，设计文档 §2.6 --read0 代码块）。</summary>
    public const string Examples = """
        示例:
          pathx normalize "./src/../src/main.cpp"              # → src/main.cpp
          pathx normalize "C:\proj\.\a\..\b\"                  # → C:\proj\b
          pathx normalize "C:/proj/./a/../b" --as windows      # → C:\proj\b
          find . -name '*.cpp' -print0 | pathx normalize - --read0 -0 | xargs -0 -n1 echo
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要规范化的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("normalize", "词法规范化：折叠 . 与 ..、合并重复分隔符（不触碰文件系统）");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = RunContext.From(parseResult, globals);
            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, line =>
                {
                    char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, line);
                    return new NormalizeResult(line, PathLexical.Normalize(line, ctx.Style, sep));
                })
                : CommandRuntime.RunSingle("normalize", ctx, () =>
                {
                    char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, path);
                    CommandRuntime.VerboseNote(ctx, sep);
                    return new NormalizeResult(path, PathLexical.Normalize(path, ctx.Style, sep));
                });
        });
        return command;
    }
}
