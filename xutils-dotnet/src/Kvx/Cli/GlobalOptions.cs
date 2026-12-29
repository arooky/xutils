using System.CommandLine;

namespace Kvx;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读检查，无 --dry-run）。
/// --json / -q / -v / --no-color 为 Recursive，对全部子命令生效。
/// --format / --reveal 同时挂在根命令与 inspect / get / diff 上，不 Recursive 下推到 completion / man。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<bool> Verbose,
    Option<bool> NoColor,
    Option<bool> Reveal,
    Option<string?> Format)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出JSON报告",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "精简输出：inspect/diff仅键，get仅值，check仅结论",
            Recursive = true,
        };
        var verboseOption = new Option<bool>("--verbose", "-v")
        {
            Description = "显示行号与次数或差异统计，不开启值显示",
            Recursive = true,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色",
            Recursive = true,
        };
        var revealOption = new Option<bool>("--reveal")
        {
            Description = "inspect/diff 在文本和 JSON 中显示原值，包括敏感值",
            Arity = ArgumentArity.Zero,
        };
        var formatOption = new Option<string?>("--format")
        {
            Description = "输入格式：toml、yaml或按后缀auto；默认env/INI",
            HelpName = "toml|auto|yaml",
        };
        // 未知取值由解析层拒绝 → 退出码 2（设计文档 §2.1）。
        formatOption.AcceptOnlyFromAmong(InputFormat.Toml, InputFormat.Auto, InputFormat.Yaml);

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(revealOption);
        root.Options.Add(formatOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, revealOption, formatOption);
    }
}
