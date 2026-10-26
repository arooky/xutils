using System.CommandLine;
using System.CommandLine.Parsing;

namespace Newerx;

/// <summary>
/// 命令运行骨架：读取两个文件或目录节点的 mtime、调用纯函数核心、双轨输出与异常映射（conventions §3）。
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
        Option<string?> toleranceOption,
        Option<bool> recursiveOption)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string? first = parseResult.GetValue(firstArgument);
            string? second = parseResult.GetValue(secondArgument);
            if (first is null || second is null)
            {
                throw NewerxException.Usage("expected exactly two paths");
            }

            string? toleranceText = parseResult.GetValue(toleranceOption);
            TimeSpan tolerance = toleranceText is null ? TimeSpan.Zero : DurationParser.Parse(toleranceText);
            bool recursive = parseResult.GetValue(recursiveOption);

            ValidatePathToken(first);
            ValidatePathToken(second);

            NewerReport report = recursive
                ? CompareTrees(first, second, tolerance)
                : CompareNodes(first, second, tolerance);
            WriteResult(ctx, report);
            return report.Newer == NewerSide.First ? ExitCodes.Ok : ExitCodes.ResultNo;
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

    /// <summary>缺省路径：只读两个节点自身。不进入树扫描。</summary>
    private static NewerReport CompareNodes(string first, string second, TimeSpan tolerance)
    {
        DateTime firstMtime = ReadMtimeUtc(first);
        DateTime secondMtime = ReadMtimeUtc(second);
        NewerSide newer = NewerCompare.Compare(firstMtime, secondMtime, tolerance);
        return new NewerReport(first, second, firstMtime, secondMtime, newer);
    }

    /// <summary>
    /// 先确认两侧都是非重解析点目录，再分别扫描。任一侧失败则整次比较失败，不宣布赢家。
    /// </summary>
    private static NewerReport CompareTrees(string first, string second, TimeSpan tolerance)
    {
        TreeMtime.EnsureRecursiveRoot(first);
        TreeMtime.EnsureRecursiveRoot(second);
        EffectiveMtime firstNode = TreeMtime.ReadEffective(first);
        EffectiveMtime secondNode = TreeMtime.ReadEffective(second);
        NewerSide newer = NewerCompare.Compare(firstNode.MtimeUtc, secondNode.MtimeUtc, tolerance);
        return new NewerReport(
            first,
            second,
            firstNode.MtimeUtc,
            secondNode.MtimeUtc,
            newer,
            firstNode.EvidencePath,
            secondNode.EvidencePath);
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

        // 普通文件与普通目录都读节点自身 LastWriteTimeUtc；重解析点仍拒绝（设计文档 §2.2）。
        bool isReparse = (attr & FileAttributes.ReparsePoint) != 0;
        if (isReparse)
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
