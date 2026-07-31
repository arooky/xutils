using System.CommandLine;

namespace Pathx;

/// <summary>convert 子命令：windows / unix / wsl 三种风格互转（设计文档 §2.3）。</summary>
internal static class ConvertCommand
{
    /// <summary>convert 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx convert "C:\Users\User\Project" --to wsl        # → /mnt/c/Users/User/Project
          pathx convert "/mnt/d/data" --to windows             # → D:\data
          pathx convert "D:\x" --to wsl --preserve-case        # → /mnt/D/x
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要转换的路径；使用 - 从 stdin 逐行读入",
        };
        var toOption = new Option<string>("--to")
        {
            Description = "目标风格（必需）",
            HelpName = "windows|unix|wsl",
            Required = true,
        };
        toOption.AcceptOnlyFromAmong(
            PathConvert.ToWindowsStyle, PathConvert.ToUnixStyle, PathConvert.ToWslStyle);
        var preserveCaseOption = new Option<bool>("--preserve-case")
        {
            Description = "保留盘符原大小写（--to wsl 不转小写 / --to windows 不转大写；对 --to unix 无效果）",
        };
        var command = new Command("convert", "格式转换：windows / unix / wsl 三种风格互转（纯词法，先规范化再转换）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(toOption);
        command.Options.Add(preserveCaseOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string to = parseResult.GetRequiredValue(toOption);
            bool preserveCase = parseResult.GetValue(preserveCaseOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            if (CliValidation.AsSpecified(parseResult))
            {
                return CommandRuntime.UsageError(ctx, "convert: 不接受 --as（目标风格由 --to 完全决定）");
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, line => PathConvert.Convert(line, to, preserveCase))
                : CommandRuntime.RunSingle("convert", ctx, () => PathConvert.Convert(path, to, preserveCase));
        });
        return command;
    }
}
