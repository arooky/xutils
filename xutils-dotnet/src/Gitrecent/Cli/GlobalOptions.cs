using System.CommandLine;
using System.CommandLine.Parsing;

namespace Gitrecent;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读摘要，无 --dry-run）。
/// gitrecent 为平坦设计（无子命令），故选项不需 Recursive。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope）",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：仅文件排行 count<TAB>path",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式：完整 sha / 时间 / 邮箱，并列出每条提交的文件",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption);
    }
}
