using System.CommandLine;
using System.CommandLine.Parsing;

namespace Jsoncheck;

internal sealed record BaselineCommand(string Baseline, string[] Files, bool Jsonl, string Pointer, string[] Tokens)
{
    internal const string Examples = """
          以 before.json 为基准。first.json 和 second.json 各一份文档，rows.jsonl 每行一份。
          jsoncheck --baseline before.json first.json second.json --json
          jsoncheck --baseline before.json --input-format jsonl --pointer /api rows.jsonl
        """;

    internal static bool Requested(ParseResult parsed, GlobalOptions options)
        => parsed.GetResult(options.Baseline) is { Implicit: false };

    internal static BaselineCommand Read(ParseResult parsed, GlobalOptions options, string[] files)
    {
        Option[] incompatible = [options.Pretty, options.SortKeys, options.Get, options.Assertions,
            options.DuplicateKeys, options.ExpectType, options.Structure];
        if (parsed.GetResult(options.Baseline) is not OptionResult { IdentifierTokenCount: 1 }
            || parsed.GetValue(options.Baseline) is not string path || path == "-"
            || parsed.GetResult(options.Pointer) is OptionResult { IdentifierTokenCount: > 1 }
            || incompatible.Any(o => parsed.GetResult(o) is { Implicit: false })
            || files.Length > 1 && files.Contains("-"))
            throw JsoncheckException.Usage("请指定一个普通 JSON 基准文件，待比较的文件与标准输入不能混用。");
        string format = RunContext.ReadInputFormat(parsed, options.InputFormat);
        string pointer = parsed.GetValue(options.Pointer) ?? "";
        if (!JsonPointer.TryParse(pointer, out var tokens, out string? error))
            throw JsoncheckException.InvalidPointer(error ?? "无效的 JSON Pointer");
        return new(path, files.Length == 0 ? ["-"] : files, format == "jsonl", pointer, tokens);
    }
}
