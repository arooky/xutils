using System.CommandLine;
using System.CommandLine.Parsing;

namespace Linex;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读统计，无 --dry-run）。
/// --json / -q / -v / --no-color 对 completion 与 man 递归可见。
/// --extensions / --longer-than / --histogram / --text-metrics 只属于统计。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<string[]> Extensions,
    Option<int?> LongerThan,
    Option<bool> Histogram,
    Option<bool> TextMetrics)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root, string[]? args = null)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope）",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：默认一行 lines empty nonempty longest；--text-metrics 时在其后追加 bytes scalars words；--longer-than 时每行路径:行号；--histogram 时一行四个桶计数",
            Recursive = true,
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式：摘要前输出每个计入文件的一行明细；--text-metrics 时该行包含逐文件量度",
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
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
            DefaultValueFactory = _ => [],
        };
        extensionsOption.Validators.Add(result =>
        {
            bool missing = result.Tokens.Count < result.IdentifierTokenCount;
            if (args is not null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--") break;
                    if (args[i] is not ("--extensions" or "-e")) continue;
                    if (++i == args.Length || args[i] == "--" || root.Options.Any(option => option.Name == args[i] || option.Aliases.Contains(args[i])))
                    {
                        missing = true;
                        break;
                    }
                }
            }
            if (missing) result.AddError("--extensions requires one value per occurrence");
        });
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
        var textMetricsOption = new Option<bool>("--text-metrics")
        {
            Description = "附加成功解码输入的 UTF-8 字节数、Unicode 标量数和空白分词数（不是 wc，也不是自然语言分词）",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(extensionsOption);
        root.Options.Add(longerThanOption);
        root.Options.Add(histogramOption);
        root.Options.Add(textMetricsOption);

        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption, extensionsOption, longerThanOption, histogramOption, textMetricsOption);
    }
}
