using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Runx;

/// <summary>固定输出目录，独占创建本次记录，保留所有同名目录项及链接目标。</summary>
internal sealed partial class OutputDirectory : IDisposable
{
    private readonly List<SafeFileHandle> directories = [];
    internal string FullName { get; }
    private int DirectoryFd => directories[^1].DangerousGetHandle().ToInt32();

    private OutputDirectory(string path) => FullName = Path.GetFullPath(path);

    internal static OutputDirectory Open(string path, bool create = false)
    {
        var result = new OutputDirectory(path);
        try
        {
            // FullName 仅用于最终名字和诊断。原始的 link/..、file/.. 也必须逐段打开。
            // 保留盘符相对路径的基准目录，UNC 与设备路径沿用系统对根的解析。
            string givenRoot = Path.GetPathRoot(path)!;
            string absolute = Path.IsPathFullyQualified(path) ? path
                : Path.Join(Path.GetFullPath(givenRoot + "."), path[givenRoot.Length..]);
            string root = Path.GetPathRoot(absolute)!;
            result.OpenDirectory(root, create: false);
            string current = root;
            string[] parts = absolute[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            int lastParent = Array.LastIndexOf(parts, "..");
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part == ".") continue;
                if (part == "..")
                {
                    if (result.directories.Count > 1)
                    {
                        result.directories[^1].Dispose();
                        result.directories.RemoveAt(result.directories.Count - 1);
                        if (OperatingSystem.IsWindows()) current = Path.GetDirectoryName(current)!;
                    }
                    continue;
                }
                if (OperatingSystem.IsWindows()) current = Path.Combine(current, part);
                // 只创建最后一个 .. 之后的目录，非法前缀不能留下临时层级。
                result.OpenDirectory(OperatingSystem.IsWindows() ? current : part, create && i > lastParent);
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private void OpenDirectory(string name, bool create)
    {
        if (OperatingSystem.IsWindows())
        {
            // 每个祖先都禁止共享删除；打开末段本身后从句柄确认非重解析目录。
            SafeFileHandle handle = CreateFile(name, 1, 3, 0, 3, 0x02200000, 0);
            if (handle.IsInvalid && Marshal.GetLastPInvokeError() is 2 or 3 && create)
            {
                handle.Dispose();
                Directory.CreateDirectory(name);
                handle = CreateFile(name, 1, 3, 0, 3, 0x02200000, 0);
            }
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw Error(error);
            }
            directories.Add(handle);
            FileAttributes attrs = File.GetAttributes(handle);
            if ((attrs & FileAttributes.Directory) == 0 || (attrs & FileAttributes.ReparsePoint) != 0)
                throw RunxException.InvalidOut(FullName);
            return;
        }

        int parent = directories.Count == 0 ? -100 : DirectoryFd;
        // Darwin 与 Linux 的 O_DIRECTORY/O_NOFOLLOW/O_CLOEXEC 不同。
        int flags = OperatingSystem.IsMacOS() ? 0x100000 | 0x100 | 0x1000000 : 0x10000 | 0x20000 | 0x80000;
        int fd = OpenAt(parent, name, flags, 0);
        if (fd < 0 && Marshal.GetLastPInvokeError() == 2 && create)
        {
            if (MkdirAt(parent, name, 0x1ff) != 0 && Marshal.GetLastPInvokeError() != 17)
                throw Error(Marshal.GetLastPInvokeError());
            fd = OpenAt(parent, name, flags, 0);
        }
        if (fd < 0) throw Error(Marshal.GetLastPInvokeError());
        directories.Add(new SafeFileHandle(fd, ownsHandle: true));
    }

    internal FileStream CreateCapture(string name)
    {
        // 直接创建最终名字。部分挂载盘上，重命名已打开的文件会使原句柄无法查询长度。
        try { return CreateNew(name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (EntryExists(name)) throw RunxException.OutputConflict(name);
            throw;
        }
    }

    internal string TemporaryName() => ".runx-" + Guid.NewGuid().ToString("N") + ".tmp";

    internal FileStream CreateNew(string name)
    {
        if (OperatingSystem.IsWindows())
            return new FileStream(Path.Combine(FullName, name), FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.Read, 4096, FileOptions.None);
        // O_RDWR|O_CREAT|O_EXCL|O_NOFOLLOW|O_CLOEXEC；0600 不向其他身份暴露捕获秘密。
        int flags = OperatingSystem.IsMacOS() ? 2 | 0x200 | 0x800 | 0x100 | 0x1000000
            : 2 | 0x40 | 0x80 | 0x20000 | 0x80000;
        int fd = OpenAt(DirectoryFd, name, flags, 0x180);
        if (fd < 0) throw Error(Marshal.GetLastPInvokeError());
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        try { return new FileStream(handle, FileAccess.ReadWrite); }
        catch { handle.Dispose(); throw; }
    }

    internal void PublishRecord(string source)
    {
        // 即使命令执行期间出现同名项也不覆盖。Unix 将已刷盘的草稿链接到最终名字，
        // 再由调用方清理草稿名。部分挂载盘不支持 renameat2(RENAME_NOREPLACE)。
        if (OperatingSystem.IsWindows())
            File.Move(Path.Combine(FullName, source), Path.Combine(FullName, RunRecord.FileName));
        else if (LinkAt(DirectoryFd, source, DirectoryFd, RunRecord.FileName, 0) != 0)
            throw Error(Marshal.GetLastPInvokeError());
    }

    internal void DeleteTemporary(string name)
    {
        try
        {
            if (OperatingSystem.IsWindows()) File.Delete(Path.Combine(FullName, name));
            else UnlinkAt(DirectoryFd, name, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private Exception Error(int error) => error switch
    {
        1 or 13 when !OperatingSystem.IsWindows() => new UnauthorizedAccessException(FullName),
        5 when OperatingSystem.IsWindows() => new UnauthorizedAccessException(FullName),
        2 or 3 when OperatingSystem.IsWindows() => RunxException.InvalidOut(FullName),
        2 or 20 or 40 or 62 when !OperatingSystem.IsWindows() => RunxException.InvalidOut(FullName),
        _ => new IOException($"输出目录读写失败（系统错误 {error}）"),
    };

    public void Dispose()
    {
        marker?.Dispose();
        for (int i = directories.Count - 1; i >= 0; i--) directories[i].Dispose();
        directories.Clear();
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int parent, string path, int flags, uint mode);
    [LibraryImport("libc", EntryPoint = "mkdirat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MkdirAt(int parent, string path, uint mode);
    [LibraryImport("libc", EntryPoint = "linkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinkAt(int oldParent, string source, int newParent, string target, int flags);
    [LibraryImport("libc", EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int UnlinkAt(int parent, string path, int flags);
}
