using System.CommandLine;

namespace Pathx;

/// <summary>resolve 子命令：物理解析（跟随符号链接，要求路径存在，设计文档 §2.3）。</summary>
internal static class ResolveCommand
{
    /// <summary>resolve 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx resolve "."                                    # → 当前目录的物理绝对路径
          pathx resolve "./current" --json                     # is_symlink 标识输入本身是否为链接
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要解析的路径（必须存在）；使用 - 从 stdin 逐行读入",
        };
        var physicalOption = new Option<bool>("--physical", "-P")
        {
            Description = "物理顺序（默认）：先逐组件解析符号链接，后折叠 ..",
        };
        var logicalOption = new Option<bool>("--logical", "-L")
        {
            Description = "逻辑顺序：先词法折叠 ..，后对结果整体解析符号链接",
        };
        var command = new Command("resolve", "物理解析：跟随符号链接与 junction，还原真实大小写并展开 8.3 短名（要求路径存在）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(physicalOption);
        command.Options.Add(logicalOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            bool physical = parseResult.GetValue(physicalOption);
            bool logical = parseResult.GetValue(logicalOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            if (physical && logical)
            {
                // 不采纳 GNU realpath“后者覆盖前者”，显式报错（§2.3 resolve）
                return CommandRuntime.UsageError(ctx, "resolve: -P 与 -L 互斥，请只指定一种解析顺序");
            }
            if (CliValidation.AsSpecified(parseResult))
            {
                return CommandRuntime.UsageError(ctx, "resolve: 不接受 --as（物理路径属于当前平台，风格转换请用 convert）");
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, line => PathPhysical.Resolve(line, logical))
                : CommandRuntime.RunSingle("resolve", ctx, () => PathPhysical.Resolve(path, logical));
        });
        return command;
    }
}
