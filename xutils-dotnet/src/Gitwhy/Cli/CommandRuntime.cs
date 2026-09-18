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

            if (raw != "-" && raw.StartsWith('-'))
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
            if (line is int lineNumber)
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
            : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1, showStat: ctx.Stat));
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
