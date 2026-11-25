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
    Option<bool> NoColor,
    Option<string?> Completion,
    Option<bool> Man)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出JSON摘要",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只列文件触及次数和路径",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "列出完整提交编号、时间、作者邮箱和文件",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "不使用颜色",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);

        var completion = new Option<string?>("--completion")
        { Description = "生成shell补全脚本（单独使用）", HelpName = "shell", Arity = ArgumentArity.ExactlyOne };
        completion.AcceptOnlyFromAmong("bash", "zsh", "pwsh");
        var man = new Option<bool>("--man") { Description = "查看完整手册（单独使用）" };
        root.Options.Add(completion);
        root.Options.Add(man);
        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, completion, man);
    }
}
