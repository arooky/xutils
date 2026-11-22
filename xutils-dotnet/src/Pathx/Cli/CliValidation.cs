using System.CommandLine;
using System.CommandLine.Parsing;

namespace Pathx;

/// <summary>
/// 解析层校验：跨命令的全局选项组合规则与适用矩阵（设计文档 §2.1/§2.3/§2.6）。
/// 与 CommandRuntime 分工：本类只判定合法性，不产出结果数据。
/// </summary>
internal static class CliValidation
{
    /// <summary>
    /// 全局选项组合校验（在 Invoke 之前统一执行）：-0/--zero 与 --json 互斥、--read0 仅批处理合法。
    /// 返回 null 表示通过，否则返回应直接作为进程退出码的用法错误码。
    /// </summary>
    internal static int? ValidateGlobals(ParseResult parseResult, GlobalOptions globals)
    {
        // -0/--zero 与 --json 互斥：NUL 终止只作用于人类轨，在解析层统一校验（§2.1）
        if (parseResult.GetValue(globals.Zero) && parseResult.GetValue(globals.Json))
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} -0/--zero 与 --json 互斥（NUL 结尾仅作用于人类轨输出）");
            return ExitCodes.Usage;
        }
        // --read0 仅批处理合法：非批处理或不适用命令传入 → 2，不静默忽略（§2.6，同上在解析层统一校验）
        if (parseResult.GetValue(globals.Read0) && !Read0Applicable(parseResult))
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} --read0 仅在 stdin 批处理（路径参数为 -）时可用");
            return ExitCodes.Usage;
        }
        return null;
    }

    /// <summary>
    /// --read0 是否可生效：命令支持 stdin 批处理且本次调用确以 - 触发（§2.6 适用矩阵）。
    /// relative / same（双路径）、join（多段参数，- 视为普通字面段而非批处理，§2.7）
    /// 与 completion / man（工件输出）无批处理能力，传入即 2。
    /// </summary>
    internal static bool Read0Applicable(ParseResult parseResult)
    {
        Command command = parseResult.CommandResult.Command;
        // 维护约定：新增支持 stdin 批处理 + --read0 的命令时，必须同步把命令名扩展进下面的白名单；
        // 否则该命令即使实现了批处理，传入 --read0 也会被 ValidateGlobals 在解析层直接以退出码 2 拒绝。
        // commonpath 的 stdin 是聚合一次计算（唯一参数为 -），不是逐行 JSONL（§2.9）。
        if (command.Name == "commonpath")
        {
            if (command.Arguments.Count == 0 || command.Arguments[0] is not Argument<string[]> pathsArgument)
            {
                return false;
            }
            string[]? paths = parseResult.GetValue(pathsArgument);
            return paths is { Length: 1 } && paths[0] == "-";
        }
        if (command.Name is not ("normalize" or "absolute" or "split" or "isabs"
            or "resolve" or "convert" or "uri" or "quote" or "basename"
            or "dirname" or "is-under" or "change-extension"))
        {
            return false;
        }
        // 防御：白名单命令理论上都有 path 首参数，防御后续命令签名调整时越界/类型异常
        if (command.Arguments.Count == 0 || command.Arguments[0] is not Argument<string> pathArgument)
        {
            return false;
        }
        // 批处理触发条件与各命令 action 一致：首个位置参数字面为 -
        return parseResult.GetValue(pathArgument) == "-";
    }

    /// <summary>
    /// 是否显式传入了全局 --as。--as 有默认值 auto，只能从命令行 token 判断显式性；
    /// 适用矩阵（§2.3）中不适用的命令一律按用法错误（退出码 2）处理。
    /// </summary>
    internal static bool AsSpecified(ParseResult parseResult)
    {
        foreach (Token token in parseResult.Tokens)
        {
            if (token.Type == TokenType.Option
                && (token.Value == "--as" || token.Value.StartsWith("--as=", StringComparison.Ordinal)))
            {
                return true;
            }
        }
        return false;
    }
}
