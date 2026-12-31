using System.CommandLine;
using System.CommandLine.Parsing;
using XUtils.Cli;

namespace Gitwhy;

/// <summary>
/// 命令运行骨架：解析路径、spawn git、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。Git 是 I/O。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>执行一次查询并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> pathArgument, string[] literalPaths)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            int? artifact = DocumentationMode.TryExecute(parseResult, globals, pathArgument, literalPaths);
            if (artifact is not null) return artifact.Value;
            string? parsedPath = parseResult.GetValue(pathArgument);
            if (literalPaths.Length + (parsedPath is null ? 0 : 1) != 1)
                throw GitwhyException.Usage("请指定一个路径，用 gitwhy --help 查看示例。");
            string? raw = literalPaths.Length == 1 ? literalPaths[0] : parsedPath;
            if (raw is null)
            {
                throw GitwhyException.Usage("expected exactly one path");
            }

            // `--` 之后的 token 已是路径。没有 DoubleDash 时仍拒绝，避免把未知选项当成路径。
            if (raw != "-" && raw.StartsWith('-') && literalPaths.Length == 0 && !IsArgumentAfterDoubleDash(parseResult, raw))
            {
                throw GitwhyException.Usage($"unknown option '{raw}'");
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                throw GitwhyException.InvalidPath(raw);
            }

            string? lineRaw = parseResult.GetValue(globals.Line);
            int? line = null;
            if (lineRaw is not null)
            {
                if (!GitBlameParser.TryParseLineNumber(lineRaw, out int parsedLine))
                {
                    throw GitwhyException.InvalidLine(lineRaw);
                }

                line = parsedLine;
            }

            bool follow = parseResult.GetValue(globals.Follow);
            int? history = ReadHistory(parseResult, globals);
            GitBlameParser.LineSpan? lines = ReadLines(parseResult, globals);
            string? revisionArg = ReadRevision(parseResult, globals);
            string? compare = parseResult.GetValue(globals.Compare)?.Trim();
            if (compare is not null)
            {
                if (lines is null || ctx.Stat)
                    throw GitwhyException.Usage("--compare 需要 --lines，并且不能与 --stat 一起使用。");
                if (compare.Length == 0) throw GitwhyException.InvalidRevision(compare);
            }
            bool showFiles = parseResult.GetValue(globals.ShowFiles);
            if (showFiles && (history is not null || lines is not null))
                throw GitwhyException.Usage("--show-files 只适用于单次提交，不能与 --history 或 --lines 同用。");
            if (showFiles && ctx.Quiet && !ctx.Json)
                throw GitwhyException.Usage("--quiet 只输出短提交号，请去掉 --quiet 或使用 --show-files --json。");
            if (lines is not null && (line is not null || history is not null || follow))
            {
                throw GitwhyException.Usage("--lines cannot be combined with --line, --history, or --follow");
            }

            if (line is not null && follow)
            {
                throw GitwhyException.Usage("--line cannot be combined with --follow");
            }

            string full = ResolveFullPath(raw);
            // 未钉修订的 --line 仍按工作区判断目录。--lines / --revision 改看目标树对象。
            if (lines is null && revisionArg is null && line is not null && Directory.Exists(full))
            {
                throw GitwhyException.InvalidPath(raw);
            }

            string startDir = DiscoverStartDir(full);
            GitIdentity identity = GitProcess.Identify(startDir);
            if (!identity.HasHead)
            {
                throw GitwhyException.NoHistory(raw);
            }

            string pathspec = ToPathspec(identity.TopLevel, full);
            if (lines is GitBlameParser.LineSpan span)
            {
                string oid = GitProcess.ResolveCommit(identity.TopLevel, revisionArg ?? "HEAD");
                if (compare is not null)
                {
                    string from = compare == (revisionArg ?? "HEAD") ? oid : GitProcess.ResolveCommit(identity.TopLevel, compare);
                    var before = ReadSide(identity.TopLevel, from, pathspec, raw, span);
                    var after = from == oid ? before : ReadSide(identity.TopLevel, oid, pathspec, raw, span);
                    WriteResult(ctx, LineComparison.Create(raw, identity.TopLevel, from, oid, span, before, after));
                }
                else
                {
                    EnsureBlameable(identity.TopLevel, oid, pathspec, raw);
                    WriteResult(ctx, QueryLines(raw, identity.TopLevel, oid, pathspec, span));
                }
                return ExitCodes.Ok;
            }

            string? revision = revisionArg is null
                ? null
                : GitProcess.ResolveCommit(identity.TopLevel, revisionArg);
            if (revision is not null && line is not null)
            {
                EnsureBlameable(identity.TopLevel, revision, pathspec, raw);
            }

            WhyReport report;
            if (history is int historyCount)
            {
                string logText = line is int historyLine
                    ? GitProcess.LogLineHistory(identity.TopLevel, pathspec, historyLine, historyCount, revision)
                    : GitProcess.Log(identity.TopLevel, pathspec, follow, historyCount, revision);
                IReadOnlyList<ParsedChange> parsedAll = GitLogParser.ParseAll(logText);
                if (parsedAll.Count == 0)
                {
                    throw GitwhyException.NoHistory(raw);
                }

                report = GitLogParser.ToReport(
                    raw,
                    identity.TopLevel,
                    parsedAll[0],
                    follow,
                    line,
                    historyCount,
                    parsedAll,
                    revision);
            }
            else if (line is int lineNumber)
            {
                string blameText = GitProcess.Blame(identity.TopLevel, pathspec, lineNumber, revision);
                ParsedChange? blamed = GitBlameParser.Parse(blameText);
                if (blamed is null)
                {
                    throw GitwhyException.NoHistory(raw);
                }
                if (GitBlameParser.IsUncommitted(blamed.Sha))
                {
                    // 只有未指定修订的单行 blame 能把全零提交解释成工作树编辑。
                    if (revision is null) throw GitwhyException.UncommittedLine(lineNumber);
                    throw GitwhyException.NoHistory(raw);
                }

                report = GitLogParser.ToReport(
                    raw,
                    identity.TopLevel,
                    blamed,
                    follow: false,
                    line: lineNumber,
                    revision: revision);
            }
            else
            {
                string logText = GitProcess.Log(identity.TopLevel, pathspec, follow, revision: revision);
                ParsedChange? parsed = GitLogParser.Parse(logText);
                if (parsed is null)
                {
                    throw GitwhyException.NoHistory(raw);
                }

                report = GitLogParser.ToReport(raw, identity.TopLevel, parsed, follow, revision: revision);
            }

            if (showFiles)
                report = report with { Files = GitProcess.ChangedFiles(identity.TopLevel, report.Sha) };
            WriteResult(ctx, report);
            return ExitCodes.Ok;
        }
        catch (GitwhyException e)
        {
            return Fail(ctx, e);
        }
    }

    /// <summary>
    /// 路径 token 出现在 <see cref="TokenType.DoubleDash"/> 之后时，即使以 <c>-</c> 开头也是操作数。
    /// </summary>
    private static bool IsArgumentAfterDoubleDash(ParseResult parseResult, string raw)
    {
        bool afterEnd = false;
        foreach (Token token in parseResult.Tokens)
        {
            if (token.Type == TokenType.DoubleDash)
            {
                afterEnd = true;
                continue;
            }

            if (afterEnd
                && token.Type == TokenType.Argument
                && string.Equals(token.Value, raw, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveFullPath(string raw)
    {
        try
        {
            return Path.GetFullPath(raw);
        }
        catch (ArgumentException)
        {
            throw GitwhyException.InvalidPath(raw);
        }
        catch (NotSupportedException)
        {
            throw GitwhyException.InvalidPath(raw);
        }
        catch (PathTooLongException)
        {
            throw GitwhyException.InvalidPath(raw);
        }
        catch (UnauthorizedAccessException)
        {
            throw GitwhyException.PermissionDenied(raw);
        }
    }

    /// <summary>
    /// 从路径推断 git -C 起点：文件用父目录，已存在的目录用自身，否则父目录（若存在）或 cwd。
    /// </summary>
    private static string DiscoverStartDir(string fullPath)
    {
        try
        {
            if (Directory.Exists(fullPath))
            {
                return fullPath;
            }

            if (File.Exists(fullPath))
            {
                string? parent = Path.GetDirectoryName(fullPath);
                return string.IsNullOrEmpty(parent) ? Environment.CurrentDirectory : parent;
            }

            string? missingParent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(missingParent) && Directory.Exists(missingParent))
            {
                return missingParent;
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw GitwhyException.PermissionDenied(fullPath);
        }
        catch (IOException)
        {
            throw GitwhyException.PermissionDenied(fullPath);
        }

        return Environment.CurrentDirectory;
    }

    /// <summary>
    /// 相对工作树根的 git 路径。Windows 上 <c>\</c> 是分隔符；Unix 上保留反斜杠，它是文件名的一部分。
    /// </summary>
    private static string ToPathspec(string topLevel, string fullPath)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(topLevel, fullPath);
        }
        catch (ArgumentException)
        {
            relative = fullPath;
        }

        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            return ".";
        }

        if (OperatingSystem.IsWindows())
        {
            return relative.Replace('\\', '/');
        }

        return relative;
    }

    /// <summary>目标快照里的路径必须是普通文件。缺路径与「不是文件」分开报。</summary>
    private static bool EnsureBlameable(string repo, string oid, string pathspec, string displayPath, bool allowMissing = false)
    {
        string listing = GitProcess.ListTree(repo, oid, pathspec);
        IReadOnlyList<TreeEntry> entries = GitTreeParser.Parse(listing);
        if (allowMissing && listing.Length != 0 && (!listing.EndsWith('\0') || entries.Count != listing.Count(c => c == '\0')))
            throw GitwhyException.GitFailed("快照路径记录不完整");
        TreeEntry? exact = null;
        foreach (TreeEntry entry in entries)
        {
            if (string.Equals(entry.Path, pathspec, StringComparison.Ordinal))
            {
                exact = entry;
                break;
            }
        }

        if (exact is null)
        {
            if (entries.Count == 0)
            {
                if (allowMissing) return false;
                throw GitwhyException.NotInSnapshot(displayPath);
            }

            throw GitwhyException.NotBlameable(displayPath);
        }

        if (!GitTreeParser.IsBlameableFile(exact.Value.Mode, exact.Value.Type))
        {
            throw GitwhyException.NotBlameable(displayPath);
        }
        return true;
    }

    // null 是快照无此路径，空数组是文件存在但没有请求的行。
    private static LineAttribution[]? ReadSide(string repo, string oid, string pathspec, string displayPath,
        GitBlameParser.LineSpan span)
    {
        if (!EnsureBlameable(repo, oid, pathspec, displayPath, allowMissing: true)) return null;
        string? data = GitProcess.ComparisonBlame(repo, oid, span.Start, span.End, pathspec);
        if (data is null) return [];
        var records = GitBlameParser.ParseLines(data);
        int count = span.End - span.Start + 1;
        if (records.Count == 0 || records.Count > count)
            throw GitwhyException.GitFailed("比较区间的归属记录数量无效");
        if (records.Count < count)
        {
            // Git 会把区间末尾截到文件尾。确认下一行确实越界，不能把截断的管道当作缺行。
            int next = span.Start + records.Count;
            if (GitProcess.ComparisonBlame(repo, oid, next, next, pathspec) is not null)
                throw GitwhyException.GitFailed("比较区间的归属记录不完整");
        }
        var lines = new LineAttribution[records.Count];
        for (int i = 0; i < records.Count; ++i)
        {
            var row = records[i];
            if (row.Line != span.Start + i || row.OriginalLine < 1 || row.OriginalPath.Length == 0
                || GitBlameParser.IsUncommitted(row.Sha))
                throw GitwhyException.GitFailed("比较区间的行归属无效");
            lines[i] = ToAttribution(row);
        }
        return lines;
    }

    private static LineAttribution ToAttribution(BlameLineRecord record)
        => new(record.Line, record.OriginalLine, record.Sha, GitLogParser.ToShortSha(record.Sha),
            record.AuthorName, record.AuthorEmail, record.AuthorDate, record.Subject, record.OriginalPath);

    /// <summary>
    /// 解析区间 blame。行数必须与请求闭区间一致，否则视为输入无效，不返回残缺列表。
    /// </summary>
    private static LineRangeReport QueryLines(
        string displayPath,
        string repo,
        string oid,
        string pathspec,
        GitBlameParser.LineSpan span)
    {
        string porcelain = GitProcess.BlameRange(repo, oid, span.Start, span.End, pathspec);
        IReadOnlyList<BlameLineRecord> records = GitBlameParser.ParseLines(porcelain);
        int expected = span.End - span.Start + 1;
        if (records.Count != expected)
        {
            throw GitwhyException.InvalidLines(span.Start + ":" + span.End);
        }

        var lines = new LineAttribution[expected];
        for (int i = 0; i < expected; i++)
        {
            BlameLineRecord record = records[i];
            if (record.Line != span.Start + i)
            {
                throw GitwhyException.InvalidLines(span.Start + ":" + span.End);
            }

            if (GitBlameParser.IsUncommitted(record.Sha))
            {
                throw GitwhyException.NoHistory(displayPath);
            }

            lines[i] = ToAttribution(record);
        }

        return new LineRangeReport(displayPath, repo, oid, span.Start, span.End, lines);
    }

    private static void WriteResult(RunContext ctx, WhyResult result)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(result));
            return;
        }

        switch (result)
        {
            case LineComparison comparison:
                Console.Write(comparison.ToText(ctx.Quiet, ctx.Verbose > 0));
                break;
            case LineRangeReport range:
                Console.Write(ctx.Quiet
                    ? range.ToQuietText()
                    : range.ToHumanText(ctx.Color, verbose: ctx.Verbose >= 1));
                break;
            case WhyReport report:
                Console.Write(ctx.Quiet
                    ? report.ToQuietText()
                    : report.History is not null
                        ? report.ToHistoryText(ctx.Color, verbose: ctx.Verbose >= 1, showStat: ctx.Stat)
                        : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1, showStat: ctx.Stat));
                break;
            default:
                throw new InvalidOperationException("unsupported gitwhy result");
        }
    }

    /// <summary>
    /// 读取 <c>--history [&lt;n&gt;]</c>。未出现返回 null；出现且无 n 或缺省空串 → 10。
    /// 下一独立 token 仅当匹配十进制数字时才当作 n。
    /// </summary>
    private static int? ReadHistory(ParseResult parseResult, GlobalOptions globals)
    {
        if (parseResult.GetResult(globals.History) is not OptionResult optionResult
            || optionResult.IdentifierTokenCount == 0)
        {
            return null;
        }

        string? raw = parseResult.GetValue(globals.History);
        if (string.IsNullOrEmpty(raw))
        {
            return GitLogParser.DefaultHistoryCount;
        }

        if (!GitLogParser.TryParseHistoryCount(raw, out int count))
        {
            throw GitwhyException.InvalidHistory(raw);
        }

        return count;
    }

    /// <summary>读取 <c>--lines START:END</c>。未出现返回 null；出现但格式非法则退出码 3。</summary>
    private static GitBlameParser.LineSpan? ReadLines(ParseResult parseResult, GlobalOptions globals)
    {
        if (parseResult.GetResult(globals.Lines) is not OptionResult optionResult
            || optionResult.IdentifierTokenCount == 0)
        {
            return null;
        }

        string? raw = parseResult.GetValue(globals.Lines);
        if (!GitBlameParser.TryParseLineSpan(raw, out GitBlameParser.LineSpan span))
        {
            throw GitwhyException.InvalidLines(raw ?? "");
        }

        return span;
    }

    /// <summary>读取 <c>--revision</c>。未出现返回 null；空字符串是非法修订。</summary>
    private static string? ReadRevision(ParseResult parseResult, GlobalOptions globals)
    {
        if (parseResult.GetResult(globals.Revision) is not OptionResult optionResult
            || optionResult.IdentifierTokenCount == 0)
        {
            return null;
        }

        string? raw = parseResult.GetValue(globals.Revision);
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw GitwhyException.InvalidRevision(raw ?? "");
        }

        return raw.Trim();
    }

    /// <summary>
    /// 把 <c>--history 2</c> 收成 <c>--history=2</c>；无数字 token 时写成 <c>--history=10</c>。
    /// 避免 ZeroOrOne 把路径吞成 n（设计文档 §2.1.2）。
    /// </summary>
    internal static string[] NormalizeHistoryArgs(string[] args)
    {
        var result = new List<string>(args.Length);
        bool passthrough = false;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (passthrough)
            {
                result.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                passthrough = true;
                result.Add(arg);
                continue;
            }

            if (arg is "--line" or "--lines" or "--revision" or "--compare" or "--completion")
            {
                result.Add(arg);
                if (i + 1 < args.Length && args[i + 1] != "--") result.Add(args[++i]);
                continue;
            }

            if (arg == "--history")
            {
                if (i + 1 < args.Length && GitLogParser.IsUnsignedIntegerToken(args[i + 1]))
                {
                    result.Add("--history=" + args[i + 1]);
                    i++;
                }
                else
                {
                    result.Add("--history=" + GitLogParser.DefaultHistoryCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                continue;
            }

            result.Add(arg);
        }

        return [.. result];
    }

    private static int Fail(RunContext ctx, GitwhyException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {DisplayText.Escape(e.Message)}");
        }

        return e.ExitCode;
    }
}
