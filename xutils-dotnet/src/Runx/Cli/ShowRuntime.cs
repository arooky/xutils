using System.CommandLine;
using System.CommandLine.Parsing;

namespace Runx;

/// <summary>
/// <c>show</c> 运行骨架：拒绝执行类选项，只读还原记录，再用与执行路径相同的报告渲染。
/// 不启动进程。记录有效时进程退出码恒为 0。
/// </summary>
internal static class ShowRuntime
{
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        ToolOptions tools,
        bool hadSeparator,
        string dir)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            if (hadSeparator)
            {
                throw RunxException.Usage("show 不执行命令，不能使用 --");
            }

            if (ExecutionOptionSpecified(parseResult, globals, tools))
            {
                throw RunxException.Usage("show 是只读查看，不接受 --timeout、--tee、--env、--context、--out、--dry-run");
            }

            int? tailBytes = TailBytes.Read(parseResult, tools.TailBytes);
            RunReport report = RunRecordStore.Load(dir, tailBytes);
            return WriteView(ctx, report);
        }
        catch (RunxException e)
        {
            return Fail(ctx, e);
        }
        catch (UnauthorizedAccessException e)
        {
            return Fail(ctx, RunxException.PermissionDenied(e.Message));
        }
        catch (IOException)
        {
            return Fail(ctx, RunxException.PermissionDenied(dir));
        }
    }

    internal static bool ExecutionOptionSpecified(ParseResult parseResult, GlobalOptions globals, ToolOptions tools)
        => Specified(parseResult, tools.Timeout)
           || Specified(parseResult, tools.OutDir)
           || Specified(parseResult, tools.Tee)
           || Specified(parseResult, tools.Context)
           || Specified(parseResult, tools.Env)
           || Specified(parseResult, globals.DryRun);

    private static bool Specified(ParseResult parseResult, Option option)
        => parseResult.GetResult(option) is OptionResult result && !result.Implicit && result.IdentifierTokenCount > 0;

    private static int WriteView(RunContext ctx, RunReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report, error: null, command: JsonOut.ShowCommandName));
        }
        else if (ctx.Quiet)
        {
            Console.Write(report.ToQuietText());
        }
        else
        {
            Console.Write(report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
        }

        return ExitCodes.Ok;
    }

    private static int Fail(RunContext ctx, RunxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(e, JsonOut.ShowCommandName));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }

        return e.ExitCode;
    }
}
