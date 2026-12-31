using System.CommandLine;
using System.CommandLine.Parsing;
using XUtils.Cli;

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
            if (parseResult.GetResult(query.StagedContent) is not null || parseResult.GetResult(query.ContentRepo) is not null)
                return ReadContent(parseResult, globals, query, dashPaths);
            if (DocumentationMode.TryExecute(parseResult, globals, query, dashPaths) is int code) return code;
            bool filesOnly = parseResult.GetValue(query.FilesOnly);
            bool net = parseResult.GetValue(query.Net);
            string? source = WorkingSource(parseResult, query);
            bool renames = parseResult.GetValue(query.Renames);
            string? status = parseResult.GetValue(query.Status);
            if (!net && source is null or "untracked" && (renames || status is not null))
                throw GitrecentException.Usage("--renames 和 --status 需要与 --net、--staged 或 --unstaged 一起使用。");
            if (net && parseResult.GetResult(query.Range) is null)
                throw GitrecentException.Usage("--net 需要与 --range A..B 一起使用。");
            NetChanges.ValidateFilter(status, renames);
            bool zero = parseResult.GetValue(query.Zero);
            bool existing = parseResult.GetValue(query.Existing);
            if (!filesOnly && (zero || existing))
                throw GitrecentException.Usage("--zero 和 --existing 需要与 --files-only 一起使用。");
            if (filesOnly && (ctx.Json || ctx.Quiet || ctx.Verbose > 0 || parseResult.GetValue(query.Group) is not null
                || parseResult.GetValue(query.Heatmap)))
                throw GitrecentException.Usage("--files-only 不能与 --json、--quiet、--verbose、--group 或 --heatmap 同用。");
            LogQuery logQuery = ReadQuery(parseResult, query, dashPaths);
            if (net && (logQuery.Endpoints is null || logQuery.Limit is not null || logQuery.Author is not null
                || logQuery.Days is not null || logQuery.Since is not null || logQuery.FirstParent
                || logQuery.Group is not null || logQuery.Heatmap))
                throw GitrecentException.Usage("--net 直接比较两个版本，不接受提交数量、作者、时间、第一父提交、分组或热力图。");
            GitLogParser.ValidateQuery(logQuery);

            string repo = ResolveRepo(parseResult.GetValue(query.Repo));
            GitIdentity identity = GitProcess.Identify(repo, beforeCommit: source is not null);
            ResolvedRange? resolved = null;
            if (logQuery.Endpoints is RangeEndpoints endpoints)
            {
                string fromSha = GitProcess.ResolveCommit(identity.TopLevel, endpoints.From);
                string toSha = GitProcess.ResolveCommit(identity.TopLevel, endpoints.To);
                resolved = new ResolvedRange(endpoints.Expression, fromSha, toSha);
            }

            if (source is not null || net && (!filesOnly || renames || status is not null))
            {
                var parser = new NetChanges(renames, status, logQuery.Extensions, source == "untracked", filesOnly);
                if (source is null) GitProcess.Changes(identity.TopLevel, logQuery, resolved!, renames, parser);
                else GitProcess.WorkingChanges(identity, logQuery, source, renames, parser);
                if (filesOnly)
                {
                    FileList.Write(identity.TopLevel, parser.CompletePaths(), zero, existing);
                    return ExitCodes.Ok;
                }
                var result = new NetSummary(identity.TopLevel, resolved, renames, status, logQuery.Paths,
                    logQuery.Extensions, parser.Complete(), source);
                GitProcess.ThrowIfInterrupted();
                if (ctx.Json) Console.WriteLine(JsonOut.Envelope(result));
                else Console.Write(result.ToHuman(ctx.Quiet, ctx.Verbose > 0));
                return ExitCodes.Ok;
            }

            if (filesOnly)
            {
                FileItem[] files = net ? GitProcess.NetFiles(identity.TopLevel, logQuery, resolved!)
                    : identity.Head is null && resolved is null ? []
                    : GitProcess.HistoryFiles(identity.TopLevel, logQuery, resolved);
                FileList.Write(identity.TopLevel, files.Select(file => file.Path), zero, existing);
                return ExitCodes.Ok;
            }

            ParsedCommit[] parsed = identity.Head is null && resolved is null
                ? []
                : GitProcess.Log(identity.TopLevel, logQuery, resolved);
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

    private static int ReadContent(ParseResult parsed, GlobalOptions globals, QueryOptions query, string[] dashPaths)
    {
        if (parsed.GetResult(query.StagedContent) is not { IdentifierTokenCount: 1 }
            || parsed.GetResult(query.ContentRepo) is { IdentifierTokenCount: > 1 }
            || parsed.GetValue(query.Repo) is not null || parsed.GetValue(query.Paths) is { Length: > 0 }
            || dashPaths.Length > 0 || parsed.CommandResult.Command.Options.Any(option =>
                option != query.StagedContent && option != query.ContentRepo && option != globals.NoColor
                && parsed.GetResult(option) is { Implicit: false }))
            throw GitrecentException.Usage("--staged-content 只接受一个路径，可配合 --repo 和 --no-color。");

        string path = StagedEntry.ValidatePath(parsed.GetValue(query.StagedContent)!);
        if (!Console.IsOutputRedirected)
            throw GitrecentException.Usage("--staged-content 输出原始字节，请使用管道或重定向到文件。");
        string? directory = parsed.GetValue(query.ContentRepo);
        if (directory is not null && string.IsNullOrWhiteSpace(directory))
            throw GitrecentException.InvalidPath(directory);
        string repo = ResolveRepo(directory, contentRepo: true);
        ReadOnlyMemory<byte> bytes = GitProcess.StagedContent(repo, path);
        GitProcess.ThrowIfInterrupted();
        RawOutput.Write(bytes.Span);
        return ExitCodes.Ok;
    }

    private static string? WorkingSource(ParseResult parsed, QueryOptions query)
    {
        string? source = null;
        foreach (var option in new[] { query.Staged, query.Unstaged, query.Untracked })
        {
            if (parsed.GetResult(option) is not OptionResult { Implicit: false } result) continue;
            if (source is not null || result.IdentifierTokenCount != 1 || !parsed.GetValue(option))
                throw GitrecentException.Usage("请只选一次 --staged、--unstaged 或 --untracked。");
            source = option.Name[2..];
        }
        if (source is null) return null;
        Option[] history = [query.Net, query.Range, query.Limit, query.Days, query.Since, query.Author,
            query.FirstParent, query.Group, query.Heatmap];
        if (history.Any(option => parsed.GetResult(option) is { Implicit: false }))
            throw GitrecentException.Usage("提交前查询不接受 --net、--range、数量、时间、作者、第一父提交、分组或热力图。");
        return source;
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

    private static string ResolveRepo(string? repo, bool contentRepo = false)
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
            if (raw.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || OperatingSystem.IsWindows() && ContainsWindowsDevice(raw)) throw GitrecentException.InvalidPath(raw);
            full = Path.GetFullPath(raw);
            if (OperatingSystem.IsWindows() && ContainsWindowsDevice(full)) throw GitrecentException.InvalidPath(raw);
        }
        catch (ArgumentException)
        {
            throw GitrecentException.InvalidPath(raw);
        }
        catch (NotSupportedException)
        {
            throw GitrecentException.InvalidPath(raw);
        }
        catch (PathTooLongException)
        {
            throw GitrecentException.InvalidPath(raw);
        }
        catch (UnauthorizedAccessException)
        {
            throw GitrecentException.PermissionDenied(raw);
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(full);
            if ((attributes & FileAttributes.Directory) == 0 || !Directory.Exists(full))
            {
                throw GitrecentException.NotADirectory(full, contentRepo);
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
        catch (FileNotFoundException) { throw GitrecentException.NotFound(full); }
        catch (DirectoryNotFoundException) { throw GitrecentException.NotFound(full); }
        catch (PathTooLongException) { throw GitrecentException.InvalidPath(raw); }
        catch (ArgumentException) { throw GitrecentException.InvalidPath(raw); }
        catch (IOException error) when (OperatingSystem.IsWindows() && (error.HResult & 0xFFFF) is 123 or 161 or 206)
        { throw GitrecentException.InvalidPath(raw); }
        catch (IOException)
        {
            throw GitrecentException.PermissionDenied(full);
        }

        return full;
    }

    /// <summary>Win32保留设备不能作仓库目录；盘符/UNC根由Path API处理，不自造路径解析器。</summary>
    internal static bool ContainsWindowsDevice(string full)
    {
        string root = Path.GetPathRoot(full) ?? "";
        // Path.GetFullPath("NUL")可返回根本身为\\.\NUL的设备路径；其设备名不能被根剥离吞掉。
        string rest = full[root.Length..];
        if (root.StartsWith(@"\\.\", StringComparison.Ordinal) || root.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            string device = root[4..].TrimEnd('\\', '/');
            if (!device.Contains('\\') && !device.Contains('/')) rest = device + "/" + rest;
        }
        foreach (string segment in rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            string name = segment.TrimEnd(' ', '.');
            int separator = name.IndexOfAny(['.', ':']);
            if (separator >= 0) name = name[..separator];
            if (name.Equals("CON", StringComparison.OrdinalIgnoreCase) || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || name.Equals("AUX", StringComparison.OrdinalIgnoreCase) || name.Equals("NUL", StringComparison.OrdinalIgnoreCase)
                || name.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || name.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && (name[3] is >= '1' and <= '9' or '¹' or '²' or '³')) return true;
        }
        return false;
    }

    private static void WriteResult(RunContext ctx, RecentSummary summary)
    {
        GitProcess.ThrowIfInterrupted();
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(summary));
            return;
        }

        string text = ctx.Quiet
            ? summary.ToQuietText(terminal: !Console.IsOutputRedirected)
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
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {DisplayText.Escape(e.Message)}");
            if (e.HasGuidance) return e.ExitCode;
            Console.Error.WriteLine(e.ExitCode switch
            {
                ExitCodes.Usage => "用 gitrecent --help 查看仓库、路径和时间筛选用法。",
                ExitCodes.InvalidInput => "请检查范围、时间、数量和路径；用 gitrecent --man 查看限制。",
                ExitCodes.NotFound => "请确认仓库目录存在，并且PATH中可找到git。",
                ExitCodes.PermissionDenied => "请检查仓库目录和Git对象的读取权限。",
                ExitCodes.Timeout => "Git查询超过30秒；请缩小提交范围或路径后重试。",
                _ => "请确认仓库可读且Git可正常查询，再重试。",
            });
        }
        return e.ExitCode;
    }
}
