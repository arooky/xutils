using System.CommandLine;
using System.CommandLine.Parsing;

namespace Jsoncheck;

internal static class DocumentationMode
{
    internal static int? TryExecute(ParseResult parsed, GlobalOptions options, Argument<string[]> files, string[] literalFiles)
    {
        string? shell = parsed.GetValue(options.Completion);
        bool manual = parsed.GetValue(options.Man);
        bool manualSpecified = parsed.GetResult(options.Man) is OptionResult { IdentifierTokenCount: > 0 };
        if (shell is null && !manualSpecified) return null;
        Option[] business = [options.Json, options.Pretty, options.SortKeys, options.DuplicateKeys,
            options.Structure, options.Baseline, options.Quality, options.Rules, options.SampleLimit, options.Pointer, options.Get, options.Assertions, options.ExpectType, options.InputFormat];
        bool duplicate = new Option[] { options.Completion, options.Man }
            .Any(option => parsed.GetResult(option) is OptionResult { IdentifierTokenCount: > 1 });
        if (manualSpecified && !manual || shell is not null && manualSpecified || duplicate
            || parsed.GetValue(files) is { Length: > 0 } || literalFiles.Length > 0
            || business.Any(option => parsed.GetResult(option) is { Implicit: false }))
            throw JsoncheckException.Usage("补全和手册请单独使用，例如 jsoncheck --completion bash 或 jsoncheck --man。");
        Console.Write(shell is null ? ManPage.Text : CompletionScripts.For(shell));
        return ExitCodes.Ok;
    }
}
