using System.CommandLine;
using System.CommandLine.Parsing;

namespace Jsoncheck;

/// <summary>显式比较动作。保留未加 --structure 的 diff 位置参数及响应文件中的同名路径。</summary>
internal static class DiffCommand
{
    internal const string Examples = """
          准备 before.json 和 after.json，例如 {"api":{"id":1}} 和 {"api":{"id":"1"}}。
          jsoncheck diff before.json after.json --structure
          jsoncheck diff before.json after.json --structure --pointer /api --json
        """;

    internal static bool Requested(ParseResult parsed, GlobalOptions options)
        => parsed.GetResult(options.Structure) is { Implicit: false }
            || parsed.GetResult(options.Pointer) is { Implicit: false };

    internal static (string Pointer, string[] Tokens) ReadOptions(
        ParseResult parsed, GlobalOptions options, string[] parsedFiles, string[] files)
    {
        Option[] incompatible = [options.Pretty, options.SortKeys, options.Get, options.Assertions,
            options.DuplicateKeys, options.ExpectType, options.InputFormat];
        if (parsedFiles is not ["diff", ..] || files.Length != 3 || files.Contains("-")
            || !parsed.GetValue(options.Structure)
            || parsed.GetResult(options.Structure) is not OptionResult { IdentifierTokenCount: 1 }
            || parsed.GetResult(options.Pointer) is OptionResult { IdentifierTokenCount: > 1 }
            || incompatible.Any(option => parsed.GetResult(option) is { Implicit: false }))
            throw JsoncheckException.Usage("结构比较用法为 jsoncheck diff 旧文件 新文件 --structure [--pointer 路径]。");
        string pointer = parsed.GetValue(options.Pointer) ?? "";
        if (!JsonPointer.TryParse(pointer, out var tokens, out string? error))
            throw JsoncheckException.InvalidPointer(error ?? "无效的 JSON Pointer");
        return (pointer, tokens);
    }
}
