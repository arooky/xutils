using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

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

/// <summary>在测试替换 <see cref="Console.Out"/> 之前记住进程最初的标准输出。</summary>
internal static class StdoutCapture
{
    internal static TextWriter Initial { get; private set; } = TextWriter.Null;

    [ModuleInitializer]
    internal static void Capture() => Initial = Console.Out;
}

internal static partial class CommandRuntime
{
    /// <summary>执行一次或多次校验并写出人类轨或 envelope/JSONL；返回进程退出码。</summary>
    internal static int Execute(ParseResult parseResult, GlobalOptions globals, Argument<string[]> fileArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            ctx = ctx with { InputFormat = RunContext.ReadInputFormat(parseResult, globals.InputFormat) };
            string[] files = parseResult.GetValue(fileArgument) ?? [];
            if (files.Length == 0)
            {
                files = ["-"];
            }

            if (ContainsStdinMix(files))
            {
                throw JsoncheckException.Usage("stdin '-' cannot be mixed with other paths");
            }

            foreach (string file in files)
            {
                if (file != "-" && file.StartsWith('-'))
                {
                    throw JsoncheckException.Usage($"unknown option '{file}'");
                }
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
            return Fail(ctx, e);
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
            byte[] utf8 = source == "-" ? ReadStdin() : ReadFile(source);
            CheckResult result = JsonChecker.Check(
                utf8, source, ctx.Pretty, ctx.DuplicateKeys, ctx.Get, ctx.ExpectType, ctx.SortKeys);
            WriteResult(ctx, result, utf8, multi);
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

    private static void WriteResult(RunContext ctx, CheckResult result, byte[] utf8, bool multi)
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

        if (!result.Valid && ctx.Verbose >= 1 && !ctx.Quiet && result.Line is int line && result.Column is int column)
        {
            WriteExcerpt(ctx, utf8, line, column, result.Duplicates is { Length: > 0 });
        }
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

    private static int Fail(RunContext ctx, JsoncheckException e)
    {
        try
        {
            if (ctx.Json)
            {
                WriteStdoutLine(JsonOut.FailEnvelope(e));
            }
            else
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
            }
        }
        catch (StdoutWriteException)
        {
            NoteStdoutFailure(ctx);
            return ExitCodes.ResultNo;
        }

        return e.ExitCode;
    }

    /// <summary>
    /// stdout 一旦写失败就停止。控制台流会吞掉断管错误，重定向到管道时改为直接写句柄，才能看见失败并退出。
    /// 测试替换了 <see cref="Console.Out"/> 时仍走替换后的写入器。
    /// </summary>
    private static void WriteStdout(string text)
    {
        try
        {
            if (!ReferenceEquals(Console.Out, StdoutCapture.Initial) || !Console.IsOutputRedirected)
            {
                Console.Out.Write(text);
                Console.Out.Flush();
                return;
            }

            if (!TryWriteRawStdout(Console.OutputEncoding.GetBytes(text)))
            {
                throw new StdoutWriteException();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new StdoutWriteException();
        }
    }

    private static bool TryWriteRawStdout(byte[] bytes)
    {
        int offset = 0;
        while (offset < bytes.Length)
        {
            byte[] rest = offset == 0 ? bytes : bytes[offset..];
            if (OperatingSystem.IsWindows())
            {
                int ok = NativeProbe.WriteFile(NativeProbe.GetStdHandle(-11), rest, rest.Length, out int written, IntPtr.Zero);
                if (ok == 0 || written <= 0)
                {
                    return false;
                }

                offset += written;
                continue;
            }

            int n = NativeProbe.WriteFd(1, rest, (nuint)rest.Length);
            if (n < 0)
            {
                // EINTR：信号打断，重试同一段。
                if (Marshal.GetLastPInvokeError() == 4)
                {
                    continue;
                }

                return false;
            }

            if (n == 0)
            {
                return false;
            }

            offset += n;
        }

        return true;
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

    private static void WriteExcerpt(RunContext ctx, ReadOnlySpan<byte> utf8, int line, int column, bool duplicateKey)
    {
        string hint = duplicateKey ? "duplicate object key" : "invalid JSON";
        Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {hint}");
        if (!JsonChecker.TryGetErrorLine(utf8, line, out string excerpt))
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} error excerpt omitted because the record is not valid UTF-8");
            return;
        }

        Console.Error.WriteLine($"  {excerpt}");
        int caret = Math.Max(1, column);
        Console.Error.WriteLine($"  {new string(' ', caret - 1)}^");
    }

    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static byte[] ReadStdin()
    {
        // 进程内测试会替换 Console.In。那种注入没有原始字节，按 Unicode 文本再编码成 UTF-8。
        // 真实标准输入若仍用控制台编码 ReadToEnd，非法字节会被换成 U+FFFD，退出码不再是 3。
        if (!ReferenceEquals(Console.In, StdinCapture.Initial))
        {
            return Encoding.UTF8.GetBytes(Console.In.ReadToEnd());
        }

        Encoding previous = Console.InputEncoding;
        Console.InputEncoding = Utf8Strict;
        try
        {
            string text = Console.In.ReadToEnd();
            return Encoding.UTF8.GetBytes(text);
        }
        catch (DecoderFallbackException)
        {
            throw JsoncheckException.InvalidEncoding("-");
        }
        finally
        {
            Console.InputEncoding = previous;
        }
    }

    private static byte[] ReadFile(string path)
        => WithFileAccess(path, () =>
        {
            // 目录位不够：FIFO / 管道的属性同样不是目录，接着 ReadAllBytes 会阻塞。
            // 先做非阻塞类型探测，直接路径和符号链接目标都要是普通文件。
            EnsureRegularFile(path);
            return File.ReadAllBytes(path);
        });

    private static FileStream OpenJsonlFile(string path)
        => WithFileAccess(path, () =>
        {
            EnsureRegularFile(path);
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        });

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
        [LibraryImport("kernel32.dll", EntryPoint = "GetStdHandle", SetLastError = true)]
        internal static partial IntPtr GetStdHandle(int stdHandle);

        [LibraryImport("kernel32.dll", EntryPoint = "WriteFile", SetLastError = true)]
        internal static partial int WriteFile(
            IntPtr file,
            byte[] buffer,
            int numberOfBytesToWrite,
            out int numberOfBytesWritten,
            IntPtr overlapped);

        [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
        internal static partial int WriteFd(int fd, byte[] buffer, nuint count);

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
