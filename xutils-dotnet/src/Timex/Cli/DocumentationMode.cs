using System.CommandLine;
using System.CommandLine.Parsing;

namespace Timex;

internal static class DocumentationMode
{
    internal static int? TryExecute(ParseResult parsed, GlobalOptions options, ToolOptions tools, string[] explicitCommand)
    {
        string? shell = parsed.GetValue(options.Completion);
        bool manual = parsed.GetValue(options.Man);
        bool manualSpecified = parsed.GetResult(options.Man) is OptionResult { IdentifierTokenCount: > 0 };
        if (shell is null && !manualSpecified) return null;
        Option[] timing = [options.Json, tools.Runs, tools.Warmup, tools.Timeout, tools.Resources,
            tools.ExcludeFailures, tools.MinTime, tools.MaxRuns, tools.DiscardChildOutput, tools.ChildOutputDir];
        bool duplicate = new Option[] { options.Completion, options.Man }
            .Any(option => parsed.GetResult(option) is OptionResult { IdentifierTokenCount: > 1 });
        if (manualSpecified && !manual || shell is not null && manualSpecified || duplicate
            || explicitCommand.Length > 0 || parsed.GetValue(tools.Command) is { Length: > 0 }
            || parsed.UnmatchedTokens.Count > 0 || timing.Any(option => parsed.GetResult(option) is { Implicit: false }))
        {
            return CommandRuntime.Fail(RunContext.From(parsed, options), "usage_error",
                "补全和手册请单独使用，例如 timex --completion bash 或 timex --man。", ExitCodes.Usage);
        }
        Console.Write(shell is null ? ManPage.Text : CompletionScripts.For(shell));
        return ExitCodes.Success;
    }
}
