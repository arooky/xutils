using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using XUtils.Cli;

namespace Jsoncheck;

/// <summary>
/// 命令运行骨架：读取输入、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。
/// </summary>
/// <summary>在任何测试替换 <see cref="Console.In"/> 之前记住进程最初的标准输入。</summary>
internal static class StdinCapture
{
    internal static TextReader Initial { get; private set; } = TextReader.Null;

    [ModuleInitializer]
    internal static void Capture() => Initial = Console.In;
}

internal static partial class CommandRuntime
{
    /// <summary>执行一次或多次校验并写出人类轨或 envelope/JSONL；返回进程退出码。</summary>
    internal static int Execute(ParseResult parseResult, GlobalOptions globals, Argument<string[]> fileArgument, string[] literalFiles)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            int? documentation = DocumentationMode.TryExecute(parseResult, globals, fileArgument, literalFiles);
            if (documentation is not null) return documentation.Value;
            string[] parsedFiles = parseResult.GetValue(fileArgument) ?? [];
            foreach (string file in parsedFiles)
                if (file != "-" && file.StartsWith('-'))
                    throw JsoncheckException.Usage($"unknown option '{file}'");
            string[] files = [.. parsedFiles, .. literalFiles];
            if (QualityRequested(parseResult, globals))
                return SummarizeQuality(ctx, parseResult, globals, files);
            if (BaselineCommand.Requested(parseResult, globals))
                return CompareBatch(ctx, BaselineCommand.Read(parseResult, globals, files));
            if (DiffCommand.Requested(parseResult, globals))
            {
                var (pointer, tokens) = DiffCommand.ReadOptions(parseResult, globals, parsedFiles, files);
                using var before = StructureDiff.Parse(WithInput(files[1], stream => ReadDocument(stream, "原文件")), "原文件");
                using var after = StructureDiff.Parse(WithInput(files[2], stream => ReadDocument(stream, "新文件")), "新文件");
                DiffResult result = StructureDiff.Compare(before.RootElement, after.RootElement, pointer, tokens);
                if (ctx.Json) WriteStdoutLine(JsonOut.Diff(result));
                else WriteStdout(result.Format(ctx.Quiet));
                return result.Equal ? ExitCodes.Ok : ExitCodes.ResultNo;
            }
            ctx = ctx with { InputFormat = RunContext.ReadInputFormat(parseResult, globals.InputFormat) };
            ctx = ctx with { Assertions = ctx.ReadAssertions(parseResult, globals.Assertions) };
            if (files.Length == 0)
            {
                files = ["-"];
            }

            if (ContainsStdinMix(files))
            {
                throw JsoncheckException.Usage("stdin '-' cannot be mixed with other paths");
            }

            if (ctx.ExpectType is not null && !JsonChecker.IsRootTypeName(ctx.ExpectType))
            {
                throw JsoncheckException.Usage(
                    "--expect-type must be one of: object, array, string, number, boolean, null");
            }

            if (ctx.InputFormat == "jsonl")
            {
                if (ctx.Pretty)
                {
                    throw JsoncheckException.Usage("--pretty cannot be combined with --input-format jsonl");
                }

                if (ctx.SortKeys)
                {
                    throw JsoncheckException.Usage("--sort-keys cannot be combined with --input-format jsonl");
                }

                if (ctx.Get is not null && !JsonPointer.TryParse(ctx.Get, out _, out string? pointerError))
                {
                    throw JsoncheckException.InvalidPointer(pointerError ?? "invalid JSON Pointer");
                }

                return ExecuteJsonl(ctx, files);
            }

            if (ctx.SortKeys && !ctx.Pretty)
            {
                throw JsoncheckException.Usage("--sort-keys requires --pretty");
            }

            bool multi = files.Length >= 2;
            if (multi && ctx.Pretty)
            {
                throw JsoncheckException.Usage("--pretty is only valid with a single document");
            }

            if (multi && ctx.Get is not null)
            {
                throw JsoncheckException.Usage("--get is only valid with a single document");
            }

            if (ctx.Pretty && ctx.Get is not null)
            {
                throw JsoncheckException.Usage("--pretty cannot be combined with --get");
            }

