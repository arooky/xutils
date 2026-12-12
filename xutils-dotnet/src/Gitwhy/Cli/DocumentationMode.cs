using System.CommandLine;
using System.CommandLine.Parsing;

namespace Gitwhy;

internal static class DocumentationMode
{
    internal static int? TryExecute(ParseResult parsed, GlobalOptions options, Argument<string> path, string[] literal)
    {
        string? shell = parsed.GetValue(options.Completion);
        bool manualSpecified = parsed.GetResult(options.Man) is OptionResult { IdentifierTokenCount: > 0 };
        if (shell is null && !manualSpecified) return null;
        Option[] business = [options.Json, options.Stat, options.ShowFiles, options.Follow, options.Line, options.History, options.Lines, options.Revision, options.Compare];
        if (manualSpecified && !parsed.GetValue(options.Man) || shell is not null && manualSpecified
            || parsed.GetValue(path) is not null || literal.Length > 0
            || business.Any(option => parsed.GetResult(option) is { Implicit: false })
            || new Option[] { options.Completion, options.Man }.Any(option => parsed.GetResult(option) is OptionResult { IdentifierTokenCount: > 1 }))
            throw GitwhyException.Usage("补全和手册请单独使用，例如 gitwhy --completion bash 或 gitwhy --man。");
        Console.Write(shell is null ? ManPage.Text : CompletionScripts.For(shell));
        return ExitCodes.Ok;
    }
}
