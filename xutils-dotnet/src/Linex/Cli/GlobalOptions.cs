using System.CommandLine;
using System.CommandLine.Parsing;

namespace Linex;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读统计，无 --dry-run）。
/// --json / -q / -v / --no-color 对 completion 与 man 递归可见。
/// --extensions / --longer-than / --histogram 只属于统计。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<string[]> Extensions,
    Option<int?> LongerThan,
    Option<bool> Histogram)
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
            Description = "只输出结果本身：默认一行 lines empty nonempty longest；--longer-than 时每行路径:行号；--histogram 时一行四个桶计数",
            Recursive = true,
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式：摘要前输出每个计入文件的一行明细",
            Recursive = true,
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };
        var extensionsOption = new Option<string[]>("--extensions", "-e")
        {
            Description = "目录展开时按扩展名过滤（逗号分隔，如 cs,md）；可重复。不作用于显式文件与 stdin",
            Arity = ArgumentArity.ExactlyOne,
            DefaultValueFactory = _ => [],
            CustomParser = result =>
            {
                if (result.Tokens.Count == 0)
                {
                    return [];
                }

                var values = new string[result.Tokens.Count];
                for (int i = 0; i < result.Tokens.Count; i++)
                {
                    values[i] = result.Tokens[i].Value;
                }

                return values;
            },
        };
        var longerThanOption = new Option<int?>("--longer-than")
        {
            Description = "列出 Unicode 标量个数超过 N 的行（路径:行号 长度；-q 只印路径:行号）",
            Arity = ArgumentArity.ExactlyOne,
            DefaultValueFactory = _ => null,
        };
        var histogramOption = new Option<bool>("--histogram")
        {
            Description = "按 rune 长度固定四桶计数（0-40 / 41-80 / 81-120 / 121+；含空行）",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(extensionsOption);
        root.Options.Add(longerThanOption);
        root.Options.Add(histogramOption);

        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption, extensionsOption, longerThanOption, histogramOption);
    }
}
