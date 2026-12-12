using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Runx;

internal sealed partial class OutputDirectory
{
    internal const string Incomplete = ".runx-incomplete";
    private SafeFileHandle? marker;

    // 锁由操作系统在退出时释放。标记保留到记录发布完成，崩溃后下次写入可接管。
    internal void BeginPublication()
    {
        if (OperatingSystem.IsWindows())
        {
            // GENERIC_READ | DELETE，独占 OPEN_ALWAYS，禁止跟随末段重解析点。
            marker = CreateFile(Path.Combine(FullName, Incomplete), 0x80010000, 0, 0, 4, 0x00200000, 0);
            if (marker.IsInvalid) throw PublicationError(Marshal.GetLastPInvokeError());
            if ((File.GetAttributes(marker) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw RunxException.InvalidOut(FullName);
        }
        else
        {
            // LOCK_EX | LOCK_NB。锁住稳定的目录，避免删除标记后另一写者仍锁着旧 inode。
            if (Flock(DirectoryFd, 2 | 4) != 0) throw RunxException.Busy();
            // O_RDONLY | O_CREAT | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC
            int flags = OperatingSystem.IsMacOS() ? 0x200 | 0x100 | 4 | 0x1000000 : 0x40 | 0x20000 | 0x800 | 0x80000;
            int fd = OpenAt(DirectoryFd, Incomplete, flags, 0x180);
            if (fd < 0) throw PublicationError(Marshal.GetLastPInvokeError());
            marker = new SafeFileHandle(fd, ownsHandle: true);
            if (!RecordInput.IsRegular(marker)) throw RunxException.InvalidOut(FullName);
        }
        if (RandomAccess.GetLength(marker) != 0) throw RunxException.InvalidOut(FullName);
    }

    internal void CompletePublication()
    {
        if (OperatingSystem.IsWindows())
        {
            // FileDispositionInfo：成功后关闭句柄才删除标记，独占期内没有解锁再删的窗口。
            int delete = 1;
            if (SetFileInformationByHandle(marker!, 4, ref delete, sizeof(int)) == 0)
                throw PublicationError(Marshal.GetLastPInvokeError());
        }
        else if (UnlinkAt(DirectoryFd, Incomplete, 0) != 0)
        {
            throw PublicationError(Marshal.GetLastPInvokeError());
        }
        marker!.Dispose();
    }

    private RunxException PublicationError(int error)
    {
        if (OperatingSystem.IsWindows() && error == 32) return RunxException.Busy();
        return Error(error) is UnauthorizedAccessException
            ? RunxException.PermissionDenied(FullName) : RunxException.InvalidOut(FullName);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref int info, int size);

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(int fd, int operation);
}
