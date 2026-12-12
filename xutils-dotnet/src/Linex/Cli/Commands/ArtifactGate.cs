using System.CommandLine;
using System.CommandLine.Parsing;

namespace Linex;

/// <summary>
/// completion / man 共用的拒绝规则（设计文档 §2.5）。
/// 写在命令名之后、且未在工件命令上注册的扫描选项，由解析层以退出码 2 结束。
/// 写在命令名之前、挂在根命令上的扫描选项，在这里拒绝，避免静默忽略。
/// </summary>
internal static class ArtifactGate
{
    internal static int? Reject(ParseResult parseResult, GlobalOptions globals, string commandName, string artifactKind)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        if (DocumentationMode.HasOptions(parseResult, globals))
        {
            Console.Error.WriteLine("linex: 补全和手册入口请单独使用，例如 linex --completion bash 或 linex --man。");
            return ExitCodes.Usage;
        }
        if (Specified(parseResult, globals.Json))
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --json（输出是{artifactKind}，无 JSON 形态）");
            return ExitCodes.Usage;
        }

        if (Specified(parseResult, globals.Extensions))
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --extensions/-e（补全和手册不统计输入）");
            return ExitCodes.Usage;
        }

        if (Specified(parseResult, globals.LongerThan))
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --longer-than（补全和手册不统计输入）");
            return ExitCodes.Usage;
        }

        if (Specified(parseResult, globals.Histogram))
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --histogram（补全和手册不统计输入）");
            return ExitCodes.Usage;
        }

        if (Specified(parseResult, globals.Files0From))
        {
            Console.Error.WriteLine($"{commandName} 不接受 --files0-from。");
            return ExitCodes.Usage;
        }

        if (Specified(parseResult, globals.TextMetrics))
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --text-metrics（补全和手册不统计输入）");
            return ExitCodes.Usage;
        }

        return null;
    }

    /// <summary>用户在命令行上写出了该选项。未出现时解析器仍可能放一个 Implicit 结果。</summary>
    private static bool Specified(ParseResult parseResult, Option option)
        => parseResult.GetResult(option) is OptionResult result && !result.Implicit;
}
