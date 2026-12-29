using System.CommandLine;

namespace Pathx;

/// <summary>same 子命令：同一性判断（词法默认 / --physical 物理身份，设计文档 §2.3）。</summary>
internal static class SameCommand
{
    /// <summary>same 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx same "C:\X\a" "c:\x\a"                         # 词法模式 → same（退出码 0）
          pathx same "/A" "/a" --ci                            # 强制忽略大小写 → same
          pathx same "/A" "/a"                                 # Unix 根默认大小写敏感 → different（退出码 1）
        """;

    public static Command Build(GlobalOptions globals)
    {
        var aArgument = new Argument<string>("a") { Description = "路径 A" };
        var bArgument = new Argument<string>("b") { Description = "路径 B" };
        var physicalOption = new Option<bool>("--physical")
        {
            Description = "按实际文件身份比较，识别硬链接",
        };
        var ciOption = new Option<bool>("--ci")
        {
            Description = "忽略大小写（不与 --physical 同用）",
        };
        var command = new Command("same", "默认比较写法，same --physical 比较文件身份");
        command.Arguments.Add(aArgument);
        command.Arguments.Add(bArgument);
        command.Options.Add(physicalOption);
        command.Options.Add(ciOption);

        command.SetAction(parseResult =>
        {
            string a = parseResult.GetRequiredValue(aArgument);
            string b = parseResult.GetRequiredValue(bArgument);
            bool physical = parseResult.GetValue(physicalOption);
            bool ci = parseResult.GetValue(ciOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            if (physical && ci)
            {
                return CommandRuntime.UsageError(ctx, "same: --physical 与 --ci 互斥（物理模式比较文件身份，大小写选项无意义）");
            }
            if (physical && CliValidation.AsSpecified(parseResult))
            {
                return CommandRuntime.UsageError(ctx, "same: --physical 模式不接受 --as（物理路径属于当前平台）");
            }

            return CommandRuntime.RunSingle("same", ctx, () =>
            {
                if (physical)
                {
                    return PathPhysical.SamePhysical(a, b);
                }
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, a, b);
                CommandRuntime.VerboseNote(ctx, sep);
                return PathLexical.SameLexical(
                    a, b, ctx.Style, Environment.CurrentDirectory, PathLexical.NativeStyle, sep, ci);
            });
        });
        return command;
    }
}
