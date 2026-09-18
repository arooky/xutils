using System.CommandLine;
using System.CommandLine.Parsing;

namespace Newerx;

/// <summary>
/// 命令运行骨架：读取两个文件的 mtime、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。读 mtime 是 I/O。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>执行一次比较并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> firstArgument,
        Argument<string> secondArgument,
        Option<string?> toleranceOption)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string? first = parseResult.GetValue(firstArgument);
            string? second = parseResult.GetValue(secondArgument);
            if (first is null || second is null)
            {
                throw NewerxException.Usage("expected exactly two file paths");
            }

            string? toleranceText = parseResult.GetValue(toleranceOption);
            TimeSpan tolerance = toleranceText is null ? TimeSpan.Zero : DurationParser.Parse(toleranceText);

            ValidatePathToken(first);
            ValidatePathToken(second);

            DateTime firstMtime = ReadMtimeUtc(first);
            DateTime secondMtime = ReadMtimeUtc(second);
            NewerSide newer = NewerCompare.Compare(firstMtime, secondMtime, tolerance);
            var report = new NewerReport(first, second, firstMtime, secondMtime, newer);
            WriteResult(ctx, report);
            return newer == NewerSide.First ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (NewerxException e)
        {
            return Fail(ctx, e);
        }
    }

    private static void ValidatePathToken(string raw)
    {
        if (raw is not null && raw != "-" && raw.StartsWith('-'))
        {
            throw NewerxException.Usage($"unknown option '{raw}'");
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw NewerxException.InvalidPath("path is empty");
        }
    }

    /// <summary>
    /// 先 GetAttributes 再 GetLastWriteTimeUtc。缺失文件上直接取 mtime 可能返回 1601 而不抛。
    /// </summary>
    private static DateTime ReadMtimeUtc(string path)
    {
        FileAttributes attr;
        try
        {
            attr = File.GetAttributes(path);
        }
        catch (ArgumentException)
        {
            throw NewerxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (NotSupportedException)
        {
            throw NewerxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (FileNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw NewerxException.PermissionDenied(path);
        }
        catch (IOException)
        {
            throw NewerxException.PermissionDenied(path);
        }

        bool isDir = (attr & FileAttributes.Directory) != 0;
        bool isReparse = (attr & FileAttributes.ReparsePoint) != 0;
        if (isDir || isReparse)
        {
            throw NewerxException.NotAFile(path);
        }

        try
        {
            DateTime mtime = File.GetLastWriteTimeUtc(path);
            return DateTime.SpecifyKind(mtime, DateTimeKind.Utc);
        }
        catch (UnauthorizedAccessException)
        {
            throw NewerxException.PermissionDenied(path);
        }
        catch (FileNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (IOException)
        {
            throw NewerxException.PermissionDenied(path);
        }
    }

    private static void WriteResult(RunContext ctx, NewerReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report));
            return;
        }

        Console.Write(ctx.Quiet
            ? report.ToQuietLine() + "\n"
            : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
    }

    private static int Fail(RunContext ctx, NewerxException e)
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
