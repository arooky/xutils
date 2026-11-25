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
    Option<bool> CollapseSpace,
    Option<string?> Completion,
    Option<bool> Man)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出JSON比较报告",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "一行列出增、删、改块数和首次变化行号",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "先列出各差异块的位置",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "不使用颜色",
        };
        var ignoreSpaceOption = new Option<bool>("--ignore-space")
        {
            Description = "忽略每行首尾空白",
        };
        var ignoreCaseOption = new Option<bool>("--ignore-case")
        {
            Description = "忽略大小写，可与两种空白选项组合",
        };
        var collapseSpaceOption = new Option<bool>("--collapse-space")
        {
            Description = "把连续空格和TAB视为一个空格",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(ignoreSpaceOption);
        root.Options.Add(ignoreCaseOption);
        root.Options.Add(collapseSpaceOption);

        var completion=new Option<string?>("--completion") { Description="生成shell补全脚本（单独使用）",HelpName="shell",Arity=ArgumentArity.ExactlyOne };
        completion.AcceptOnlyFromAmong("bash","zsh","pwsh");
        var man=new Option<bool>("--man") { Description="查看完整手册（单独使用）" };
        root.Options.Add(completion);root.Options.Add(man);
        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption,
            ignoreSpaceOption, ignoreCaseOption, collapseSpaceOption,completion,man);
    }
}
