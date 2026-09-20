using System.CommandLine;
using System.CommandLine.Parsing;

namespace Envx;

/// <summary>
/// 单次调用的运行上下文（Verbose 为叠加级别，0 表示未开启）。
/// 颜色分两轨判定：Color 用于 stdout 的人类轨报告，ErrorColor 用于 stderr。
/// </summary>
internal sealed record RunContext(
    bool Json,
    bool Quiet,
    int Verbose,
    bool Color,
    bool ErrorColor,
    bool Split,
    string Target,
    bool TargetSpecified,
    string? FilePath)
{
    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    internal static RunContext From(ParseResult parseResult, GlobalOptions globals)
    {
        bool noColor = parseResult.GetValue(globals.NoColor);
        bool targetSpecified = parseResult.GetResult(globals.Target) is OptionResult targetResult
            && targetResult.IdentifierTokenCount > 0;
        string? filePath = parseResult.GetResult(globals.File) is OptionResult fileResult
            && fileResult.IdentifierTokenCount > 0
            ? parseResult.GetValue(globals.File)
            : null;
        return new RunContext(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StdoutColorEnabled(noColor),
            ErrorColor: ConsoleMode.StderrColorEnabled(noColor),
            Split: parseResult.GetValue(globals.Split),
            Target: parseResult.GetValue(globals.Target) ?? EnvTarget.Process,
            TargetSpecified: targetSpecified,
            FilePath: filePath);
    }
}
