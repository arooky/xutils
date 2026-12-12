using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Runx;

internal static partial class RecordInput
{
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnix(string path, int flags);

    internal static FileStream Open(string path, bool strict)
    {
        if (!strict && OperatingSystem.IsWindows())
        {
            return File.OpenRead(path);
        }
        if (OperatingSystem.IsWindows())
        {
            // GENERIC_READ=0x80000000、FILE_SHARE_READ=1、OPEN_EXISTING=3。
            // OPEN_REPARSE_POINT=0x00200000 读取末段本身；
            // BACKUP_SEMANTICS=0x02000000 允许打开目录后从同句柄拒绝。
            SafeFileHandle opened = CreateFile(path, 0x80000000, 1, 0, 3, 0x02200000, 0);
            if (opened.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                opened.Dispose();
                throw error switch
                {
                    2 or 3 => new FileNotFoundException(),
                    5 => new UnauthorizedAccessException(),
                    _ => new IOException("无法打开记录子项"),
                };
            }
            try
            {
                var attrs = File.GetAttributes(opened);
                if ((GetFileType(opened) & 0x7fff) != 1 ||
                    (attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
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
            fd = OpenUnix(path, flags);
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

    internal static unsafe bool IsRegular(SafeFileHandle handle)
    {
        byte* buffer = stackalloc byte[512];
        new Span<byte>(buffer, 512).Clear();
        if (OperatingSystem.IsLinux())
        {
            try
            {
                // AT_EMPTY_PATH=0x1000，STATX_TYPE=1；statx固定ABI中mask在0、mode在28。
                if (Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, 1, (nint)buffer) == 0 && (*(uint*)buffer & 1) != 0)
                {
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
