using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32.SafeHandles;
using XUtils.Cli;

namespace Linex;

/// <summary>
/// 命令运行骨架：读取输入、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。读文件是 I/O。
/// </summary>
internal static partial class CommandRuntime
{
    /// <summary>执行一次统计并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(ParseResult parseResult, GlobalOptions globals, Argument<string[]> pathArgument, string[] literalPaths)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            if (DocumentationMode.TryExecute(parseResult, globals, pathArgument, literalPaths) is int doc) return doc;
            string[] paths = parseResult.GetValue(pathArgument) ?? [];
            bool listed = DocumentationMode.Specified(parseResult, globals.Files0From);
            if (listed && (paths.Length != 0 || literalPaths.Length != 0
                || parseResult.GetResult(globals.Files0From) is not OptionResult { IdentifierTokenCount: 1 }))
                throw LinexException.Usage("--files0-from 只能指定一次，不能与位置路径或文本输入 - 混用。");
            HashSet<string>? extensions = ParseExtensions(parseResult.GetValue(globals.Extensions));
            int? longerThan = parseResult.GetValue(globals.LongerThan);
            bool histogram = parseResult.GetValue(globals.Histogram);
            bool textMetrics = parseResult.GetValue(globals.TextMetrics);
            if (textMetrics && (histogram || longerThan is not null))
            {
                throw LinexException.Usage("cannot combine --text-metrics with --histogram or --longer-than");
            }

            if (histogram && longerThan is not null)
            {
                throw LinexException.Usage("cannot combine --histogram with --longer-than");
            }

            if (longerThan is int n && n < 0)
            {
                throw LinexException.InvalidLongerThan(n);
            }

            IEnumerable<string>? list = listed ? ReadList(parseResult.GetValue(globals.Files0From)) : null;
            LineReport report = Collect(paths, extensions, longerThan, histogram, textMetrics, literalPaths, list);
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

    private static LineReport Collect(
        string[] paths,
        HashSet<string>? extensions,
        int? longerThan,
        bool histogram,
        bool textMetrics,
        string[] literalPaths, IEnumerable<string>? list)
    {
        var items = new List<FileStat>();
        var errors = new List<SkipError>();
        using var batch = new FileBatch();
        List<LongLineHit>? hits = longerThan is null ? null : [];

        if (list is not null)
        {
            // 空清单也走此分支，不回落到扫描当前目录。连字符等名称在清单中均为字面路径。
            foreach (string path in list)
                AddPath(path, extensions, items, errors, batch, topLevel: true, longerThan, hits, textMetrics);
        }
        else
        {
            if (paths.Length == 0 && literalPaths.Length == 0) Visit(".", literal: false);
            foreach (string path in paths) Visit(path, literal: false);
            foreach (string path in literalPaths) Visit(path, literal: true);
        }
        return BuildReport(items, errors, longerThan, hits, histogram, textMetrics);

        void Visit(string raw, bool literal)
        {
            if (!literal && raw is not null && raw != "-" && raw.StartsWith('-'))
            {
                throw LinexException.Usage($"unknown option '{raw}'");
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                throw LinexException.InvalidPath("path is empty");
            }

            if (raw == "-")
            {
                if (batch.Seen.Add("-")) items.Add(CountStdin(longerThan, hits, textMetrics));
                return;
            }

            AddPath(raw, extensions, items, errors, batch, topLevel: true, longerThan, hits, textMetrics);
        }
    }

    private static void AddPath(
        string raw,
        HashSet<string>? extensions,
        List<FileStat> items,
        List<SkipError> errors,
        FileBatch batch,
        bool topLevel,
        int? longerThan,
        List<LongLineHit>? hits,
        bool textMetrics)
    {
        FileAttributes attr;
        string lookup;
        try
        {
            lookup = ResolveParentPrefix(raw);
            attr = File.GetAttributes(lookup);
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
            WalkDirectory(raw, lookup, extensions, items, errors, batch, longerThan, hits, textMetrics);
            return;
        }

        if (isReparse && topLevel)
        {
            throw LinexException.NotAFile(raw);
        }

        // GetAttributes 对 Unix FIFO 返回 Normal，不能据此打开。显式非普通文件在读取前拒绝。
        if (!AcceptRegularFile(raw, topLevel, errors))
        {
            return;
        }

        CountFile(raw, lookup, items, errors, batch, topLevel, longerThan, hits, textMetrics);
    }

