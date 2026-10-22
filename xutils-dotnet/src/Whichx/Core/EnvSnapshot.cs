using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Whichx;

/// <summary>
/// --env 快照文件模型（设计文档 §2.3）：{ "path": "&lt;PATH 原文&gt;", "pathext": "&lt;可省略&gt;" }。
/// 属性名经 snake_case 策略映射为小写键；读取大小写不敏感（宽容 PowerShell 导出时的大小写差异）。
/// </summary>
public sealed record EnvSnapshotDto(string? Path, string? Pathext);

// 快照解析专用源生成上下文 EnvSnapshotJsonContext 位于 Output/JsonOut.cs（序列化工件归 Output 层）。

/// <summary>
/// --env 环境快照读取（设计文档 §2.3）：只读的"在那个环境下会解析到什么"查询。
/// 文件不存在、路径是目录、空路径或平台非法路径 → env_file_not_found（退出码 4）。
/// 非普通文件、非 JSON、缺 path，或 BOM 选定编码下的畸形/截断字节 → invalid_env_file（退出码 3）。
/// 按 BOM 识别与 File.ReadAllText 相同的兼容编码，但使用严格解码器，不把非法字节替换成 U+FFFD。
/// 无 BOM 视为 UTF-8。带 BOM 的 UTF-16（含 Windows PowerShell ConvertTo-Json 重定向）与 UTF-32 仍可读。
/// </summary>
internal static partial class EnvSnapshot
{
    // 严格解码器。不要改回 StreamReader：它按 BOM 换上的是带替换回退的静态 Encoding，非法字节会变成 U+FFFD。
    private static readonly UTF8Encoding Utf8Strict =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly UnicodeEncoding Utf16LeStrict =
        new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    private static readonly UnicodeEncoding Utf16BeStrict =
        new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    private static readonly UTF32Encoding Utf32LeStrict =
        new(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);

    private static readonly UTF32Encoding Utf32BeStrict =
        new(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);

    /// <summary>
    /// 读取并校验快照文件（I/O 边界；解析逻辑在纯函数 Parse 中）。
    /// 空路径与平台非法路径在此收成 env_file_not_found，不把探测异常泄漏到进程外。
    /// </summary>
    internal static EnvSnapshotDto Load(string file)
    {
        byte[] bytes;
        try
        {
            if (Directory.Exists(file))
            {
                throw WhichxException.EnvFileNotFound(file);
            }

            if (!IsRegularFile(file))
            {
                throw WhichxException.InvalidEnvFile($"env snapshot path is not a regular file: '{file}'");
            }

            bytes = File.ReadAllBytes(file);
        }
        catch (WhichxException)
        {
            throw;
        }
        catch (Exception e) when (IsAbsentEnvPath(e))
        {
            // v0.6.3 之前 File.Exists 对空路径和平台非法路径返回 false，对外是退出码 4。
            // 类型探测会抛 ArgumentException / PathTooLongException，在边界收回，避免退出码 1 且 stdout 为空。
            throw WhichxException.EnvFileNotFound(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 文件存在但不可读：按格式非法处理（退出码 5 预留未启用，设计文档 §3）
            throw WhichxException.InvalidEnvFile($"cannot read env snapshot file '{file}': {e.Message}");
        }

        string text;
        try
        {
            text = Decode(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 诊断不含正文，避免把坏字节或替换字符写出去。
            throw WhichxException.InvalidEnvFile($"env snapshot file has invalid encoding: '{file}'");
        }

        return Parse(text, file);
    }

    /// <summary>
    /// 不存在，或路径本身被平台拒绝。后者包括空字符串、NUL、Win32 非法名、
    /// Unix EINVAL/ENAMETOOLONG，以及运行时路径长度上限。不可读文件不走这里。
    /// </summary>
    private static bool IsAbsentEnvPath(Exception exception)
        => exception is FileNotFoundException
            or DirectoryNotFoundException
            or ArgumentException
            or PathTooLongException;

    private static bool IsRegularFile(string path)
    {
        if (path.Contains('\0'))
        {
            throw new ArgumentException("invalid path");
        }

        return OperatingSystem.IsWindows()
            ? IsWindowsRegularFile(path)
            : IsUnixRegularFile(path);
    }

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

        if (error == ErrorPipeBusy)
        {
            throw WhichxException.InvalidEnvFile($"env snapshot path is not a regular file: '{path}'");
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
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return path;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + path[2..];
        }

        return @"\\?\" + path;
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
        => UnixFileTypeOrThrow(path) == UnixRegular;

    private static uint UnixFileTypeOrThrow(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (TryStatx(path, out uint type, out int errno))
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
                // 旧 libc 没有 statx，改用 stat。
            }
            catch (DllNotFoundException ex)
            {
                throw new IOException("file type probe failed", ex);
            }
        }

        return StatFileTypeOrThrow(path);
    }

    private static bool TryStatx(string path, out uint type, out int errno)
    {
        type = 0;
        errno = 0;
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            int rc = Statx(AtFdcwd, path, 0, StatxType, buffer);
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

    private static uint StatFileTypeOrThrow(string path)
    {
        (int offset, int width) = UnixModeField();
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            if (Stat(path, buffer) != 0)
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
    private const uint StatxType = 0x1;
    private const int UnixEnosys = 38;
    private const uint UnixTypeMask = 0xF000;
    private const uint UnixRegular = 0x8000;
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

    /// <summary>
    /// 按 BOM 选择编码并严格解码。BOM 不进入正文。
    /// 探测顺序与 StreamReader 一致：UTF-16 BE、UTF-32 LE / UTF-16 LE、UTF-8、UTF-32 BE，其余为 UTF-8。
    /// </summary>
    internal static string Decode(ReadOnlySpan<byte> bytes)
    {
        Encoding encoding;
        int bomLength;
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = Utf16BeStrict;
            bomLength = 2;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            // FF FE 00 00 是 UTF-32 LE，必须先于 UTF-16 LE 判定（与 StreamReader 相同）。
            if (bytes.Length >= 4 && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                encoding = Utf32LeStrict;
                bomLength = 4;
            }
            else
            {
                encoding = Utf16LeStrict;
                bomLength = 2;
            }
        }
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = Utf8Strict;
            bomLength = 3;
        }
        else if (bytes.Length >= 4
            && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            encoding = Utf32BeStrict;
            bomLength = 4;
        }
        else
        {
            encoding = Utf8Strict;
            bomLength = 0;
        }

        return encoding.GetString(bytes[bomLength..]);
    }

    /// <summary>纯函数解析（供单测）：非 JSON / 非对象 / 缺 path 字段 → invalid_env_file。</summary>
    internal static EnvSnapshotDto Parse(string text, string file)
    {
        EnvSnapshotDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(text, EnvSnapshotJsonContext.Default.EnvSnapshotDto);
        }
        catch (JsonException)
        {
            throw WhichxException.InvalidEnvFile($"env snapshot file is not valid JSON: '{file}'");
        }
        if (dto?.Path is null)
        {
            throw WhichxException.InvalidEnvFile($"env snapshot file missing 'path' field: '{file}'");
        }
        return dto;
    }
}
