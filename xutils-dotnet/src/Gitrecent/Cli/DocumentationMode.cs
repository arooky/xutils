using System.CommandLine;
using System.CommandLine.Parsing;
namespace Gitrecent;

internal static class DocumentationMode
{
    internal static int? TryExecute(ParseResult parsed, GlobalOptions options, QueryOptions query, string[] paths)
    {
        string? shell = parsed.GetValue(options.Completion);
        bool manual = parsed.GetValue(options.Man);
        bool specified = parsed.GetResult(options.Man) is OptionResult { IdentifierTokenCount: > 0 };
        if (shell is null && !specified) return null;
        Option[] business = [options.Json, query.Limit, query.Days, query.Since, query.Author,
            query.FirstParent, query.Group, query.Extensions, query.Heatmap, query.Range, query.FilesOnly,
            query.Net, query.Staged, query.Unstaged, query.Untracked, query.Renames, query.Status, query.Zero, query.Existing];
        bool duplicate = new Option[] { options.Completion, options.Man }
            .Any(option => parsed.GetResult(option) is OptionResult { IdentifierTokenCount: > 1 });
        if (specified && !manual || shell is not null && specified || duplicate || paths.Length > 0
            || parsed.GetValue(query.Repo) is not null || parsed.GetValue(query.Paths) is { Length: > 0 }
            || business.Any(option => parsed.GetResult(option) is { Implicit: false }))
            throw GitrecentException.Usage("补全和手册请单独使用，例如 gitrecent --completion bash 或 gitrecent --man。");
        Console.Write(shell is null ? ManPage.Text : CompletionScripts.For(shell));
        return ExitCodes.Ok;
    }
}
