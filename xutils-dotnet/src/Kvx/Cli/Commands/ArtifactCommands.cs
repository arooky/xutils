using System.CommandLine;
using System.CommandLine.Parsing;

namespace Kvx;

/// <summary>
/// completion / man 共用的拒绝规则（设计文档 §2.7）。
/// 写在子命令名之后的 --format / --reveal / --section 未注册，解析层已以退出码 2 结束。
/// 写在子命令名之前的 --format / --reveal 挂在根命令上，要在动作里拒绝。
/// </summary>
internal static class ArtifactCommands
{
    internal static int? Reject(ParseResult parseResult, GlobalOptions globals, string commandName, string artifactKind)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        if (ctx.Json)
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --json（输出是{artifactKind}，无 JSON 形态）");
            return ExitCodes.Usage;
        }

        if (IsExplicit(parseResult, globals.Format))
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --format（{artifactKind}与输入方言无关）");
            return ExitCodes.Usage;
        }

        if (IsExplicit(parseResult, globals.Reveal))
        {
            Console.Error.WriteLine(
                $"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {commandName}: 不接受 --reveal（{artifactKind}没有值可展示）");
            return ExitCodes.Usage;
        }

        return null;
    }

    /// <summary>用户在命令行上写出了该选项。未出现时解析器仍可能放一个 Implicit 结果。</summary>
    private static bool IsExplicit(ParseResult parseResult, Option option)
        => parseResult.GetResult(option) is OptionResult result && !result.Implicit;
}
