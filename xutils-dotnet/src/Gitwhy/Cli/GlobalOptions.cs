using System.CommandLine;
using System.CommandLine.Parsing;

namespace Gitwhy;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读查询，无 --dry-run）。
/// gitwhy 为平坦设计（无子命令），故选项不需 Recursive。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> Stat,
    Option<bool> Follow,
    Option<string?> Line)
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
            Description = "只输出结果本身：一行短 sha",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式：完整 sha / 时间 / 邮箱，并打印 +/-",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
        };
        var statOption = new Option<bool>("--stat")
        {
            Description = "人类轨追加 insertions / deletions",
        };
        var followOption = new Option<bool>("--follow")
        {
            Description = "跨重命名追踪该路径最后一次变更（git log --follow -1）",
        };
        var lineOption = new Option<string?>("--line")
        {
            Description = "对该文件第 N 行做只读 blame（1-based）",
            Arity = ArgumentArity.ExactlyOne,
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(statOption);
        root.Options.Add(followOption);
        root.Options.Add(lineOption);

        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption, statOption, followOption, lineOption);
    }
}
