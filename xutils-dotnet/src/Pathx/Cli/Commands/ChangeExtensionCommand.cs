using System.CommandLine;

namespace Pathx;

/// <summary>change-extension 子命令：替换或删除最后一个扩展名（设计文档 §2.10，v0.8）。纯词法，不重命名、不访问文件系统。</summary>
internal static class ChangeExtensionCommand
{
    /// <summary>change-extension 的示例段（设计文档 §2.10 代码块；每条都有对应测试）。</summary>
    public const string Examples = """
        示例:
          pathx change-extension a.tar.gz --to txt             # → a.tar.txt
          pathx change-extension .gitignore --to bak           # → .gitignore.bak
          pathx change-extension a.txt --to ""                 # → a
          printf 'src/a.tar.gz\nMakefile\n' | pathx change-extension - --to txt
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要替换扩展名的路径；使用 - 从 stdin 逐记录读入",
        };
        var toOption = new Option<string>("--to")
        {
            Description = "新扩展名，不带点（必需）。空字符串表示删除最后一个扩展名；非空不得含 . / \\",
            HelpName = "extension",
            Required = true,
        };
        var command = new Command("change-extension", "替换或删除最后一个扩展名（纯词法，不访问文件系统，不做真实重命名）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(toOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string to = parseResult.GetRequiredValue(toOption);
            RunContext ctx = RunContext.From(parseResult, globals);

            // 非法 --to 属于整次调用，读 stdin 之前失败一次（一条错误，不是逐记录 JSONL）。
            if (!PathLexical.IsLegalExtension(to))
            {
                ChangeExtensionResult RejectInvalid() => throw PathxException.InvalidExtension(to);
                return CommandRuntime.RunSingle("change-extension", ctx, RejectInvalid);
            }

            ChangeExtensionResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input);
                return PathLexical.ChangeExtension(input, to, ctx.Style, sep);
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, Compute)
                : CommandRuntime.RunSingle("change-extension", ctx, () => Compute(path));
        });
        return command;
    }
}
