using System.CommandLine;

namespace Pathx;

/// <summary>absolute 子命令：词法绝对化（设计文档 §2.2）。示例常量与命令定义就近维护。</summary>
internal static class AbsoluteCommand
{
    /// <summary>absolute 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx absolute "src\Program.cs" --base "D:\Project"  # → D:\Project\src\Program.cs
          pathx absolute "D:\data\..\logs" --base "C:\ignored" # 已带根仅规范化 → D:\logs
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要绝对化的路径；使用 - 从 stdin 逐行读入",
        };
        var baseOption = new Option<string?>("--base")
        {
            Description = "基准目录（默认当前工作目录）",
            HelpName = "dir",
        };
        var command = new Command("absolute", "词法绝对化：以 --base（默认 cwd）为基准拼接并规范化，不解析符号链接");
        command.Arguments.Add(pathArgument);
        command.Options.Add(baseOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string? explicitBase = parseResult.GetValue(baseOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            // 显式 --base 按 --as 模式解释并参与 auto 判定；默认 cwd 始终按本机规则解析（§2.1）
            string basePath = explicitBase ?? Environment.CurrentDirectory;
            PathStyle baseStyle = explicitBase is null ? PathLexical.NativeStyle : ctx.Style;

            AbsoluteResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input, explicitBase);
                return new AbsoluteResult(input, basePath,
                    PathLexical.Absolute(input, ctx.Style, basePath, baseStyle, sep));
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, Compute)
                : CommandRuntime.RunSingle("absolute", ctx, () => Compute(path));
        });
        return command;
    }
}
