using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32.SafeHandles;

namespace Diffline;

/// <summary>
/// 命令运行骨架：按侧读取并解码、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。读文件是 I/O。
/// </summary>
internal static partial class CommandRuntime
{
    /// <summary>执行一次比较并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> leftArgument,
        Argument<string> rightArgument, string[] literalPaths)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        if (DocumentationMode.TryExecute(parseResult,globals,leftArgument,rightArgument,literalPaths) is int doc) return doc;
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += onCancel;
        CancellationToken token = cancellation.Token;
        try
        {
            string? parsedLeft=parseResult.GetValue(leftArgument);
            string? parsedRight=parseResult.GetValue(rightArgument);
            (string Path,bool Literal)[] inputs=new[] {parsedLeft,parsedRight}.Where(value=>value is not null)
                .Select(value=>(value!,false)).Concat(literalPaths.Select(value=>(value,true))).ToArray();
            if(inputs.Length!=2) throw DifflineException.Usage("expected exactly two text inputs; diffline before.txt after.txt");
            (string left,bool literalLeft)=inputs[0];
            (string right,bool literalRight)=inputs[1];

            // 两个精确 "-" 必须在打开文件或读取 stdin 之前返回。stdin 一直不关闭也不能先读再等 EOF。
            if (left == "-" && right == "-")
            {
                throw DifflineException.Usage("at most one input may be '-'");
            }

            ValidatePathToken(left,literalLeft);
            ValidatePathToken(right,literalRight);

            // 每一侧读完立刻解码。两个普通文件先左后右，左侧非法 UTF-8 不再被右侧缺失盖过。
            // 只有一侧是 "-" 时，先完整读取并解码普通文件；成功后才读取并解码 stdin。
            string leftText;
            string rightText;
            if (left == "-")
            {
                rightText = ReadAndDecodeFile(right, token);
                leftText = ReadAndDecodeStdin(token);
            }
            else if (right == "-")
            {
                leftText = ReadAndDecodeFile(left, token);
                rightText = ReadAndDecodeStdin(token);
            }
            else
            {
                leftText = ReadAndDecodeFile(left, token);
                rightText = ReadAndDecodeFile(right, token);
            }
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
            LineDiff diff = LineDiffer.Compare(leftLines, rightLines, comparison, token);
            var report = new DiffReport(
                left, right, diff.Identical, diff.Added, diff.Deleted, diff.Changed, diff.FirstLine, diff.Hunks);
            WriteResult(ctx, report);
            return report.Identical ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (DifflineException e)
        {
            return Fail(ctx, e);
        }
        catch (OperationCanceledException)
        {
            return Fail(ctx, DifflineException.Cancelled());
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static void ValidatePathToken(string raw,bool literal)
    {
        if (!literal && raw is not null && raw != "-" && raw.StartsWith('-'))
        {
            throw DifflineException.Usage($"unknown option '{raw}'");
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw DifflineException.InvalidPath("path is empty");
        }
    }

    /// <summary>读取普通文件并立刻严格解码。解码失败时调用方尚未碰下一侧。</summary>
    private static string ReadAndDecodeFile(string path, CancellationToken token)
        => LineSplitter.DecodeUtf8(ReadFile(path, token), path);

    /// <summary>读取 stdin 原始字节并立刻严格解码。来源名保持调用方写下的 <c>-</c>。</summary>
    private static string ReadAndDecodeStdin(CancellationToken token)
        => LineSplitter.DecodeUtf8(ReadStdin(token), "-");

    /// <summary>
    /// 从借用的stdin句柄读到EOF的原始字节；不使用会吞读失败的ConsoleStream。
    /// 不能用 <see cref="Console.In"/>：文本解码会把非法 UTF-8 换成 U+FFFD，退出码 3 不再发生。
    /// 调用方已排除两个参数都是 "-"，并且另一侧普通文件已经读取并解码成功。
    /// </summary>
    [LibraryImport("kernel32.dll", EntryPoint="GetStdHandle")]
    private static partial nint InputStandardHandle(int handle);

    private static byte[] ReadStdin(CancellationToken token)
    {
        try
        {
            if (OperatingSystem.IsWindows() && !Console.IsInputRedirected)
            {
                // Console.In的同步包装可能在ReadToEndAsync返回Task前阻塞。独立等待保留F04取消协议。
                TextReader reader=Console.In;
                string text=Task.Run(reader.ReadToEnd,CancellationToken.None).WaitAsync(token).GetAwaiter().GetResult();
                return System.Text.Encoding.UTF8.GetBytes(text);
            }
            using var input = new FileStream(new SafeFileHandle(OperatingSystem.IsWindows() ? InputStandardHandle(-10) : 0, ownsHandle: false), FileAccess.Read);
            using var buffer = new MemoryStream();
            // 标准输入可能是非 overlapped 的同步管道；取消等待，不依赖其底层 Read 可中断。
            // 尚未完成的读取仅留在线程池后台，入口随后退出；不继续消费任何结果。
            input.CopyToAsync(buffer, token).WaitAsync(token).GetAwaiter().GetResult();
            return buffer.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw DifflineException.IoFailure("failed to read stdin; check the pipe or redirection");
        }
    }

    private static byte[] ReadFile(string path, CancellationToken token)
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

        // GetAttributes 对 Unix FIFO 与 /dev/null 仍像普通文件。打开前再探测，避免 ReadAllBytes 阻塞。
        // 目录和重解析点已在上面拒绝，符号链接不会走到这里，也不会跟随读取目标。
        EnsureRegularFile(path);

        try
        {
            return ReadRegularBytes(path, path, token);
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
            Console.Error.WriteLine(e.Code switch
            {
                "usage"=>"请明确给出左右两个文本，最多一侧用 - 读取标准输入；用 diffline --help 查看用法。",
                "invalid_encoding"=>"请确认文件或管道内容为UTF8后重试。",
                "io_error"=>"请检查标准输入管道或重定向是否可读，然后重试。",
                "invalid_path"=>"请检查文件名；减号或@开头的路径可放在 -- 后，或写成 ./名称。",
                "not_a_file"=>"请指定普通UTF8文件；目录、链接和管道路径不作为文件读取。标准输入使用 -。",
                "not_found"=>"请确认左右文件存在，或用 - 明确读取标准输入。",
                "permission_denied"=>"请检查读取权限，并关闭占用输入文件的程序后重试。",
                "resource_limit"=>"请将输入拆为较小片段再比较。",
                "cancelled"=>"比较已取消；需要时可重新运行。",
                _=>"用 diffline --help 查看比较用法。",
            });
        }

        return e.ExitCode;
    }

    /// <summary>
    /// 读取前确认路径是普通文件。显式非普通文件抛 <see cref="DifflineException.NotAFile"/>。
    /// 探测期间的消失与权限错误沿用现有分类。调用方须已排除重解析点。
    /// </summary>
    private static void EnsureRegularFile(string path)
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
        catch (DifflineException)
        {
            throw;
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

        if (!regular)
        {
            throw DifflineException.NotAFile(path);
        }
    }

    /// <summary>
    /// CreateFileW 只请求 FILE_READ_ATTRIBUTES。命名管道等非磁盘类型由 GetFileType 拒绝。
    /// NUL/CON 等保留设备名在 GetAttributes 阶段已是 invalid_path，不会走到这里。
    /// 确认之后才 ReadAllBytes。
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
            throw DifflineException.NotAFile(path);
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
}
