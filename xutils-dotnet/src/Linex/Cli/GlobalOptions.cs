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
    Option<bool> TextMetrics,
    Option<string?> Files0From,
    Option<string?> Completion,
    Option<bool> Man)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root, string[]? args = null)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出JSON统计报告",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只列汇总数字；超长行模式只列路径和行号",
            Recursive = true,
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "列出逐文件明细，在摘要中定位最长行",
            Recursive = true,
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "不使用颜色",
            Recursive = true,
        };
        var extensionsOption = new Option<string[]>("--extensions", "-e")
        {
            HelpName = "csv",
            Description = "仅筛选目录展开的扩展名，可重复，如 cs,md",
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
            HelpName = "N",
            Description = "列出超过 N 个 Unicode 标量的路径、行号和行长",
            Arity = ArgumentArity.ExactlyOne,
            DefaultValueFactory = _ => null,
        };
        var histogramOption = new Option<bool>("--histogram")
        {
            Description = "按行长统计0–40/41–80/81–120/121+四组",
        };
        var textMetricsOption = new Option<bool>("--text-metrics")
        {
            Description = "同时统计UTF8字节、Unicode标量和空白分词数",
        };

        var list = new Option<string?>("--files0-from")
        {
            Description = "从文件或 - 读取每项以 NUL 结尾的 UTF8 路径清单，不能混用位置路径",
            Arity = ArgumentArity.ExactlyOne, HelpName = "file|-",
        };
        root.Options.Add(list);
        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(extensionsOption);
        root.Options.Add(longerThanOption);
        root.Options.Add(histogramOption);
        root.Options.Add(textMetricsOption);

        var completion = new Option<string?>("--completion") { Description = "生成shell补全脚本（单独使用）", HelpName = "shell", Arity = ArgumentArity.ExactlyOne };
        completion.AcceptOnlyFromAmong("bash", "zsh", "pwsh");
        var man = new Option<bool>("--man") { Description = "查看完整手册（单独使用）" };
        root.Options.Add(completion);
        root.Options.Add(man);
        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption, extensionsOption, longerThanOption, histogramOption, textMetricsOption, list, completion, man);
    }
}
