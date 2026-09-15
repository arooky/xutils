using System.CommandLine;

namespace Pathx;

/// <summary>is-under 子命令：路径包含判定（设计文档 §2.8，v0.6）。纯词法，不访问文件系统。</summary>
internal static class IsUnderCommand
{
    /// <summary>is-under 的示例段（设计文档 §2.8 is-under 代码块）。</summary>
    public const string Examples = """
        示例:
          pathx is-under --base /usr /usr/local/bin             # → true（退出码 0）
          pathx is-under --base /usr /etc/passwd                # → false（退出码 1）
          pathx is-under --base /usr /usr --or-self             # → true（含自身）
          printf '/usr/lib\n/usr/bin\n' | pathx is-under --base /usr -  # 批处理 → true\ntrue
        注意:
          纯词法判定，不是文件系统安全边界（符号链接 / junction / 8.3 / 卷大小写 / TOCTOU 均可绕过）。
        """;

    public static Command Build(GlobalOptions globals)
    {
        var targetArgument = new Argument<string>("target")
        {
            Description = "目标路径；使用 - 从 stdin 逐行读入",
        };
        var baseOption = new Option<string>("--base")
        {
            Description = "基准路径（必需）",
            Required = true,
            HelpName = "path",
        };
        var orSelfOption = new Option<bool>("--or-self")
        {
            Description = "含自身（默认严格子目录语义：自身不算 under）",
        };
        var command = new Command("is-under", "路径包含判定：目标是否位于基准之下（纯词法，不是文件系统安全边界；退出码 0=是，1=否）");
        command.Arguments.Add(targetArgument);
        command.Options.Add(baseOption);
        command.Options.Add(orSelfOption);

        command.SetAction(parseResult =>
        {
            string target = parseResult.GetRequiredValue(targetArgument);
            string basePath = parseResult.GetRequiredValue(baseOption);
            bool orSelf = parseResult.GetValue(orSelfOption);
            RunContext ctx = RunContext.From(parseResult, globals);

            IsUnderResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input, basePath);
                return PathLexical.IsUnder(
                    input, basePath, orSelf, ctx.Style,
                    Environment.CurrentDirectory, PathLexical.NativeStyle, sep);
            }

            return target == "-"
                ? CommandRuntime.RunStdinBatch(ctx, Compute)
                : CommandRuntime.RunSingle("is-under", ctx, () => Compute(target));
        });
        return command;
    }
}
