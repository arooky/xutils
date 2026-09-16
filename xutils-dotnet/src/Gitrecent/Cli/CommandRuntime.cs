using System.CommandLine;
using System.CommandLine.Parsing;

namespace Gitrecent;

/// <summary>
/// 命令运行骨架：解析路径、spawn git、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>执行一次摘要并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Option<int> limitOption,
        Option<int?> daysOption,
        Option<string?> authorOption,
        Argument<string?> repoArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            int limit = parseResult.GetValue(limitOption);
            int? days = parseResult.GetValue(daysOption);
            string? author = parseResult.GetValue(authorOption);
            GitLogParser.ValidateQuery(limit, days);

            string repo = ResolveRepo(parseResult.GetValue(repoArgument));
            GitIdentity identity = GitProcess.Identify(repo);
            string logText = identity.Head is null
                ? ""
                : GitProcess.Log(identity.TopLevel, limit, days, author);
            ParsedCommit[] parsed = GitLogParser.Parse(logText);
            RecentSummary summary = GitLogParser.ToSummary(
                identity.TopLevel, identity.Branch, identity.Head, limit, days, author, parsed);
            WriteResult(ctx, summary);
            return ExitCodes.Ok;
        }
        catch (GitrecentException e)
        {
            return Fail(ctx, e);
        }
    }

    private static string ResolveRepo(string? repo)
    {
        if (repo is not null && repo != "-" && repo.StartsWith('-'))
        {
            throw GitrecentException.Usage($"unknown option '{repo}'");
        }
        string raw = string.IsNullOrWhiteSpace(repo) ? Environment.CurrentDirectory : repo;
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw GitrecentException.NotFound(raw);
        }

        string full;
        try
        {
            full = Path.GetFullPath(raw);
        }
        catch (ArgumentException)
        {
            throw GitrecentException.NotFound(raw);
        }
        catch (NotSupportedException)
        {
            throw GitrecentException.NotFound(raw);
        }
        catch (PathTooLongException)
        {
            throw GitrecentException.NotFound(raw);
        }
        catch (UnauthorizedAccessException)
        {
            throw GitrecentException.PermissionDenied(raw);
        }

        try
        {
            if (!Path.Exists(full))
            {
                throw GitrecentException.NotFound(full);
            }
            if (!Directory.Exists(full))
            {
                throw GitrecentException.NotADirectory(full);
            }
        }
        catch (GitrecentException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            throw GitrecentException.PermissionDenied(full);
        }
        catch (IOException)
        {
            throw GitrecentException.PermissionDenied(full);
        }

        return full;
    }

    private static void WriteResult(RunContext ctx, RecentSummary summary)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(summary));
            return;
        }

        string text = ctx.Quiet
            ? summary.ToQuietText()
            : summary.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1);
        Console.Write(text);
    }

    private static int Fail(RunContext ctx, GitrecentException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }
        return e.ExitCode;
    }
}
