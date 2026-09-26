using System.CommandLine;
using System.CommandLine.Parsing;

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
        Argument<string> pathArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string? raw = parseResult.GetValue(pathArgument);
            if (raw is null)
            {
                throw GitwhyException.Usage("expected exactly one path");
            }

            // `--` 之后的 token 已是路径。没有 DoubleDash 时仍拒绝，避免把未知选项当成路径。
            if (raw != "-" && raw.StartsWith('-') && !IsArgumentAfterDoubleDash(parseResult, raw))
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
            if (line is not null && follow)
            {
                throw GitwhyException.Usage("--line cannot be combined with --follow");
            }

            int? history = ReadHistory(parseResult, globals);

            string full = ResolveFullPath(raw);
            if (line is not null && Directory.Exists(full))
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
            WhyReport report;
            if (history is int historyCount)
            {
                string logText = line is int historyLine
                    ? GitProcess.LogLineHistory(identity.TopLevel, pathspec, historyLine, historyCount)
                    : GitProcess.Log(identity.TopLevel, pathspec, follow, historyCount);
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
                    parsedAll);
            }
            else if (line is int lineNumber)
            {
                string blameText = GitProcess.Blame(identity.TopLevel, pathspec, lineNumber);
                ParsedChange? blamed = GitBlameParser.Parse(blameText);
                if (blamed is null || GitBlameParser.IsUncommitted(blamed.Sha))
                {
                    throw GitwhyException.NoHistory(raw);
                }

                report = GitLogParser.ToReport(raw, identity.TopLevel, blamed, follow: false, line: lineNumber);
            }
            else
            {
                string logText = GitProcess.Log(identity.TopLevel, pathspec, follow);
                ParsedChange? parsed = GitLogParser.Parse(logText);
                if (parsed is null)
                {
                    throw GitwhyException.NoHistory(raw);
                }

                report = GitLogParser.ToReport(raw, identity.TopLevel, parsed, follow);
            }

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

    /// <summary>相对工作树根的 git pathspec（一律 /）。</summary>
    private static string ToPathspec(string topLevel, string fullPath)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(topLevel, fullPath);
        }
        catch (ArgumentException)
        {
            return fullPath.Replace('\\', '/');
        }

        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            return ".";
        }

        return relative.Replace('\\', '/');
    }

    private static void WriteResult(RunContext ctx, WhyReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report));
            return;
        }

        Console.Write(ctx.Quiet
            ? report.ToQuietText()
            : report.History is not null
                ? report.ToHistoryText(ctx.Color, verbose: ctx.Verbose >= 1, showStat: ctx.Stat)
                : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1, showStat: ctx.Stat));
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
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }

        return e.ExitCode;
    }
}
