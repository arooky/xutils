using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Runx;

internal enum RecordingStage { Prepare, Start, Capture, Verify, Publish, Complete }

internal sealed partial class OutputDirectory
{
    internal const string Incomplete = ".runx-incomplete";
    private SafeFileHandle? marker;
    internal RecordingStage Stage { get; set; } = RecordingStage.Prepare;

    private bool EntryExists(string name)
    {
        try
        {
            // 只检查目录项，不能跟随悬空链接、读取内容或等待命名管道。
            if (OperatingSystem.IsLinux())
            {
                using var item = RecordInput.Metadata(DirectoryFd, name, noFollow: true);
            }
            else File.GetAttributes(Path.Combine(FullName, name));
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    internal void EnsureAvailable()
    {
        if (EntryExists(Incomplete)) throw RunxException.OutputConflict(Incomplete);
        CheckRecordingNames();
    }

    private void CheckRecordingNames()
    {
        if (EntryExists("stdout")) throw RunxException.OutputConflict("stdout");
        if (EntryExists("stderr")) throw RunxException.OutputConflict("stderr");
        CheckReportName();
    }

    internal void CheckReportName()
    {
        if (EntryExists(RunRecord.FileName)) throw RunxException.OutputConflict(RunRecord.FileName);
    }

    // 标记只由本次写入独占创建。即使标记为空且没有活跃进程，也不得接管旧现场。
    internal void BeginPublication()
    {
        if (OperatingSystem.IsWindows())
        {
            EnsureAvailable();
            // GENERIC_READ | DELETE，独占 CREATE_NEW，禁止跟随末段重解析点。
            marker = CreateFile(Path.Combine(FullName, Incomplete), 0x80010000, 0, 0, 1, 0x00200000, 0);
            if (marker.IsInvalid) throw PublicationError(Marshal.GetLastPInvokeError());
            // 另一写者可能在预检和创建标记之间完成发布。尚未创建任何捕获，撤掉本次标记。
            try { CheckRecordingNames(); }
            catch
            {
                CompletePublication();
                throw;
            }
        }
        else
        {
            // LOCK_EX | LOCK_NB。锁住稳定的目录，避免删除标记后另一写者仍锁着旧 inode。
            if (Flock(DirectoryFd, 2 | 4) != 0) throw RunxException.Busy();
            EnsureAvailable();
            // O_RDONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC
            int flags = OperatingSystem.IsMacOS() ? 0x200 | 0x800 | 0x100 | 4 | 0x1000000 : 0x40 | 0x80 | 0x20000 | 0x800 | 0x80000;
            int fd = OpenAt(DirectoryFd, Incomplete, flags, 0x180);
            if (fd < 0) throw PublicationError(Marshal.GetLastPInvokeError());
            marker = new SafeFileHandle(fd, ownsHandle: true);
        }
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
        if (OperatingSystem.IsWindows() ? error is 32 or 80 or 183 : error == 17) return RunxException.Busy();
        return Error(error) is UnauthorizedAccessException
            ? RunxException.PermissionDenied(FullName) : RunxException.InvalidOut(FullName);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref int info, int size);

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(int fd, int operation);
}
