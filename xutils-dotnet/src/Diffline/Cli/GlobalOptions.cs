using System.CommandLine;
using System.CommandLine.Parsing;

namespace Diffline;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读比较，无 --dry-run）。
/// diffline 为平坦设计（无子命令），故选项不需 Recursive。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> IgnoreSpace,
    Option<bool> IgnoreCase,
    Option<bool> CollapseSpace)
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
            Description = "只输出结果本身：一行 added deleted changed first",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式：摘要前输出每个差异块一行",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
        };
        var ignoreSpaceOption = new Option<bool>("--ignore-space")
        {
            Description = "比较前去掉每行首尾空白（不折叠行内空白，仍区分大小写）",
        };
        var ignoreCaseOption = new Option<bool>("--ignore-case")
        {
            Description = "行比较忽略大小写（OrdinalIgnoreCase；可与 --ignore-space 同用）",
        };
        var collapseSpaceOption = new Option<bool>("--collapse-space")
        {
            Description = "比较前把行内连续空格/TAB 折成单个空格（不去首尾）",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(ignoreSpaceOption);
        root.Options.Add(ignoreCaseOption);
        root.Options.Add(collapseSpaceOption);

        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption,
            ignoreSpaceOption, ignoreCaseOption, collapseSpaceOption);
    }
}
