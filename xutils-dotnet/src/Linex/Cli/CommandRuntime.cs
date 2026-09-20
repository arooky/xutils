using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text;

namespace Linex;

/// <summary>
/// 命令运行骨架：读取输入、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。读文件是 I/O。
/// </summary>
internal static class CommandRuntime
{
    private static readonly EnumerationOptions WalkOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    /// <summary>执行一次统计并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(ParseResult parseResult, GlobalOptions globals, Argument<string[]> pathArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string[] paths = parseResult.GetValue(pathArgument) ?? [];
            HashSet<string>? extensions = ParseExtensions(parseResult.GetValue(globals.Extensions));
            int? longerThan = parseResult.GetValue(globals.LongerThan);
            bool histogram = parseResult.GetValue(globals.Histogram);
            if (histogram && longerThan is not null)
            {
                throw LinexException.Usage("cannot combine --histogram with --longer-than");
            }

            if (longerThan is int n && n < 0)
            {
                throw LinexException.InvalidLongerThan(n);
            }

            LineReport report = Collect(paths, extensions, longerThan, histogram);
            WriteResult(ctx, report);
            return report.Ok ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (LinexException e)
        {
            return Fail(ctx, e);
        }
    }

    private static HashSet<string>? ParseExtensions(string[]? tokens)
    {
        if (tokens is null || tokens.Length == 0)
        {
            return null;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in tokens)
        {
            foreach (string part in token.Split(',', StringSplitOptions.TrimEntries))
            {
                if (part.Length == 0)
                {
                    continue;
                }

                string ext = part.StartsWith('.') ? part[1..] : part;
                if (ext.Length == 0)
                {
                    throw LinexException.InvalidExtensions("extension is empty");
                }

                set.Add(ext);
            }
        }

        if (set.Count == 0)
        {
            throw LinexException.InvalidExtensions("extension list is empty");
        }

        return set;
    }

    private static LineReport Collect(string[] paths, HashSet<string>? extensions, int? longerThan, bool histogram)
    {
        string[] inputs = paths.Length == 0 ? ["."] : paths;
        var items = new List<FileStat>();
        var errors = new List<SkipError>();
        var seen = new HashSet<string>(PathComparer);
        List<LongLineHit>? hits = longerThan is null ? null : [];

        foreach (string raw in inputs)
        {
            if (raw is not null && raw != "-" && raw.StartsWith('-'))
            {
                throw LinexException.Usage($"unknown option '{raw}'");
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                throw LinexException.InvalidPath("path is empty");
            }

            if (raw == "-")
            {
                if (!seen.Add("-"))
                {
                    continue;
                }

                items.Add(CountStdin(longerThan, hits));
                continue;
            }

            AddPath(raw, extensions, items, errors, seen, topLevel: true, longerThan, hits);
        }

        return BuildReport(items, errors, longerThan, hits, histogram);
    }

    private static void AddPath(
        string raw,
        HashSet<string>? extensions,
        List<FileStat> items,
        List<SkipError> errors,
        HashSet<string> seen,
        bool topLevel,
        int? longerThan,
        List<LongLineHit>? hits)
    {
        FileAttributes attr;
        try
        {
            attr = File.GetAttributes(raw);
        }
        catch (LinexException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            if (topLevel) throw LinexException.InvalidPath($"invalid path: '{raw}'");
            errors.Add(new SkipError(raw, "invalid_path", $"invalid path: '{raw}'"));
            return;
        }
        catch (FileNotFoundException)
        {
            if (topLevel) throw LinexException.NotFound(raw);
            errors.Add(new SkipError(raw, "not_found", $"path does not exist: '{raw}'"));
            return;
        }
        catch (DirectoryNotFoundException)
        {
            if (topLevel) throw LinexException.NotFound(raw);
            errors.Add(new SkipError(raw, "not_found", $"path does not exist: '{raw}'"));
            return;
        }
        catch (UnauthorizedAccessException)
        {
            if (topLevel) throw LinexException.PermissionDenied(raw);
            errors.Add(new SkipError(raw, "permission_denied", $"permission denied: '{raw}'"));
            return;
        }
        catch (IOException)
        {
            if (topLevel) throw LinexException.PermissionDenied(raw);
            errors.Add(new SkipError(raw, "permission_denied", $"permission denied: '{raw}'"));
            return;
        }

        bool isDir = (attr & FileAttributes.Directory) != 0;
        bool isReparse = (attr & FileAttributes.ReparsePoint) != 0;
        if (isDir && isReparse)
        {
            if (topLevel) throw LinexException.NotAFile(raw);
            errors.Add(new SkipError(raw, "not_a_file", $"not a regular file: '{raw}'"));
            return;
        }

        if (isDir)
        {
            WalkDirectory(raw, extensions, items, errors, seen, longerThan, hits);
            return;
        }

        if (isReparse && topLevel)
        {
            throw LinexException.NotAFile(raw);
        }

        CountFile(raw, extensions, applyFilter: false, items, errors, seen, topLevel, longerThan, hits);
    }

    private static void WalkDirectory(
        string dir,
        HashSet<string>? extensions,
        List<FileStat> items,
        List<SkipError> errors,
        HashSet<string> seen,
        int? longerThan,
        List<LongLineHit>? hits)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*", WalkOptions);
        }
        catch (UnauthorizedAccessException)
        {
            throw LinexException.PermissionDenied(dir);
        }
        catch (IOException)
        {
            throw LinexException.PermissionDenied(dir);
        }

        List<string> list;
        try
        {
            list = files.ToList();
        }
        catch (UnauthorizedAccessException ex)
        {
            errors.Add(new SkipError(dir, "permission_denied", $"permission denied: '{ex.Message}'"));
            return;
        }
        catch (IOException ex)
        {
            errors.Add(new SkipError(dir, "permission_denied", $"permission denied: '{ex.Message}'"));
            return;
        }

        list.Sort(StringComparer.Ordinal);
        foreach (string file in list)
        {
            CountFile(file, extensions, applyFilter: true, items, errors, seen, topLevel: false, longerThan, hits);
        }
    }

    private static void CountFile(
        string path,
        HashSet<string>? extensions,
        bool applyFilter,
        List<FileStat> items,
        List<SkipError> errors,
        HashSet<string> seen,
        bool topLevel,
        int? longerThan,
        List<LongLineHit>? hits)
    {
        if (applyFilter && extensions is not null && !ExtensionMatches(path, extensions))
        {
            return;
        }

        string key;
        try
        {
            key = Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            key = path;
        }

        if (!seen.Add(key))
        {
            return;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (UnauthorizedAccessException)
        {
            if (topLevel) throw LinexException.PermissionDenied(path);
            errors.Add(new SkipError(path, "permission_denied", $"permission denied: '{path}'"));
            return;
        }
        catch (FileNotFoundException)
        {
            if (topLevel) throw LinexException.NotFound(path);
            errors.Add(new SkipError(path, "not_found", $"path does not exist: '{path}'"));
            return;
        }
        catch (DirectoryNotFoundException)
        {
            if (topLevel) throw LinexException.NotFound(path);
            errors.Add(new SkipError(path, "not_found", $"path does not exist: '{path}'"));
            return;
        }
        catch (IOException)
        {
            if (topLevel) throw LinexException.PermissionDenied(path);
            errors.Add(new SkipError(path, "permission_denied", $"permission denied: '{path}'"));
            return;
        }

        if (applyFilter && LineCounter.HasNulPrefix(bytes))
        {
            errors.Add(new SkipError(path, "binary_file", $"skipped binary file: '{path}'"));
            return;
        }

        try
        {
            LineStats stats = LineCounter.CountUtf8(bytes, path, longerThan, hits);
            items.Add(new FileStat(
                path, stats.Lines, stats.Empty, stats.Nonempty, stats.Longest,
                stats.Bucket0To40, stats.Bucket41To80, stats.Bucket81To120, stats.Bucket121Plus));
        }
        catch (LinexException e) when (e.Code == "invalid_encoding")
        {
            if (topLevel) throw;
            errors.Add(new SkipError(path, e.Code, e.Message));
        }
    }

    private static FileStat CountStdin(int? longerThan, List<LongLineHit>? hits)
    {
        string text = Console.In.ReadToEnd();
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        LineStats stats = LineCounter.CountUtf8(utf8, "-", longerThan, hits);
        return new FileStat(
            "-", stats.Lines, stats.Empty, stats.Nonempty, stats.Longest,
            stats.Bucket0To40, stats.Bucket41To80, stats.Bucket81To120, stats.Bucket121Plus);
    }

    private static bool ExtensionMatches(string path, HashSet<string> extensions)
    {
        string ext = Path.GetExtension(path);
        if (ext.Length > 0 && ext[0] == '.')
        {
            ext = ext[1..];
        }

        return ext.Length > 0 && extensions.Contains(ext);
    }

    private static LineReport BuildReport(
        List<FileStat> items,
        List<SkipError> errors,
        int? longerThan,
        List<LongLineHit>? hits,
        bool histogram)
    {
        items.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        if (hits is not null)
        {
            hits.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(a.Path, b.Path);
                return c != 0 ? c : a.Line.CompareTo(b.Line);
            });
        }

        int files = items.Count;
        int lines = 0, empty = 0, nonempty = 0, longest = 0;
        int b040 = 0, b4180 = 0, b81120 = 0, b121 = 0;
        string? longestPath = null;
        foreach (FileStat item in items)
        {
            lines += item.Lines;
            empty += item.Empty;
            nonempty += item.Nonempty;
            b040 += item.Bucket0To40;
            b4180 += item.Bucket41To80;
            b81120 += item.Bucket81To120;
            b121 += item.Bucket121Plus;
            if (item.Longest > longest)
            {
                longest = item.Longest;
                longestPath = item.Path;
            }
        }

        HistogramCounts? hist = histogram
            ? new HistogramCounts(b040, b4180, b81120, b121)
            : null;

        return new LineReport(
            files, lines, empty, nonempty, longest, longestPath,
            [.. items], [.. errors], longerThan, hits is null ? null : [.. hits], hist);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static void WriteResult(RunContext ctx, LineReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report));
            return;
        }

        if (report.LongerThan is not null)
        {
            Console.Write(ctx.Quiet ? report.ToLongerThanQuiet() : report.ToLongerThanHuman());
            return;
        }

        if (report.Histogram is not null)
        {
            Console.Write(ctx.Quiet
                ? report.ToHistogramQuiet() + "\n"
                : report.ToHistogramHuman(ctx.Color));
            return;
        }

        Console.Write(ctx.Quiet
            ? report.ToQuietLine() + "\n"
            : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
    }

    private static int Fail(RunContext ctx, LinexException e)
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
