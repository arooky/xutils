using System.CommandLine;
using System.CommandLine.Parsing;

namespace Pathx;

/// <summary>单次调用的运行上下文（由全局选项解析而来）。</summary>
internal sealed record RunContext(bool Json, bool Quiet, bool Verbose, bool Color, PathStyle Style, bool Zero, bool Read0, bool Redirected)
{
    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    internal static RunContext From(ParseResult parseResult, GlobalOptions globals)
    {
        bool noColor = parseResult.GetValue(globals.NoColor);
        return new RunContext(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StderrColorEnabled(noColor),
            Style: parseResult.GetValue(globals.As) switch
            {
                "windows" => PathStyle.Windows,
                "unix" => PathStyle.Unix,
                _ => PathStyle.Auto,
            },
            Zero: parseResult.GetValue(globals.Zero),
            Read0: parseResult.GetValue(globals.Read0),
            Redirected: globals.Redirected);
    }
}
