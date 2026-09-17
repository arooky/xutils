using System.CommandLine;

namespace Kvx;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读检查，无 --dry-run）。
/// Recursive 使其对 inspect / get / diff 生效。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<bool> Verbose,
    Option<bool> NoColor,
    Option<bool> Reveal)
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
            Description = "只输出结果本身（inspect/diff 仅键；get 仅值）",
            Recursive = true,
        };
        var verboseOption = new Option<bool>("--verbose", "-v")
        {
            Description = "详细模式：inspect/diff 人类轨打印截断或脱敏后的值",
            Recursive = true,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };
        var revealOption = new Option<bool>("--reveal")
        {
            Description = "人类轨打印完整值（含敏感键）；不影响 --json",
            Recursive = true,
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(revealOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, revealOption);
    }
}
