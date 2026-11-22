using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Whichx;

/// <summary>只读跟随链接探测普通文件类型，读取之前排除 FIFO、socket 与设备。</summary>
internal static partial class RegularFileProbe
{
    internal static bool IsRegularFile(string path)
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
            throw new IOException("path is not a regular file");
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

}
