using System.CommandLine;
using System.CommandLine.Parsing;
namespace Linex;
internal static class DocumentationMode
{
    internal static bool Specified(ParseResult parsed, Option option) => parsed.GetResult(option) is OptionResult { Implicit: false, IdentifierTokenCount: > 0 };
    internal static bool HasOptions(ParseResult parsed, GlobalOptions options) => Specified(parsed, options.Completion) || Specified(parsed, options.Man);
    internal static int? TryExecute(ParseResult parsed, GlobalOptions options, Argument<string[]> paths, string[] literal)
    {
        if (!HasOptions(parsed, options)) return null;
        string? shell = parsed.GetValue(options.Completion);
        bool manual = parsed.GetValue(options.Man);
        Option[] business = [options.Json, options.Extensions, options.LongerThan, options.Histogram, options.TextMetrics, options.Files0From];
        bool duplicate = new Option[] { options.Completion, options.Man }.Any(option => parsed.GetResult(option) is OptionResult { IdentifierTokenCount: > 1 });
        if (Specified(parsed, options.Man) && !manual || shell is not null && Specified(parsed, options.Man) || duplicate
            || (parsed.GetValue(paths)?.Length ?? 0) > 0 || literal.Length > 0 || business.Any(option => Specified(parsed, option)))
        {
            Console.Error.WriteLine("linex: 补全和手册请单独使用，例如 linex --completion bash 或 linex --man。");
            return ExitCodes.Usage;
        }
        ArtifactText.Write(shell is null ? ManPage.Text : CompletionScripts.For(shell));
        return ExitCodes.Ok;
    }
}
