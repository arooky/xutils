using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Runx;

internal static partial class RecordInput
{
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnix(string path, int flags);

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int parent, string path, int flags);

    // Linux 读取目录项时相对已打开的目录操作。O_PATH 不额外要求目录可列举或文件内容可读。
    internal static SafeFileHandle Metadata(int parent, string path, bool directory = false, bool noFollow = false)
    {
        const int PathOnly = 0x200000, CloseOnExec = 0x80000, DirectoryOnly = 0x10000, NoFollow = 0x20000;
        int flags = PathOnly | CloseOnExec | (directory ? DirectoryOnly : 0) | (noFollow ? NoFollow : 0);
        int fd;
        do
        {
            fd = OpenAt(parent, path, flags);
        } while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
        if (fd >= 0) return new SafeFileHandle(fd, ownsHandle: true);
        throw Marshal.GetLastPInvokeError() switch
        {
            2 => new FileNotFoundException(),
            1 or 13 => new UnauthorizedAccessException(),
            20 or 40 => RunxException.InvalidRecord("记录路径包含无效目录"),
            _ => new IOException("无法打开记录路径"),
        };
    }

    internal static SafeFileHandle OpenWindows(string path, bool metadataOnly)
    {
        // 旧版 show 未请求尾段时，只申请 FILE_READ_ATTRIBUTES 并跟随链接到目标。
        // 严格读取请求 GENERIC_READ，以 OPEN_REPARSE_POINT 从同一句柄检查末段。
        var opened = metadataOnly
            ? CreateFile(path, 0x80, 7, 0, 3, 0x02000000, 0)
            : CreateFile(path, 0x80000000, 1, 0, 3, 0x02200000, 0);
        if (!opened.IsInvalid)
        {
            if ((GetFileType(opened) & 0x7fff) == 1) return opened;
            opened.Dispose();
            throw RunxException.InvalidRecord("记录子项必须为普通文件");
        }
        int error = Marshal.GetLastPInvokeError();
        opened.Dispose();
        throw error switch
        {
            2 or 3 => new FileNotFoundException(),
            5 => new UnauthorizedAccessException(),
            _ => new IOException("无法打开记录子项"),
        };
    }

    internal static FileStream Open(string path, bool strict, int? parent = null)
    {
        if (!strict && OperatingSystem.IsWindows())
        {
            return File.OpenRead(path);
        }
        if (OperatingSystem.IsWindows())
        {
            SafeFileHandle opened = OpenWindows(path, metadataOnly: false);
            try
            {
                var attrs = File.GetAttributes(opened);
                if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                {
                    throw RunxException.InvalidRecord("记录子项必须为普通文件且不能是链接");
                }
                return new FileStream(opened, FileAccess.Read);
            }
            catch
            {
                opened.Dispose();
                throw;
            }
        }

        // O_NOFOLLOW、O_NONBLOCK、O_CLOEXEC 避免跟随末段链接或在具名管道上等待。
        // Darwin 分别为 0x100、4、0x1000000；Linux 分别为 0x20000、0x800、0x80000。
        int flags = OperatingSystem.IsMacOS() ? 4 | 0x1000000 : 0x800 | 0x80000;
        if (strict) flags |= OperatingSystem.IsMacOS() ? 0x100 : 0x20000;
        int fd;
        do
        {
            fd = parent.HasValue ? OpenAt(parent.Value, path, flags) : OpenUnix(path, flags);
        } while (fd < 0 && Marshal.GetLastPInvokeError() == 4); // EINTR：被信号中断后重试。
        if (fd < 0)
        {
            throw Marshal.GetLastPInvokeError() switch
            {
                2 or 20 => new FileNotFoundException(),
                1 or 13 => new UnauthorizedAccessException(),
                6 => RunxException.InvalidRecord("记录子项必须为普通文件"),
                40 or 62 => RunxException.InvalidRecord("记录子项不能是符号链接"),
                _ => new IOException("无法打开记录子项"),
            };
        }
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        try
        {
            // 可seek设备也不属于普通文件；从已打开句柄核定类型，不按路径复查。
            if (!IsRegular(handle))
            {
                throw RunxException.InvalidRecord("记录子项必须为普通文件");
            }
            return new FileStream(handle, FileAccess.Read);
        }
        catch (NotSupportedException)
        {
            handle.Dispose();
            throw RunxException.InvalidRecord("记录子项必须为普通文件");
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static bool IsRegular(SafeFileHandle handle) => IsRegular(handle, out _);

    internal static unsafe bool IsRegular(SafeFileHandle handle, out long length)
    {
        length = 0;
        byte* buffer = stackalloc byte[512];
        new Span<byte>(buffer, 512).Clear();
        if (OperatingSystem.IsLinux())
        {
            try
            {
                // Linux O_PATH 句柄不能 seek。statx 固定 ABI 的 mode 在 28，size 在 40。
                const uint typeAndSize = 0x1 | 0x200;
                if (Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, typeAndSize, (nint)buffer) == 0
                    && (*(uint*)buffer & typeAndSize) == typeAndSize)
                {
                    length = *(long*)(buffer + 40);
                    return (*(ushort*)(buffer + 28) & 0xf000) == 0x8000; // S_IFMT / S_IFREG
                }
            }
            catch (EntryPointNotFoundException) { }
        }
        if (FStat(handle.DangerousGetHandle().ToInt32(), (nint)buffer) != 0)
        {
            throw new IOException("无法读取记录子项类型");
        }
        // stat布局按系统ABI：Darwin mode在4且16位，Linux ARM在16，其余已支持架构在24。
        int offset = OperatingSystem.IsMacOS() ? 4 : RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? 16 : 24;
        uint mode = OperatingSystem.IsMacOS() ? *(ushort*)(buffer + offset) : *(uint*)(buffer + offset);
        if (OperatingSystem.IsLinux())
            length = *(long*)(buffer + 48); // Linux x64 的 struct stat.st_size
        return (mode & 0xf000) == 0x8000;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetFileType(SafeFileHandle handle);
    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Statx(int fd, string path, int flags, uint mask, nint buffer);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStat(int fd, nint buffer);
}
