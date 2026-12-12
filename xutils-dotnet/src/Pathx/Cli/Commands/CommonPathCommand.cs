using System.CommandLine;

namespace Pathx;

/// <summary>
/// commonpath 子命令：最长公共目录（设计文档 §2.9，v0.7）。纯词法、零文件系统访问、不读 cwd。
/// 可变参数 ≥2 条，或唯一参数为 <c>-</c> 时把 stdin 全部记录聚合为一次计算（非逐行 JSONL）。
/// 本类只做编排，算法一律下沉 Core.PathLexical.CommonPath。
/// </summary>
internal static class CommonPathCommand
{
    /// <summary>commonpath 的示例段（设计文档 §2.9 代码块；示例即契约）。</summary>
    public const string Examples = """
        示例:
          pathx commonpath /usr/lib /usr/local/lib              # → /usr
          pathx commonpath --as windows "C:\Users\a" "C:\Users\b"  # → C:\Users
          printf 'a/b/c\na/b/d\n' | pathx commonpath -          # → a/b
        """;

    /// <summary>至少需要的路径条数（少于 2 条属缺少必需参数 → 退出码 2）。</summary>
    private const int MinPaths = 2;

    public static Command Build(GlobalOptions globals)
    {
        var pathsArgument = new Argument<string[]>("path")
        {
            Description = "要求公共目录的路径（至少 2 条；唯一参数为 - 时从 stdin 读入全部记录再计算一次）",
            Arity = ArgumentArity.OneOrMore,
        };
        var command = new Command(
            "commonpath",
            "找出多条路径的公共目录");
        command.Arguments.Add(pathsArgument);

        command.SetAction(parseResult =>
        {
            string[] args = parseResult.GetRequiredValue(pathsArgument);
            RunContext ctx = RunContext.From(parseResult, globals);

            if (args.Length == 1 && args[0] == "-")
            {
                string[]? records = CommandRuntime.ReadAllStdinRecords(ctx);
                if (records is null)
                {
                    return CommandRuntime.RunSingle<CommonPathResult>("commonpath", ctx,
                        () => throw PathxException.InvalidPath("输入记录不是合法 UTF-8"));
                }
                if (records.Length < MinPaths)
                {
                    return CommandRuntime.UsageError(
                        ctx, $"commonpath: 至少需要 {MinPaths} 条路径（stdin 当前 {records.Length} 条）");
                }
                return ComputeAndWrite(ctx, records);
            }

            if (args.Length < MinPaths)
            {
                return CommandRuntime.UsageError(
                    ctx, $"commonpath: 至少需要 {MinPaths} 条路径（当前 {args.Length} 条）");
            }
            return ComputeAndWrite(ctx, args);
        });
        return command;
    }

    private static int ComputeAndWrite(RunContext ctx, string[] paths)
    {
        char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, paths);
        CommandRuntime.VerboseNote(ctx, sep);
        return CommandRuntime.RunSingle("commonpath", ctx, () => PathLexical.CommonPath(paths, ctx.Style, sep));
    }
}
