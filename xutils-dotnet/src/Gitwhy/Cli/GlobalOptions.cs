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
    Option<string?> Line,
    Option<string?> History,
    Option<string?> Lines,
    Option<string?> Revision)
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
            Description = "只输出结果本身：缺省一行短 sha；--history 时一行一个短 sha",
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
            Description = "跨重命名追踪该路径（git log --follow）",
        };
        var lineOption = new Option<string?>("--line")
        {
            Description = "对该文件第 N 行做只读 blame（1-based）；与 --history 同用时为该行历史",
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
            Description = "把查询固定到该 Git 修订（剥成提交 OID）",
            Arity = ArgumentArity.ExactlyOne,
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(statOption);
        root.Options.Add(followOption);
        root.Options.Add(lineOption);
        root.Options.Add(historyOption);
        root.Options.Add(linesOption);
        root.Options.Add(revisionOption);

        return new GlobalOptions(
            jsonOption,
            quietOption,
            verboseOption,
            noColorOption,
            statOption,
            followOption,
            lineOption,
            historyOption,
            linesOption,
            revisionOption);
    }
}
