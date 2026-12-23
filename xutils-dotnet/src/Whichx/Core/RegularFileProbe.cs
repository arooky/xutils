using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Whichx;

/// <summary>只读跟随链接探测普通文件类型，读取之前排除 FIFO、socket 与设备。</summary>
internal static partial class RegularFileProbe
{
    private enum FileKind { Other, Directory, Regular }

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

    /// <summary>打开快照并在同一句柄上确认类型。搜索候选只需属性，仍走 IsRegularFile。</summary>
    internal static FileStream OpenSnapshot(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0')) throw new ArgumentException("invalid path");

        bool windows = OperatingSystem.IsWindows();
        SafeFileHandle handle = windows ? OpenWindows(path, GenericRead) : OpenUnix(path);
        try
        {
            FileKind kind = windows
                ? WindowsFileType(handle)
                : UnixFileTypeOrThrow("", handle.DangerousGetHandle().ToInt32());
            if (kind == FileKind.Directory) throw WhichxException.EnvFileNotFound(path);
            if (kind != FileKind.Regular)
                throw WhichxException.InvalidEnvFile($"env snapshot path is not a regular file: '{path}'");
            if (!windows) LockForReading(handle);
            // 禁用预读，限额后只探测一个字节。句柄所有权转交 FileStream。
            return new FileStream(handle, FileAccess.Read, bufferSize: 1);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenUnix(string path)
    {
        // O_RDONLY | O_NONBLOCK | O_NOCTTY | O_CLOEXEC。打开 FIFO 不等待写端。
        int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x20000 | 0x1000000 : 0x800 | 0x100 | 0x80000;
        int fd;
        do { fd = NativeOpen(path, flags); }
        while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
        if (fd < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            // 目录缺少读取权限时无法取得句柄。只为区分目录和不可读文件查询原路径，绝不据此读文件。
            if (error is 1 or 13 && UnixFileTypeOrThrow(path) == FileKind.Directory)
                throw new DirectoryNotFoundException();
            throw ErrnoToIoException(error);
        }
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    private static void LockForReading(SafeFileHandle handle)
    {
        // 保持原先共享读的建议锁策略，锁冲突不等待。
        string? disabled = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING");
        if (disabled == "1" || string.Equals(disabled, "true", StringComparison.OrdinalIgnoreCase)) return;
        int rc;
        do { rc = Flock(handle, 1 | 4); } // LOCK_SH | LOCK_NB
        while (rc != 0 && Marshal.GetLastPInvokeError() == 4);
        if (rc != 0 && Marshal.GetLastPInvokeError() == (OperatingSystem.IsMacOS() ? 35 : 11))
            throw new IOException("file is locked");
    }

    private static bool IsWindowsRegularFile(string path)
    {
        using var handle = OpenWindows(path, FileReadAttributes);
        return WindowsFileType(handle) == FileKind.Regular;
    }

    private static FileKind WindowsFileType(SafeFileHandle handle)
    {
        if ((GetFileType(handle) & ~FileTypeRemote) != FileTypeDisk) return FileKind.Other;
        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
            throw Win32ToIoException(Marshal.GetLastPInvokeError());
        if ((info.FileAttributes & FileAttributeDirectory) != 0) return FileKind.Directory;
        return (info.FileAttributes & FileAttributeDevice) == 0 ? FileKind.Regular : FileKind.Other;
    }

    private static SafeFileHandle OpenWindows(string path, uint access)
    {
        string full = Path.GetFullPath(path);
        if (TryOpenWindows(full, access, out SafeFileHandle? handle, out int error))
            return handle!;
        string extended = ToExtendedWin32Path(full);
        if (!string.Equals(extended, full, StringComparison.Ordinal)
            && TryOpenWindows(extended, access, out handle, out error))
            return handle!;
        if (access == GenericRead && error == ErrorAccessDenied && Directory.Exists(full))
            throw new DirectoryNotFoundException();
        if (error == ErrorPipeBusy) throw new IOException("path is not a regular file");
        throw Win32ToIoException(error);
    }

    private static bool TryOpenWindows(string path, uint access, out SafeFileHandle? handle, out int error)
    {
        SafeFileHandle opened = CreateFileW(
            path,
            access,
            access == GenericRead ? (uint)(FileShare.Read | FileShare.Delete) : FileShareAll,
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
        => UnixFileTypeOrThrow(path) == FileKind.Regular;

    private static FileKind UnixFileTypeOrThrow(string path, int fd = AtFdcwd)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (TryStatx(fd, path, out uint type, out int errno))
                {
                    return KindFromMode(type);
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

        return KindFromMode(StatFileTypeOrThrow(fd, path));
    }

    private static FileKind KindFromMode(uint mode) => (mode & UnixTypeMask) switch
    {
        UnixDirectory => FileKind.Directory,
        UnixRegular => FileKind.Regular,
        _ => FileKind.Other,
    };

    private static bool TryStatx(int fd, string path, out uint type, out int errno)
    {
        type = 0;
        errno = 0;
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            int rc = Statx(fd, path, fd == AtFdcwd ? 0 : AtEmptyPath, StatxType, buffer);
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
            type = mode;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static uint StatFileTypeOrThrow(int fd, string path)
    {
        (int offset, int width) = UnixModeField();
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            if ((fd == AtFdcwd ? Stat(path, buffer) : FStat(fd, buffer)) != 0)
            {
                throw ErrnoToIoException(Marshal.GetLastPInvokeError());
            }

            uint mode = width == 2
                ? unchecked((ushort)Marshal.ReadInt16(buffer, offset))
                : unchecked((uint)Marshal.ReadInt32(buffer, offset));
            return mode;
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

    private const int AtEmptyPath = 0x1000;
    private const uint UnixDirectory = 0x4000;
    private const uint GenericRead = 0x80000000;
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

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int NativeOpen(string path, int flags);

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(SafeFileHandle file, int operation);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStat(int fd, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int dirFd, string path, int flags, uint mask, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "stat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Stat(string path, IntPtr buffer);

}
