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
        };
        var formatOption = new Option<string?>("--format")
        {
            Description = "输入方言：toml 为 TOML 子集；yaml 为有限映射投影；auto 按后缀推断（.toml/.env/.ini/.yaml/.yml，不读 stdin）；缺省仍为 env/INI",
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
