using System.CommandLine;
using System.CommandLine.Parsing;

namespace Whichx;

/// <summary>单次调用的运行上下文（由全局选项解析而来；Verbose 为叠加级别，0 表示未开启）。</summary>
internal sealed record RunContext(bool Json, bool Quiet, int Verbose, bool Color, bool Zero)
{
    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    internal static RunContext From(ParseResult parseResult, GlobalOptions globals)
        => new(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StderrColorEnabled(parseResult.GetValue(globals.NoColor)),
            Zero: parseResult.GetValue(globals.Zero));
}
