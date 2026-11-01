using System.CommandLine;
using System.CommandLine.Parsing;

namespace Runx;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag）。runx 会启动用户命令且 --out 写盘，故提供 --dry-run。
/// --json / -q / -v / --no-color 对 show 子命令 Recursive；--dry-run 留在执行路径，show 会拒绝它。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> DryRun)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope）",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：一行子进程退出码",
            Recursive = true,
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式：人类轨追加 command / out 路径；--env 时追加键数量",
            Arity = ArgumentArity.Zero,
            Recursive = true,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };
        var dryRunOption = new Option<bool>("--dry-run")
        {
            Description = "不启动命令、不写 --out，只报告将要执行的命令",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(dryRunOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, dryRunOption);
    }
}
