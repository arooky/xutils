using System.CommandLine;
using System.CommandLine.Parsing;

namespace Whichx;

/// <summary>
/// 解析层校验：全局选项组合规则（设计文档 §2.7.4）。
/// 与 CommandRuntime 分工：本类只判定合法性，不产出结果数据。
/// </summary>
internal static class CliValidation
{
    /// <summary>
    /// 全局选项组合校验（在 Invoke 之前统一执行）：-0/--zero 与 --json 互斥。
    /// 返回 null 表示通过，否则返回应直接作为进程退出码的用法错误码。
    /// </summary>
    internal static int? ValidateGlobals(ParseResult parseResult, GlobalOptions globals)
    {
        if (parseResult.GetValue(globals.Zero) && parseResult.GetValue(globals.Json))
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} -0/--zero 与 --json 互斥（NUL 结尾仅作用于人类轨输出）");
            return ExitCodes.Usage;
        }
        return null;
    }
}
