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
    Option<bool> ShowFiles,
    Option<bool> Follow,
    Option<string?> Line,
    Option<string?> History,
    Option<string?> Lines,
    Option<string?> Revision,
    Option<string?> Compare,
    Option<string?> Completion,
    Option<bool> Man)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出JSON报告",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出短提交号；历史查询每行一个",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "显示完整提交号、时间、邮箱和增删行数",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色",
        };
        var statOption = new Option<bool>("--stat")
        {
            Description = "显示新增和删除的行数",
        };
        var showFilesOption = new Option<bool>("--show-files")
        {
            Description = "列出同次提交修改的路径；不与 --history 或 --lines 同用",
        };
        var followOption = new Option<bool>("--follow")
        {
            Description = "追踪文件重命名前的历史",
        };
        var lineOption = new Option<string?>("--line")
        {
            Description = "查工作树第 N 行的归属。配 --revision 查提交，配 --history 查行历史",
            Arity = ArgumentArity.ExactlyOne,
        };
        var historyOption = new Option<string?>("--history")
        {
            Description = "列出该路径最近 n 次提交（缺省 n=10）",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var linesOption = new Option<string?>("--lines")
        {
            Description = "查询历史快照中闭区间 START:END 每一行的归属（默认 HEAD）",
            Arity = ArgumentArity.ExactlyOne,
        };
        var revisionOption = new Option<string?>("--revision")
        {
            Description = "查询指定提交中的文件，忽略工作区修改",
            Arity = ArgumentArity.ExactlyOne,
        };

        var compareOption = new Option<string?>("--compare")
        {
            Description = "配合 --lines，按行号比较此基准与 --revision 指定的版本（默认 HEAD）",
            HelpName = "REV",
            Arity = ArgumentArity.ExactlyOne,
        };
        var completionOption = new Option<string?>("--completion") { Description = "生成shell补全脚本（bash、zsh、pwsh）", Arity = ArgumentArity.ExactlyOne };
        completionOption.AcceptOnlyFromAmong("bash", "zsh", "pwsh");
        var manOption = new Option<bool>("--man") { Description = "生成完整手册" };
        root.Options.Add(completionOption);
        root.Options.Add(manOption);
        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(statOption);
        root.Options.Add(showFilesOption);
        root.Options.Add(followOption);
        root.Options.Add(lineOption);
        root.Options.Add(historyOption);
        root.Options.Add(linesOption);
        root.Options.Add(revisionOption);
        root.Options.Add(compareOption);

        return new GlobalOptions(
            jsonOption,
            quietOption,
            verboseOption,
            noColorOption,
            statOption,
            showFilesOption,
            followOption,
            lineOption,
            historyOption,
            linesOption,
            revisionOption,
            compareOption,
            completionOption,
            manOption);
    }
}
