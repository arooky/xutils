using System.CommandLine;
using System.CommandLine.Parsing;

namespace Envx;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读查询，无 --dry-run）。
/// envx 为平坦设计（无子命令），故选项不需 Recursive。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> Split,
    Option<string> Target,
    Option<string?> File)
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
            Description = "只输出结果本身：查单名时一行值；无参数时每行一个变量名",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式：摘要后输出 source / length",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
        };
        var splitOption = new Option<bool>("--split")
        {
            Description = "按平台 PATH 分隔符拆开并标注 missing / duplicate",
        };
        var targetOption = new Option<string>("--target")
        {
            Description = "读取目标：process（缺省）、user、machine；只读；与 --file 互斥",
            HelpName = "process|user|machine",
            DefaultValueFactory = static _ => EnvTarget.Process,
        };
        var fileOption = new Option<string?>("--file")
        {
            Description = "从 KEY=VALUE 文本只读解析；参数精确为 - 时读原始 stdin 至 EOF（不读进程环境；与 --target 互斥）",
            HelpName = "path",
            Arity = ArgumentArity.ExactlyOne,
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(splitOption);
        root.Options.Add(targetOption);
        root.Options.Add(fileOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, splitOption, targetOption, fileOption);
    }
}
