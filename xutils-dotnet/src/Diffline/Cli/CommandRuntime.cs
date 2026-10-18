using System.CommandLine;
using System.CommandLine.Parsing;

namespace Diffline;

/// <summary>
/// 命令运行骨架：读取两个文件、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。读文件是 I/O。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>执行一次比较并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> leftArgument,
        Argument<string> rightArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string? left = parseResult.GetValue(leftArgument);
            string? right = parseResult.GetValue(rightArgument);
            if (left is null || right is null)
            {
                throw DifflineException.Usage("expected exactly two file paths");
            }

            ValidatePathToken(left);
            ValidatePathToken(right);

            string leftText = LineSplitter.DecodeUtf8(ReadFile(left), left);
            string rightText = LineSplitter.DecodeUtf8(ReadFile(right), right);
            string[] leftLines = LineSplitter.Split(leftText);
            string[] rightLines = LineSplitter.Split(rightText);
            if (ctx.IgnoreSpace)
            {
                leftLines = LineSplitter.TrimEnds(leftLines);
                rightLines = LineSplitter.TrimEnds(rightLines);
            }

            if (ctx.CollapseSpace)
            {
                leftLines = LineSplitter.CollapseSpace(leftLines);
                rightLines = LineSplitter.CollapseSpace(rightLines);
            }

            StringComparison comparison = ctx.IgnoreCase
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            LineDiff diff = LineDiffer.Compare(leftLines, rightLines, comparison);
            var report = new DiffReport(
                left, right, diff.Identical, diff.Added, diff.Deleted, diff.Changed, diff.FirstLine, diff.Hunks);
            WriteResult(ctx, report);
            return report.Identical ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (DifflineException e)
        {
            return Fail(ctx, e);
        }
    }

    private static void ValidatePathToken(string raw)
    {
        if (raw is not null && raw != "-" && raw.StartsWith('-'))
        {
            throw DifflineException.Usage($"unknown option '{raw}'");
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw DifflineException.InvalidPath("path is empty");
        }
    }

    private static byte[] ReadFile(string path)
    {
        FileAttributes attr;
        try
        {
            attr = File.GetAttributes(path);
        }
        catch (ArgumentException)
        {
            throw DifflineException.InvalidPath($"invalid path: '{path}'");
        }
        catch (NotSupportedException)
        {
            throw DifflineException.InvalidPath($"invalid path: '{path}'");
        }
        catch (PathTooLongException)
        {
            throw MapPathTooLong(path);
        }
        catch (FileNotFoundException)
        {
            throw DifflineException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw DifflineException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw DifflineException.PermissionDenied(path);
        }
        catch (IOException ex) when (IsPathSyntaxIo(ex))
        {
            throw DifflineException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException)
        {
            throw DifflineException.PermissionDenied(path);
        }

        bool isDir = (attr & FileAttributes.Directory) != 0;
        bool isReparse = (attr & FileAttributes.ReparsePoint) != 0;
        if (isDir || isReparse)
        {
            throw DifflineException.NotAFile(path);
        }

        try
        {
            return File.ReadAllBytes(path);
        }
        catch (ArgumentException)
        {
            throw DifflineException.InvalidPath($"invalid path: '{path}'");
        }
        catch (NotSupportedException)
        {
            throw DifflineException.InvalidPath($"invalid path: '{path}'");
        }
        catch (PathTooLongException)
        {
            throw MapPathTooLong(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw DifflineException.PermissionDenied(path);
        }
        catch (FileNotFoundException)
        {
            throw DifflineException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw DifflineException.NotFound(path);
        }
        catch (IOException ex) when (IsPathSyntaxIo(ex))
        {
            throw DifflineException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException)
        {
            throw DifflineException.PermissionDenied(path);
        }
    }

    /// <summary>
    /// Windows 上超长组件是拒绝的路径语法（退出码 3）。
    /// 非 Windows 上 <see cref="PathTooLongException"/> 来自 ENAMETOOLONG：
    /// 超长文件名或超过 PATH_MAX 的路径按不存在处理（退出码 4）。
    /// </summary>
    private static DifflineException MapPathTooLong(string path)
        => OperatingSystem.IsWindows()
            ? DifflineException.InvalidPath($"invalid path: '{path}'")
            : DifflineException.NotFound(path);

    /// <summary>
    /// 路径语法错误，不是共享冲突或拒绝访问。
    /// 87 是 Windows 对 <c>NUL</c> / <c>CON</c> 一类设备名的 <c>ERROR_INVALID_PARAMETER</c>；
    /// 123 / 161 / 206 是非法名字、坏路径和超长。32（共享冲突）留在权限不足。
    /// </summary>
    private static bool IsPathSyntaxIo(IOException ex)
    {
        int win32 = ex.HResult & 0xFFFF;
        return win32 is 87 or 123 or 161 or 206;
    }

    private static void WriteResult(RunContext ctx, DiffReport report)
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

    private static int Fail(RunContext ctx, DifflineException e)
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
