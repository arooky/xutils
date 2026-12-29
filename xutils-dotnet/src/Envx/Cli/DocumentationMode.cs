using System.CommandLine;
using System.CommandLine.Parsing;

namespace Envx;

/// <summary>显式文档选项不占用变量位置名，且在读取配置或环境之前完成校验。</summary>
internal static class DocumentationMode
{
    internal static int? TryExecute(ParseResult result, GlobalOptions options, Argument<string[]> name)
    {
        string? shell = result.GetValue(options.Completion);
        bool manual = result.GetValue(options.Man);
        bool manualSpecified = result.GetResult(options.Man) is OptionResult { IdentifierTokenCount: > 0 };
        if (shell is null && !manualSpecified) return null;
        Option[] queryOptions = [options.Json, options.Check, options.NonEmpty, options.Split, options.Reveal, options.Target, options.File, options.NamesFrom];
        bool duplicate = new Option[] { options.Completion, options.Man }
            .Any(option => result.GetResult(option) is OptionResult { IdentifierTokenCount: > 1 });
        if (manualSpecified && !manual || shell is not null && manualSpecified || duplicate || result.GetValue(name) is { Length: > 0 }
            || queryOptions.Any(option => result.GetResult(option) is { Implicit: false }))
        {
            Console.Error.WriteLine("envx: 补全和手册请单独使用，例如 envx --completion bash 或 envx --man。");
            return ExitCodes.Usage;
        }
        Console.Write(shell is not null ? CompletionScripts.For(shell) : ManPage.Text);
        return ExitCodes.Ok;
    }
}