            int exit = ExitCodes.Ok;
            foreach (string file in files)
            {
                int fileExit = CheckOne(ctx, file, multi);
                if (fileExit > exit)
                {
                    exit = fileExit;
                }
            }
            return exit;
        }
        catch (StdoutWriteException)
        {
            NoteStdoutFailure(ctx);
            return ExitCodes.ResultNo;
        }
        catch (JsoncheckException e)
        {
            if (QualityRequested(parseResult, globals)) return QualityFailure(ctx.Json, e.Code, e.ExitCode);
            return Fail(ctx, e, DiffCommand.Requested(parseResult, globals), BaselineCommand.Requested(parseResult, globals));
        }
    }

    private static bool ContainsStdinMix(string[] files)
        => files.Length >= 2 && Array.Exists(files, f => f == "-");

    private static int CheckOne(RunContext ctx, string file, bool multi)
    {
        // 显式空路径不是 stdin。省略参数时调用方已经换成 "-"；单独 "-" 才读标准输入。
        if (string.IsNullOrWhiteSpace(file))
        {
            JsoncheckException empty = JsoncheckException.InvalidPath("path is empty");
            if (!multi)
            {
                throw empty;
            }

            WriteIoError(ctx, file, empty);
            return empty.ExitCode;
        }

        string source = file;
        try
        {
            ReadOnlyMemory<byte> utf8 = default;
            CheckResult result;
            var excerpt = ctx.Verbose > 0 && !ctx.Quiet ? new ErrorExcerpt() : null;
            if (ctx.Streaming)
            {
                result = ctx.CheckRoot(WithInput(source, stream => ValidateStream(stream, source, ctx.ExpectType, excerpt: excerpt)));
            }
            else
            {
                utf8 = WithInput(source, input => ReadDocument(input, source));
                result = JsonChecker.Check(
                    utf8, source, ctx.Pretty, ctx.DuplicateKeys, ctx.Get, ctx.ExpectType, ctx.SortKeys,
                    assertions: ctx.Assertions);
            }
            WriteResult(ctx, result, utf8.Span, multi, excerpt);
            return result.Valid ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (JsoncheckException e)
        {
            if (!multi)
            {
                throw;
            }

            WriteIoError(ctx, source, e);
            return e.ExitCode;
        }
    }

    private static void WriteResult(RunContext ctx, CheckResult result, ReadOnlySpan<byte> utf8, bool multi, ErrorExcerpt? excerpt)
    {
        if (ctx.Json)
        {
            WriteStdoutLine(JsonOut.Envelope(result));
        }
        else if (result.Valid && result.Get is JsonElement node)
        {
            WriteStdout(JsonChecker.FormatCompact(node));
        }
        else if (ctx.Quiet)
        {
            WriteStdout(result.ToQuietLine() + "\n");
        }
        else if (multi)
        {
            WriteStdout(result.ToHumanLine(ctx.Color));
        }
        else if (ctx.Pretty && result.Valid && result.Pretty is not null)
        {
            WriteStdout(result.Pretty);
        }
        else
        {
            WriteStdout(result.ToHumanBlock(ctx.Color));
        }

        WriteExcerpt(ctx, result, utf8, excerpt);
    }

    private static void WriteIoError(RunContext ctx, string source, JsoncheckException error)
    {
        if (ctx.Json)
        {
            WriteStdoutLine(JsonOut.FailEnvelope(error));
            return;
        }

        if (ctx.Quiet)
        {
            WriteStdout("error\n");
            return;
        }

        WriteStdout(CheckResult.ToIoErrorLine(source, error.Code, ctx.Color));
    }

    private static int Fail(RunContext ctx, JsoncheckException e, bool diff, bool baseline)
    {
        try
        {
            if (ctx.Json)
            {
                WriteStdoutLine(baseline ? JsonOut.Baseline(null, null, null, e)
                    : diff ? JsonOut.Diff(null, e) : JsonOut.FailEnvelope(e));
            }
            else
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {DisplayText.Escape(e.Message)}");
                if (diff || baseline) return e.ExitCode;
                Console.Error.WriteLine(e.Code switch
                {
                    "not_found" => "请检查文件路径，或用 - 从标准输入读取。",
                    "not_a_file" => "请选择普通JSON文件；目录、管道和设备不能作为输入文件。",
                    "permission_denied" => "请检查文件读取权限或占用情况。",
                    "invalid_encoding" => "输入必须为UTF8；请检查来源编码后重新读取。",
                    "input_too_large" => "按独立文档或记录拆分后再试。",
                    "invalid_path" => "请检查文件名；以减号开头的文件可放在 -- 后。",
                    "invalid_pointer" => "JSON Pointer 应为空字符串或以 / 开头；~ 仅用 ~0 或 ~1 转义。",
                    _ => "用 jsoncheck --help 检查用法与选项组合。",
                });
            }
        }
        catch (StdoutWriteException)
        {
            NoteStdoutFailure(ctx);
            return ExitCodes.ResultNo;
        }

        return e.ExitCode;
    }

    /// <summary>真实入口使用共享句柄后端；测试仍写入注入的TextWriter。失败立即停止后续记录。</summary>
    private static void WriteStdout(string text)
    {
        try { Console.Out.Write(text); Console.Out.Flush(); }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        { throw new StdoutWriteException(); }
    }

    private static void WriteStdoutLine(string text) => WriteStdout(text + Environment.NewLine);

    private static void NoteStdoutFailure(RunContext ctx)
    {
        try
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} io_error: failed to write stdout");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    private static void WriteExcerpt(RunContext ctx, CheckResult result, ReadOnlySpan<byte> utf8, ErrorExcerpt? excerpt)
    {
        if (excerpt is null || result.Valid || result.Line is not long line || result.Column is not long column) return;
        string hint = result.Duplicates is { Length: > 0 } ? "duplicate object key" : "invalid JSON";
        Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {hint}");
        if (!ctx.Streaming) excerpt.Observe(JsonChecker.HasBom(utf8) ? utf8[3..] : utf8, line - 1, column - 1);
        Console.Error.WriteLine(excerpt.Format(line, column));
    }

    private static T WithInput<T>(string source, Func<Stream, T> read)
    {
        if (source != "-")
            return WithFileAccess(source, () =>
            {
                using FileStream file = OpenRegularFile(source);
                return read(file);
            });

        Stream input = OpenJsonlStdin(out bool owns);
        try { return read(input); }
        catch (EncoderFallbackException) { throw JsoncheckException.InvalidEncoding("-"); }
        finally { if (owns) input.Dispose(); }
    }

    internal static ReadOnlyMemory<byte> ReadDocument(Stream input, string source, int? maxBytes = null)
    {
        // 完整模型需要连续数组。先核实文件长度，再按实际读取量兜底，包括增长与不可寻址流。
        long length = input is FileStream ? input.Length : 0;
        int limit = maxBytes ?? Array.MaxLength;
        if (length > limit) throw JsoncheckException.InputTooLarge();
        var validator = new Utf8Validation();
        int block = length is > 0 and < JsonValidation.Block ? (int)length : JsonValidation.Block;
        var chunk = new byte[block];
        using var bytes = new MemoryStream();
        while (true)
        {
            int n = input.Read(chunk, 0, chunk.Length);
            validator.Check(chunk.AsSpan(0, n), n == 0, source);
            if (n == 0) return bytes.GetBuffer().AsMemory(0, (int)bytes.Length);
            if (bytes.Length + n > limit) throw JsoncheckException.InputTooLarge();
            if (bytes.Length == 0 && length > 0) bytes.Capacity = (int)length;
            bytes.Write(chunk, 0, n);
        }
    }

    internal static CheckResult ValidateStream(Stream input, string source, string? expectedType,
        int block = JsonValidation.Block, ErrorExcerpt? excerpt = null)
    {
        var validation = new JsonValidation(source, expectedType, excerpt: excerpt);
        byte[] buffer = new byte[block];
        while (true)
        {
            int count = input.Read(buffer, 0, buffer.Length);
            validation.Append(buffer.AsSpan(0, count), count == 0);
            if (count == 0) return validation.Finish();
        }
    }

    private static FileStream OpenJsonlFile(string path)
        => WithFileAccess(path, () => OpenRegularFile(path));

    /// <summary>预探测保留原错误优先级；实际打开采用非阻塞并核定同一句柄，不信任两次打开之间的路径类型。</summary>
    private static FileStream OpenRegularFile(string path)
    {
        EnsureRegularFile(path);
        SafeFileHandle handle;
        if (OperatingSystem.IsWindows())
        {
            handle = NativeProbe.CreateFileW(WindowsProbePath(path), 0x80000000, 0x1,
                IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                if (error == 231) throw JsoncheckException.NotAFile(path);
                throw Win32OpenException(path, error);
            }
        }
        else
        {
            int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x1000000 : 0x800 | 0x80000;
            int fd;
            do { fd = NativeProbe.Open(path, flags); } while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
            if (fd < 0) ThrowErrno(path, Marshal.GetLastPInvokeError());
            handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (NativeProbe.GetFileType(handle) != 1) throw JsoncheckException.NotAFile(path);
                if (!NativeProbe.GetFileInformationByHandle(handle, out NativeProbe.ByHandleFileInformation info))
                    throw Win32OpenException(path, Marshal.GetLastPInvokeError());
                if ((info.FileAttributes & (0x10 | 0x40)) != 0) throw JsoncheckException.NotAFile(path);
            }
            else
            {
                IntPtr buffer = Marshal.AllocHGlobal(512);
                try
                {
                    if (NativeProbe.FStat(handle.DangerousGetHandle().ToInt32(), buffer) != 0)
                        ThrowErrno(path, Marshal.GetLastPInvokeError());
                    if ((ReadUnixMode(buffer) & 0xF000) != 0x8000) throw JsoncheckException.NotAFile(path);
                }
                finally { Marshal.FreeHGlobal(buffer); }
                LockUnixReadHandle(handle);
            }
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    /// <summary>保持.NET FileShare.Read的Unix共享建议锁，仅锁冲突失败；不支持锁的文件系统不拒绝读取。</summary>
    private static void LockUnixReadHandle(SafeFileHandle handle)
    {
        bool disabled = AppContext.TryGetSwitch("System.IO.DisableFileLocking", out bool setting)
            ? setting
            : Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING") is string value
                && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
        if (disabled) return;
        int rc;
        do { rc = NativeProbe.FLock(handle.DangerousGetHandle().ToInt32(), 1 | 4); }
        while (rc < 0 && Marshal.GetLastPInvokeError() == 4);
        if (rc < 0 && Marshal.GetLastPInvokeError() == (OperatingSystem.IsMacOS() ? 35 : 11))
            throw new IOException("file is locked");
    }

    private static T WithFileAccess<T>(string path, Func<T> read)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw JsoncheckException.InvalidPath("path is empty");
        }

        if (IsIllegalPath(path))
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }

        try
        {
            return read();
        }
        catch (JsoncheckException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }
        catch (FileNotFoundException)
        {
            throw JsoncheckException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw JsoncheckException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw JsoncheckException.PermissionDenied(path);
        }
        catch (PathTooLongException)
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException ex) when (IsPathSyntaxIo(ex))
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException)
        {
            throw JsoncheckException.PermissionDenied(path);
        }
    }

    /// <summary>
    /// 当前平台拒绝的路径语法。Windows 含非法字符、保留设备名及其冒号别名；Unix 上 <c>|</c>、<c>NUL</c>、<c>NUL:</c> 可以是普通文件名。
    /// </summary>
    private static bool IsIllegalPath(string path)
    {
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        string name;
        try
        {
            name = Path.GetFileName(path);
        }
        catch (ArgumentException)
        {
            return true;
        }

        // GetFileName(@"\\.\NUL") 为空；末段仍是设备名。盘符路径的文件名不含冒号。
        if (name.Length == 0)
        {
            name = LastPathSegment(path);
        }

        return IsReservedDeviceName(name);
    }

    private static string LastPathSegment(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        int slash = trimmed.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    /// <summary>
    /// 保留设备名，含大小写、扩展名和冒号别名（<c>NUL:</c>、<c>COM1:</c>）。
    /// 单个字母加冒号是盘符（<c>C:</c>），不是设备别名。
    /// </summary>
    private static bool IsReservedDeviceName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        int colon = name.IndexOf(':');
        if (colon == 1 && char.IsAsciiLetter(name[0]))
        {
            return false;
        }

        string beforeColon = colon >= 0 ? name[..colon] : name;
        int dot = beforeColon.IndexOf('.');
        string stem = (dot >= 0 ? beforeColon[..dot] : beforeColon).TrimEnd(' ', '.');
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || IsNumberedDevice(stem, "COM")
            || IsNumberedDevice(stem, "LPT");
    }

    private static bool IsNumberedDevice(string stem, string prefix)
        => stem.Length == prefix.Length + 1
            && stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && stem[^1] is >= '1' and <= '9';

    /// <summary>
    /// Win32 路径语法错误。共享冲突等其它 <see cref="IOException"/> 仍是权限/读取失败，不改判为 3。
    /// </summary>
    private static bool IsPathSyntaxIo(IOException ex)
    {
        int win32 = ex.HResult & 0xFFFF;
        // ERROR_INVALID_NAME, ERROR_BAD_PATHNAME, ERROR_FILENAME_EXCED_RANGE
        return win32 is 123 or 161 or 206;
    }

    /// <summary>
    /// 打开前确认路径（跟随符号链接之后）是普通文件。
    /// Unix 用 <c>stat</c>（不打开，FIFO 不会阻塞），要求 <c>S_ISREG</c>。
    /// Windows 用只读属性的 overlapped 打开，要求 <c>FILE_TYPE_DISK</c>；目录也是磁盘类型，所以还要排除目录位。
    /// 探测失败时抛与 <see cref="File.GetAttributes"/> 同类的异常，交给 <see cref="ReadFile"/> 的既有分类。
    /// </summary>
    private static void EnsureRegularFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            EnsureRegularFileWindows(path);
            return;
        }

        EnsureRegularFileUnix(path);
    }

    private static void EnsureRegularFileWindows(string path)
    {
        const uint fileReadAttributes = 0x80;
        const uint shareAll = 0x7; // READ | WRITE | DELETE
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        const uint overlapped = 0x40000000;
        const uint fileTypeDisk = 1;
        const int errorPipeBusy = 231;

        using SafeFileHandle handle = NativeProbe.CreateFileW(
            WindowsProbePath(path),
            fileReadAttributes,
            shareAll,
            IntPtr.Zero,
            openExisting,
            backupSemantics | overlapped,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            // 命名管道没有监听实例时立刻返回，不能再交给会阻塞的 ReadAllBytes。
            if (error == errorPipeBusy)
            {
                throw JsoncheckException.NotAFile(path);
            }

            throw Win32OpenException(path, error);
        }

        uint fileType = NativeProbe.GetFileType(handle);
        if (fileType != fileTypeDisk)
        {
            throw JsoncheckException.NotAFile(path);
        }

        if (!NativeProbe.GetFileInformationByHandle(handle, out NativeProbe.ByHandleFileInformation info))
        {
            throw Win32OpenException(path, Marshal.GetLastWin32Error());
        }

        const uint directory = 0x10;
        const uint device = 0x40;
        if ((info.FileAttributes & directory) != 0 || (info.FileAttributes & device) != 0)
        {
            throw JsoncheckException.NotAFile(path);
        }
    }

    /// <summary>
    /// 与 kvx 的探测一致：先取完整路径。未启用长路径时，长度达到 260 的路径要加 <c>\\?\</c>，
    /// UNC 用 <c>\\?\UNC\</c>。已是 <c>\\?\</c> 或 <c>\\.\</c> 的不再改写，短路径保持原样。
    /// 错误仍按调用方传入的原始路径分类。
    /// </summary>
    private static string WindowsProbePath(string path)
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

        if (full.Length < 260)
        {
            return full;
        }

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + full[2..];
        }

        return @"\\?\" + full;
    }

    private static Exception Win32OpenException(string path, int error)
    {
        const int hresultMask = unchecked((int)0x80070000);
        return error switch
        {
            2 => new FileNotFoundException(null, path),
            3 => new DirectoryNotFoundException(path),
            5 => new UnauthorizedAccessException(path),
            206 => new PathTooLongException(path),
            _ => new IOException(path) { HResult = hresultMask | error },
        };
    }

    private static int _unixStatKind; // 0 未探测，1 stat，2 __xstat

    private static void EnsureRegularFileUnix(string path)
    {
        const int bufferSize = 512;
        const uint typeMask = 0xF000;
        const uint regular = 0x8000;
        IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            var zeros = new byte[bufferSize];
            Marshal.Copy(zeros, 0, buffer, bufferSize);
            int rc;
            try
            {
                rc = UnixStat(path, buffer);
            }
            catch (EntryPointNotFoundException ex)
            {
                throw new IOException($"file type probe unavailable: '{path}'", ex);
            }
            catch (DllNotFoundException ex)
            {
                throw new IOException($"file type probe unavailable: '{path}'", ex);
            }

            if (rc != 0)
            {
                ThrowErrno(path, Marshal.GetLastPInvokeError());
            }

            uint mode = ReadUnixMode(buffer);
            if ((mode & typeMask) != regular)
            {
                throw JsoncheckException.NotAFile(path);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static int UnixStat(string path, IntPtr buffer)
    {
        if (_unixStatKind == 2)
        {
            return NativeProbe.XStat(1, path, buffer);
        }

        try
        {
            int rc = NativeProbe.Stat(path, buffer);
            _unixStatKind = 1;
            return rc;
        }
        catch (EntryPointNotFoundException) when (_unixStatKind == 0 && OperatingSystem.IsLinux())
        {
            _unixStatKind = 2;
            return NativeProbe.XStat(1, path, buffer);
        }
    }

    /// <summary>
    /// <c>st_mode</c> 偏移与 pathx 已核对的 <c>stat</c> 布局一致：macOS 的 <c>st_dev</c> 为 4 字节、<c>st_ino</c> 在偏移 8，故 mode 在偏移 4。
    /// Linux x64 的 mode 在偏移 24；aarch64 在偏移 16。类型位都在低 16 位。
    /// </summary>
    private static uint ReadUnixMode(IntPtr buffer)
    {
        if (OperatingSystem.IsMacOS())
        {
            return unchecked((ushort)Marshal.ReadInt16(buffer, 4));
        }

        int offset = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? 16 : 24;
        return unchecked((uint)Marshal.ReadInt32(buffer, offset));
    }

    private static void ThrowErrno(string path, int errno)
    {
        int nameTooLong = OperatingSystem.IsMacOS() ? 63 : 36;
        if (errno == 2)
        {
            throw new FileNotFoundException(null, path);
        }

        if (errno == 20)
        {
            throw new DirectoryNotFoundException(path);
        }

        if (errno is 1 or 13)
        {
            throw new UnauthorizedAccessException(path);
        }

        if (errno == nameTooLong)
        {
            throw new PathTooLongException(path);
        }

        if (errno == 22)
        {
            throw new ArgumentException(path, nameof(path));
        }

        // ELOOP 等其余错误与原先 GetAttributes 的 IOException 一样，读失败归权限不足。
        throw new IOException(path);
    }

    /// <summary>源生成 P/Invoke。只查询类型，不读文件内容。</summary>
    private static partial class NativeProbe
    {
        [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int Open(string path, int flags);

        [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
        internal static partial int FStat(int fd, IntPtr statBuffer);

        [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
        internal static partial int FLock(int fd, int operation);

        [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true,
            StringMarshalling = StringMarshalling.Utf16)]
        internal static partial SafeFileHandle CreateFileW(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [LibraryImport("kernel32.dll", EntryPoint = "GetFileType")]
        internal static partial uint GetFileType(SafeFileHandle file);

        [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

        [LibraryImport("libc", EntryPoint = "stat", SetLastError = true,
            StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int Stat(string path, IntPtr statBuffer);

        [LibraryImport("libc", EntryPoint = "__xstat", SetLastError = true,
            StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int XStat(int version, string path, IntPtr statBuffer);

        [StructLayout(LayoutKind.Sequential)]
        internal struct ByHandleFileInformation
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
    }
}