    /// <summary>
    /// 递归收集普通文件。每个目录项先看属性：重解析点不进入、不当文本、不记入 errors，
    /// 因此 junction / 目录符号链接不会成环，也不会把目标树算进来。
    /// Unix 上 FIFO 等非普通文件的属性同样是 Normal，读取前再探测；非普通项静默跳过。
    /// 实际读取使用核定后的文件句柄；祖先目录句柄在深度栈中保持。
    /// </summary>
    private static void WalkDirectory(
        string dir,
        string lookup,
        HashSet<string>? extensions,
        List<FileStat> items,
        List<SkipError> errors,
        FileBatch batch,
        int? longerThan,
        List<LongLineHit>? hits,
        bool textMetrics)
    {
        var stack = new Stack<(DirectoryPin Pin, int Start)>();
        var entries = batch.Entries;
        var fileErrors = new List<SkipError>();

        static string Display(string parent, string entry) =>
            Path.Join(parent.AsSpan(), Path.GetFileName(entry.AsSpan()));

        void Prepare(string nativePath, string displayPath, bool root)
        {
            // 前半段保留祖先尚未访问的子目录。本层先完整枚举，枚举失败时整段丢弃。
            int start = entries.Count;
            DirectoryPin? pin = null;
            try
            {
                pin = new DirectoryPin(nativePath, displayPath);
                bool ordered = true;
                IEnumerable<string?> names = OperatingSystem.IsLinux()
                    ? LinuxDirectory.Enumerate(pin.NativePath, includeDirectory: true)
                    : Directory.EnumerateFileSystemEntries(pin.NativePath);
                foreach (string? entry in names)
                {
                    if (entry is null)
                    {
                        errors.Add(new SkipError(displayPath, "invalid_encoding",
                            $"目录 '{displayPath}' 中有非 UTF-8 名称，已跳过该项。"));
                        continue;
                    }
                    if (ordered && entries.Count > start && string.CompareOrdinal(entries[^1], entry) > 0)
                        ordered = false;
                    entries.Add(entry);
                }
                if (!ordered) entries.Sort(start, entries.Count - start, StringComparer.Ordinal);

                // 升序处理文件，原地留下子目录。之后从尾部取出，保持原来的降序深度优先遍历。
                int next = start;
                for (int i = start; i < entries.Count; i++)
                {
                    string entry = entries[i];
                    entries[i] = string.Empty;
                    FileAttributes attr;
                    try { attr = File.GetAttributes(entry); }
                    catch (Exception error) when (error is UnauthorizedAccessException or IOException)
                    {
                        string path = Display(displayPath, entry);
                        errors.Add(error is FileNotFoundException or DirectoryNotFoundException
                            ? new SkipError(path, "not_found", $"path does not exist: '{path}'")
                            : new SkipError(path, "permission_denied", $"permission denied: '{path}'"));
                        continue;
                    }
                    if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attr & FileAttributes.Directory) != 0) entries[next++] = entry;
                    else
                    {
                        if (extensions is not null && !ExtensionMatches(entry, extensions)) continue;
                        string display = Display(displayPath, entry);
                        string lookupPath = lookup == dir ? display : string.Concat(lookup, display.AsSpan(dir.Length));
                        CountFile(display, lookupPath, items, fileErrors, batch,
                            topLevel: false, longerThan, hits, textMetrics, resourcePath: entry);
                    }
                }
                if (next > start)
                {
                    entries.RemoveRange(next, entries.Count - next);
                    stack.Push((pin, start));
                    pin = null; // 祖先句柄交给深度栈，直至本层最后一个子目录返回。
                }
            }
            catch (LinexException error) when (error.Code == "not_a_file")
            { if (root) throw; }
            catch (FileNotFoundException)
            {
                if (root) throw LinexException.NotFound(displayPath);
                errors.Add(new SkipError(displayPath, "not_found", $"path does not exist: '{displayPath}'"));
            }
            catch (DirectoryNotFoundException)
            {
                if (root) throw LinexException.NotFound(displayPath);
                errors.Add(new SkipError(displayPath, "not_found", $"path does not exist: '{displayPath}'"));
            }
            catch (UnauthorizedAccessException)
            {
                if (root) throw LinexException.PermissionDenied(displayPath);
                errors.Add(new SkipError(displayPath, "permission_denied", $"permission denied: '{displayPath}'"));
            }
            catch (IOException)
            {
                if (root) throw LinexException.PermissionDenied(displayPath);
                errors.Add(new SkipError(displayPath, "permission_denied", $"permission denied: '{displayPath}'"));
            }
            finally
            {
                if (pin is not null)
                {
                    pin.Dispose();
                    entries.RemoveRange(start, entries.Count - start);
                }
            }
        }
        try
        {
            Prepare(dir, dir, root: true);
            while (stack.TryPeek(out var frame))
            {
                if (entries.Count == frame.Start) { stack.Pop().Pin.Dispose(); continue; }
                string child = entries[^1];
                entries.RemoveAt(entries.Count - 1);
                Prepare(child, Display(frame.Pin.DisplayPath, child), root: false);
            }
            // 仍先报遍历错误，再按原Ordinal文件顺序报告读取错误；核心最终统一排序items/hits。
            SortIfNeeded(fileErrors, static (a, b) => string.CompareOrdinal(a.Path, b.Path));
            errors.AddRange(fileErrors);
        }
        finally { while (stack.TryPop(out var frame)) frame.Pin.Dispose(); }
    }

    private static void CountFile(
        string path,
        string lookup,
        List<FileStat> items,
        List<SkipError> errors,
        FileBatch batch,
        bool topLevel,
        int? longerThan,
        List<LongLineHit>? hits,
        bool textMetrics,
        string? resourcePath = null)
    {
        string key;
        try
        {
            key = Path.GetFullPath(lookup);
        }
        catch (ArgumentException)
        {
            key = path;
        }

        if (!batch.Seen.Add(key))
        {
            return;
        }

        try
        {
            using Stream input = OpenRegularInput(resourcePath ?? path, path, followLinks: false, bufferSize: 1);
            if (CountStream(input, path, !topLevel, longerThan, hits, textMetrics, batch.Buffer) is not Utf8Count counted)
            {
                errors.Add(new SkipError(path, "binary_file", $"skipped binary file: '{path}'"));
                return;
            }
            items.Add(ToFileStat(path, counted));
        }
        catch (LinexException e) when (e.Code == "invalid_encoding")
        {
            if (topLevel) throw;
            errors.Add(new SkipError(path, e.Code, e.Message));
        }
        catch (LinexException error) when (error.Code == "not_a_file")
        {
            if (topLevel) throw;
            return;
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
    }

    private static FileStat CountStdin(int? longerThan, List<LongLineHit>? hits, bool textMetrics)
        => ReadInput(input => ToFileStat("-",
            CountStream(input, "-", checkBinary: false, longerThan, hits, textMetrics)!.Value));

    private static FileStat ToFileStat(string path, Utf8Count counted)
    {
        LineStats stats = counted.Stats;
        return new FileStat(
            path, stats.Lines, stats.Empty, stats.Nonempty, stats.Longest,
            stats.Bucket0To40, stats.Bucket41To80, stats.Bucket81To120, stats.Bucket121Plus,
            counted.Metrics, stats.LongestLine);
    }

    /// <summary>启动时的标准输入。测试在 <see cref="Console.SetIn"/> 之前触发捕获，以便和注入的 reader 区分。</summary>
    private static readonly TextReader InitialIn = Console.In;

    /// <summary>供测试在替换 <see cref="Console.In"/> 之前调用，固定 <see cref="InitialIn"/>。</summary>
    internal static void PrepareStdinCapture() => _ = InitialIn;

    private static bool ExtensionMatches(string path, HashSet<string> extensions)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());
        if (ext.Length > 0 && ext[0] == '.')
        {
            ext = ext[1..];
        }

        return ext.Length > 0 && extensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ext);
    }

    // 单层目录的明细和命中通常已有序。多路径或多层目录出现逆序时仍需全局排序。
    private static void SortIfNeeded<T>(List<T> values, Comparison<T> compare)
    {
        for (int i = 1; i < values.Count; i++)
        {
            if (compare(values[i - 1], values[i]) <= 0) continue;
            values.Sort(compare);
            return;
        }
    }

    /// <summary>
    /// 把已计入的 <see cref="FileStat"/> 收成一份 <see cref="LineReport"/>。
    /// 汇总行数与四桶用 64 位累加，避免多个未超过 <see cref="int.MaxValue"/> 的文件合计回绕；
    /// 报告接管已收集的列表，调用方不再写入。单文件计数、最长行、行号与文件数仍是 32 位。
    /// </summary>
    internal static LineReport BuildReport(
        List<FileStat> items,
        List<SkipError> errors,
        int? longerThan,
        List<LongLineHit>? hits,
        bool histogram,
        bool textMetrics = false)
    {
        SortIfNeeded(items, static (a, b) => string.CompareOrdinal(a.Path, b.Path));
        if (hits is not null)
        {
            SortIfNeeded(hits, static (a, b) =>
            {
                int c = string.CompareOrdinal(a.Path, b.Path);
                return c != 0 ? c : a.Line.CompareTo(b.Line);
            });
        }

        int files = items.Count;
        long lines = 0, empty = 0, nonempty = 0;
        int longest = 0;
        long b040 = 0, b4180 = 0, b81120 = 0, b121 = 0;
        string? longestPath = null;
        FileStat? located = null;
        foreach (FileStat item in items)
        {
            lines += item.Lines;
            empty += item.Empty;
            nonempty += item.Nonempty;
            b040 += item.Bucket0To40;
            b4180 += item.Bucket41To80;
            b81120 += item.Bucket81To120;
            b121 += item.Bucket121Plus;
            if (longestPath is null || item.Longest > longest)
            {
                longest = item.Longest;
                longestPath = item.Path;
            }
            // 旧 longest_path 在长度为零时仍选排序首项。定位实际行则要跳过零行文件。
            if (item.LongestLine is not null && (located is null || item.Longest > located.Longest))
            {
                located = item;
            }
        }

        HistogramCounts? hist = histogram
            ? new HistogramCounts(b040, b4180, b81120, b121)
            : null;
        TextMetrics? metrics = textMetrics ? SumMetrics(items) : null;

        LongLineHit? longestAt = located is { LongestLine: int line }
            ? new LongLineHit(located.Path, line, located.Longest)
            : null;
        return new LineReport(
            files, lines, empty, nonempty, longest, longestPath,
            items, errors, longerThan, hits, hist, metrics, longestAt);
    }

    /// <summary>
    /// 三个量度按 checked Int64 相加。溢出是输入无效，不回绕，也不交出一份部分报告。
    /// </summary>
    private static TextMetrics SumMetrics(List<FileStat> items)
    {
        long bytes = 0;
        long scalars = 0;
        long words = 0;
        foreach (FileStat item in items)
        {
            TextMetrics metrics = item.Metrics
                ?? throw new InvalidOperationException("启用 --text-metrics 时缺少逐文件量度");
            try
            {
                checked
                {
                    bytes += metrics.Bytes;
                    scalars += metrics.Scalars;
                    words += metrics.Words;
                }
            }
            catch (OverflowException)
            {
                throw LinexException.MetricsOverflow();
            }
        }

        return new TextMetrics(bytes, scalars, words);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static void WriteResult(RunContext ctx, LineReport report)
    {
        if (ctx.Json)
        {
            JsonOut.WriteEnvelope(report, Console.Out);
            return;
        }

        foreach (SkipError error in report.Errors)
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {error.Message}");
        if (report.Errors.Count > 0)
            Console.Error.WriteLine("部分文件未统计；请检查路径、UTF8编码或读取权限后重试。");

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
            Console.Error.WriteLine(e.Code switch
            {
                "usage" => "用 linex --help 查看输入路径和选项组合。",
                "invalid_encoding" => "请将文本保存为UTF8后重试。",
                "invalid_longer_than" => "--longer-than需要非负整数，例如 linex --longer-than 80 notes.txt。",
                "invalid_extensions" => "扩展名用逗号分隔，例如 --extensions cs,md；仅筛选目录。",
                "not_a_file" => "请指定普通文件或目录；链接和管道不会作为文本读取。",
                "invalid_path" => "请检查路径；特殊文件名可放在 -- 后，或写成 ./名称。",
                "not_found" => "请确认文件或目录存在；- 用于读取标准输入。",
                "permission_denied" => "请检查读取权限，关闭占用该输入的程序后重试。",
                "metrics_overflow" => "统计量超过可表示范围，请分批统计输入。",
                _ => "用 linex --help 查看统计用法。",
            });
        }

        return e.ExitCode;
    }

    /// <summary>
    /// 读取前确认路径是普通文件。显式非普通文件抛 <see cref="LinexException.NotAFile"/>；
    /// 目录项里的非普通文件返回 false，不写 errors。探测期间的消失与权限错误沿用现有分类。
    /// 调用方须已排除重解析点，因此符号链接仍不跟随打开。
    /// </summary>
    private static bool AcceptRegularFile(string path, bool topLevel, List<SkipError> errors)
    {
        bool regular;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                regular = IsWindowsRegularFile(path);
            }
            else
            {
                regular = IsUnixRegularFile(path);
            }
        }
        catch (LinexException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            if (topLevel) throw LinexException.InvalidPath($"invalid path: '{path}'");
            errors.Add(new SkipError(path, "invalid_path", $"invalid path: '{path}'"));
            return false;
        }
        catch (FileNotFoundException)
        {
            if (topLevel) throw LinexException.NotFound(path);
            errors.Add(new SkipError(path, "not_found", $"path does not exist: '{path}'"));
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            if (topLevel) throw LinexException.NotFound(path);
            errors.Add(new SkipError(path, "not_found", $"path does not exist: '{path}'"));
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            if (topLevel) throw LinexException.PermissionDenied(path);
            errors.Add(new SkipError(path, "permission_denied", $"permission denied: '{path}'"));
            return false;
        }
        catch (IOException)
        {
            if (topLevel) throw LinexException.PermissionDenied(path);
            errors.Add(new SkipError(path, "permission_denied", $"permission denied: '{path}'"));
            return false;
        }

        if (regular)
        {
            return true;
        }

        if (topLevel)
        {
            throw LinexException.NotAFile(path);
        }

        return false;
    }

    /// <summary>
    /// CreateFileW 只请求 FILE_READ_ATTRIBUTES。命名管道、NUL/CON 等由 GetFileType 拒绝。
    /// 确认之后才打开文本流。目录遍历不走这里。
    /// </summary>
    private static bool IsWindowsRegularFile(string path)
    {
        using SafeFileHandle handle = OpenWindowsAttributes(path);
        uint kind = GetFileType(handle) & ~FileTypeRemote;
        if (kind != FileTypeDisk)
        {
            return false;
        }

        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
        {
            throw Win32ToIoException(Marshal.GetLastPInvokeError());
        }

        uint attributes = info.FileAttributes;
        return (attributes & FileAttributeDirectory) == 0 && (attributes & FileAttributeDevice) == 0;
    }

    private static SafeFileHandle OpenWindowsAttributes(string path)
    {
        string full = Path.GetFullPath(path);
        if (TryCreateAttributesHandle(full, out SafeFileHandle? handle, out int error))
        {
            return handle!;
        }

        string extended = ToExtendedWin32Path(full);
        if (!string.Equals(extended, full, StringComparison.Ordinal)
            && TryCreateAttributesHandle(extended, out handle, out error))
        {
            return handle!;
        }

        // 路径已经是命名管道，但实例被占满。这不是权限不足。
        if (error == ErrorPipeBusy)
        {
            throw LinexException.NotAFile(path);
        }

        throw Win32ToIoException(error);
    }

    private static bool TryCreateAttributesHandle(string path, out SafeFileHandle? handle, out int error)
    {
        SafeFileHandle opened = CreateFileW(
            path,
            FileReadAttributes,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);
        if (!opened.IsInvalid)
        {
            handle = opened;
            error = 0;
            return true;
        }

        error = Marshal.GetLastPInvokeError();
        opened.Dispose();
        handle = null;
        return false;
    }

    private static string ToExtendedWin32Path(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            return path;
        }

        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return full;
        }

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + full[2..];
        }

        return @"\\?\" + full;
    }

    private static Exception Win32ToIoException(int error) => error switch
    {
        ErrorFileNotFound => new FileNotFoundException(),
        ErrorPathNotFound => new DirectoryNotFoundException(),
        ErrorAccessDenied => new UnauthorizedAccessException(),
        ErrorInvalidName or ErrorBadPathName or ErrorFilenameExcedRange => new ArgumentException("invalid path"),
        _ => new IOException($"file type probe failed: {error}"),
    };

    private static bool IsUnixRegularFile(string path)
    {
        // Linux：跟随链接的一次 stat/statx。调用方已排除重解析点，文件符号链接不会走到这里。
        // FIFO 与字符设备都落到非普通类型，不必打开。
        if (OperatingSystem.IsLinux())
        {
            return UnixFileTypeOrThrow(path, follow: true) == UnixRegular;
        }

        uint direct = UnixFileTypeOrThrow(path, follow: false);
        if (direct == UnixRegular)
        {
            return true;
        }

        if (direct != UnixSymlink)
        {
            return false;
        }

        return UnixFileTypeOrThrow(path, follow: true) == UnixRegular;
    }

    private static uint UnixFileTypeOrThrow(string path, bool follow)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (TryStatx(path, follow, out uint type, out int errno))
                {
                    return type;
                }

                if (errno != UnixEnosys)
                {
                    throw ErrnoToIoException(errno);
                }
            }
            catch (EntryPointNotFoundException)
            {
                // 旧 libc 没有 statx，改用 stat / lstat。
            }
            catch (DllNotFoundException ex)
            {
                throw new IOException("file type probe failed", ex);
            }
        }

        return StatFileTypeOrThrow(path, follow);
    }

    /// <summary>
    /// Linux statx 的 stx_mode 在 UAPI 偏移 28（各架构相同）。只读这一字段，缓冲区留足内核写入。
    /// </summary>
    private static bool TryStatx(string path, bool follow, out uint type, out int errno)
    {
        type = 0;
        errno = 0;
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            int flags = follow ? 0 : AtSymlinkNofollow;
            int rc = Statx(AtFdcwd, path, flags, StatxType, buffer);
            if (rc != 0)
            {
                errno = Marshal.GetLastPInvokeError();
                return false;
            }

            uint mask = unchecked((uint)Marshal.ReadInt32(buffer, 0));
            if ((mask & StatxType) == 0)
            {
                errno = UnixEnosys;
                return false;
            }

            uint mode = unchecked((ushort)Marshal.ReadInt16(buffer, 28));
            type = mode & UnixTypeMask;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static uint StatFileTypeOrThrow(string path, bool follow)
    {
        (int offset, int width) = UnixModeField();
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            int rc = follow ? Stat(path, buffer) : LStat(path, buffer);
            if (rc != 0)
            {
                throw ErrnoToIoException(Marshal.GetLastPInvokeError());
            }

            uint mode = width == 2
                ? unchecked((ushort)Marshal.ReadInt16(buffer, offset))
                : unchecked((uint)Marshal.ReadInt32(buffer, offset));
            return mode & UnixTypeMask;
        }
        catch (DllNotFoundException ex)
        {
            throw new IOException("file type probe failed", ex);
        }
        catch (EntryPointNotFoundException ex)
        {
            throw new IOException("file type probe failed", ex);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// macOS st_mode 在偏移 4（uint16）。Linux arm/arm64 的 glibc stat 中 st_mode 在偏移 16；x86/x64 在偏移 24。
    /// statx 成功时不会走到这里。
    /// </summary>
    private static (int Offset, int Width) UnixModeField()
    {
        if (OperatingSystem.IsMacOS())
        {
            return (4, 2);
        }

        return RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64
            ? (16, 4)
            : (24, 4);
    }

    private static Exception ErrnoToIoException(int errno)
    {
        // ENOENT / ENOTDIR、EPERM / EACCES、EINVAL 在 Linux 与 macOS 上数值相同。
        if (errno is 2 or 20)
        {
            return new FileNotFoundException();
        }

        if (errno is 1 or 13)
        {
            return new UnauthorizedAccessException();
        }

        if (errno == 22 || (OperatingSystem.IsLinux() && errno == 36) || (OperatingSystem.IsMacOS() && errno == 63))
        {
            return new ArgumentException("invalid path");
        }

        return new IOException($"file type probe failed: {errno}");
    }

    private const int StatBufferBytes = 1024;
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileTypeDisk = 0x0001;
    private const uint FileTypeRemote = 0x8000;
    private const int AtFdcwd = -100;
    private const int AtSymlinkNofollow = 0x100;
    private const uint StatxType = 0x1;
    private const int UnixEnosys = 38;
    private const uint UnixTypeMask = 0xF000;
    private const uint UnixRegular = 0x8000;
    private const uint UnixSymlink = 0xA000;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeDevice = 0x40;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorPipeBusy = 231;
    private const int ErrorInvalidName = 123;
    private const int ErrorBadPathName = 161;
    private const int ErrorFilenameExcedRange = 206;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileType", SetLastError = true)]
    private static partial uint GetFileType(SafeFileHandle file);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    /// <summary>BY_HANDLE_FILE_INFORMATION。只读取 FileAttributes，其余字段占位以保持布局。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int dirFd, string path, int flags, uint mask, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "stat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Stat(string path, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "lstat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LStat(string path, IntPtr buffer);
    [LibraryImport("kernel32.dll", EntryPoint = "GetStdHandle", SetLastError = true)]
    private static partial nint GetInputStandardHandle(int standardHandle);

}
