using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Runx;

internal static partial class RecordInput
{
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnix(string path, int flags);

    internal static FileStream Open(string path, bool strict)
    {
        if (!strict) return File.OpenRead(path);
        if (OperatingSystem.IsWindows())
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw RunxException.InvalidRecord("记录子项必须为普通文件");
            return File.OpenRead(path);
        }

        // O_NOFOLLOW、O_NONBLOCK、O_CLOEXEC 避免跟随末段链接或在具名管道上等待。
        int flags = OperatingSystem.IsMacOS() ? 0x100 | 4 | 0x1000000 : 0x20000 | 0x800 | 0x80000;
        int fd = OpenUnix(path, flags);
        if (fd < 0)
        {
            throw Marshal.GetLastPInvokeError() switch
            {
                2 or 20 => new FileNotFoundException(),
                1 or 13 => new UnauthorizedAccessException(),
                40 or 62 => RunxException.InvalidRecord("记录子项不能是符号链接"),
                _ => new IOException("无法打开记录子项"),
            };
        }
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        try
        {
            // RandomAccess 只支持可寻址的文件，拒绝管道、终端和其它不可寻址的句柄。
            _ = RandomAccess.GetLength(handle);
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
}
