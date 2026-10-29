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
        QueryOptions query,
        string[] dashPaths)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            LogQuery logQuery = ReadQuery(parseResult, query, dashPaths);
            GitLogParser.ValidateQuery(logQuery);

            string repo = ResolveRepo(parseResult.GetValue(query.Repo));
            GitIdentity identity = GitProcess.Identify(repo);
            ResolvedRange? resolved = null;
            if (logQuery.Endpoints is RangeEndpoints endpoints)
            {
                string fromSha = GitProcess.ResolveCommit(identity.TopLevel, endpoints.From);
                string toSha = GitProcess.ResolveCommit(identity.TopLevel, endpoints.To);
                resolved = new ResolvedRange(endpoints.Expression, fromSha, toSha);
            }

            string logText = identity.Head is null && resolved is null
                ? ""
                : GitProcess.Log(identity.TopLevel, logQuery, resolved);
            ParsedCommit[] parsed = GitLogParser.Parse(logText);
            RangeInfo? rangeInfo = null;
            if (resolved is not null)
            {
                (ParsedCommit[] selected, bool truncated) = GitLogParser.TakeCandidates(
                    parsed, logQuery.Limit, GitLogParser.MaxRangeCommits);
                parsed = selected;
                rangeInfo = new RangeInfo(resolved.Expression, resolved.FromSha, resolved.ToSha, truncated);
            }

            RecentSummary summary = GitLogParser.ToSummary(
                identity.TopLevel, identity.Branch, identity.Head, logQuery, parsed, rangeInfo);
            WriteResult(ctx, summary);
            return ExitCodes.Ok;
        }
        catch (GitrecentException e)
        {
            return Fail(ctx, e);
        }
    }

    private static LogQuery ReadQuery(ParseResult parseResult, QueryOptions query, string[] dashPaths)
    {
        int? days = parseResult.GetValue(query.Days);
        string? since = parseResult.GetValue(query.Since);
        string? author = parseResult.GetValue(query.Author);
        bool firstParent = parseResult.GetValue(query.FirstParent);
        string? group = parseResult.GetValue(query.Group);
        // 扩展名在 spawn git 之前规范化；非法值在这里抛，不会进入 Identify / Log。
        string[]? extensions = GitLogParser.NormalizeExtensions(parseResult.GetValue(query.Extensions));
        bool heatmap = parseResult.GetValue(query.Heatmap);
        string[] ranges = parseResult.GetValue(query.Range) ?? [];
        RangeEndpoints? endpoints = null;
        if (ranges.Length > 1)
        {
            throw GitrecentException.InvalidRangeSyntax();
        }
        if (ranges.Length == 1)
        {
            endpoints = GitLogParser.ParseRangeExpression(ranges[0]);
        }

        bool limitExplicit = parseResult.GetResult(query.Limit) is OptionResult limitResult
            && !limitResult.Implicit
            && limitResult.IdentifierTokenCount > 0;
        int? limit = limitExplicit
            ? parseResult.GetValue(query.Limit)
            : endpoints is null ? GitLogParser.DefaultLimit : null;
        string[] positional = parseResult.GetValue(query.Paths) ?? [];
        foreach (string path in positional)
        {
            // 以 - 开头的 pathspec 必须写在 -- 之后，否则与未知 flag 一样拒绝。
            if (path.StartsWith('-'))
            {
                throw GitrecentException.Usage($"unknown option '{path}'");
            }
        }
        string[] paths = ConcatPaths(positional, dashPaths);
        return new LogQuery(limit, days, since, author, firstParent, paths, group, extensions, heatmap, endpoints);
    }

    private static string[] ConcatPaths(string[] positional, string[] dashPaths)
    {
        if (positional.Length == 0)
        {
            return dashPaths.Length == 0 ? [] : dashPaths;
        }
        if (dashPaths.Length == 0)
        {
            return positional;
        }
        var merged = new string[positional.Length + dashPaths.Length];
        positional.CopyTo(merged, 0);
        dashPaths.CopyTo(merged, positional.Length);
        return merged;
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
