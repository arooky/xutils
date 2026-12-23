using System.CommandLine;
using System.CommandLine.Parsing;

namespace Jsoncheck;

/// <summary>
/// 单次调用的运行上下文（Verbose 为叠加级别，0 表示未开启）。
/// 颜色分两轨判定：Color 用于 stdout 的人类轨报告，ErrorColor 用于 stderr。
/// </summary>
internal sealed record RunContext(
    bool Json, bool Quiet, int Verbose, bool Color, bool ErrorColor, bool Pretty, bool DuplicateKeys, string? Get,
    string? ExpectType, bool SortKeys, string InputFormat, AssertionPlan? Assertions = null)
{
    internal bool Streaming => !Pretty && !DuplicateKeys && Get is null && Assertions is not { RootTypesOnly: false };

    internal CheckResult CheckRoot(CheckResult result) => Assertions?.CheckRoot(result) ?? result;

    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    internal static RunContext From(ParseResult parseResult, GlobalOptions globals)
    {
        bool noColor = parseResult.GetValue(globals.NoColor);
        return new RunContext(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StdoutColorEnabled(noColor),
            ErrorColor: ConsoleMode.StderrColorEnabled(noColor),
            Pretty: parseResult.GetValue(globals.Pretty),
            DuplicateKeys: parseResult.GetValue(globals.DuplicateKeys),
            Get: parseResult.GetValue(globals.Get),
            ExpectType: ReadExpectType(parseResult, globals.ExpectType),
            SortKeys: parseResult.GetValue(globals.SortKeys),
            InputFormat: "json");
    }

    internal AssertionPlan? ReadAssertions(ParseResult parseResult, Option<string[]> option)
    {
        if (parseResult.GetResult(option) is not OptionResult { IdentifierTokenCount: > 0 } result)
        {
            return null;
        }

        if (Get is not null || Pretty || SortKeys)
        {
            throw JsoncheckException.Usage("--assert 不能与 --get、--pretty 或 --sort-keys 同用");
        }

        // 多值选项可能把紧邻的下一个选项作为参数。合法的类型名和指针均不以减号开头。
        if (result.Tokens.Count != result.IdentifierTokenCount || result.Tokens.Any(token => token.Value.StartsWith('-')))
        {
            throw JsoncheckException.Usage("每个 --assert 需要一个参数");
        }

        return new AssertionPlan(result.Tokens.Select(token => PointerAssertion.Parse(token.Value)).ToArray());
    }

    /// <summary>
    /// 读取 --input-format。未出现时为 json。缺值由解析器拒绝；未知值与重复指定在这里拒绝，且不读输入。
    /// </summary>
    internal static string ReadInputFormat(ParseResult parseResult, Option<string> option)
    {
        if (parseResult.GetResult(option) is not OptionResult result || result.Implicit || result.IdentifierTokenCount == 0)
        {
            return "json";
        }

        if (result.IdentifierTokenCount != 1 || result.Tokens.Count != 1)
        {
            throw JsoncheckException.Usage("--input-format must be specified once");
        }

        string value = result.Tokens[0].Value;
        if (value is not ("json" or "jsonl"))
        {
            throw JsoncheckException.Usage("--input-format must be one of: json, jsonl");
        }

        return value;
    }

    /// <summary>
    /// 读取 --expect-type 的原始 token。未出现该 flag 时返回 null。
    /// 参数字符串 "null" 是合法类型名，不得与未指定混淆。重复指定与非法值由调用方在读取前拒绝。
    /// </summary>
    internal static string? ReadExpectType(ParseResult parseResult, Option<string> option)
    {
        if (parseResult.GetResult(option) is not OptionResult result || result.Implicit || result.IdentifierTokenCount == 0)
        {
            return null;
        }

        if (result.IdentifierTokenCount != 1 || result.Tokens.Count != 1)
        {
            throw JsoncheckException.Usage("--expect-type must be specified once");
        }

        return result.Tokens[0].Value;
    }
}
