using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Diffline;

internal static partial class CommandRuntime
{
    // 实际打开后核定同一句柄；保持原按侧严格解码和共享读/取消行为。
    private static byte[] ReadRegularBytes(string nativePath, string displayPath, CancellationToken token)
    {
        using FileStream input = OpenRegularInput(nativePath, displayPath);
        using var bytes = new MemoryStream();
        input.CopyToAsync(bytes, token).GetAwaiter().GetResult();
        return bytes.ToArray();
    }

    internal static FileStream OpenResponseFile(string path) => OpenRegularInput(path, path, followFinalLink: true);

    private static FileStream OpenRegularInput(string nativePath, string displayPath, bool followFinalLink = false)
    {
        SafeFileHandle handle = OpenValidated(nativePath, displayPath, followFinalLink);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                string? disabled = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING");
                if (disabled != "1" && !string.Equals(disabled, "true", StringComparison.OrdinalIgnoreCase))
                {
                    int rc;
                    do { rc = FLock(handle.DangerousGetHandle().ToInt32(), 1 | 4); }
                    while (rc < 0 && Marshal.GetLastPInvokeError() == 4);
                    if (rc < 0 && Marshal.GetLastPInvokeError() == (OperatingSystem.IsMacOS() ? 35 : 11))
                        throw new IOException("file is locked");
                }
            }
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    private static SafeFileHandle OpenValidated(string nativePath, string displayPath, bool followFinalLink)
    {
        SafeFileHandle handle;
        if (OperatingSystem.IsWindows())
        {
            // 业务文本拒绝最终链接；响应文件保留 SCL 的合法文件链接语义。
            handle = CreateFileW(ToExtendedWin32Path(Path.GetFullPath(nativePath)), 0x80000000u,
                1, IntPtr.Zero, OpenExisting, followFinalLink ? 0u : 0x00200000u, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError(); handle.Dispose();
                if (error == ErrorPipeBusy) throw DifflineException.NotAFile(displayPath);
                throw Win32ToIoException(error);
            }
        }
        else
        {
            bool arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
            int noFollow = followFinalLink ? 0 : OperatingSystem.IsMacOS() ? 0x100 : arm ? 0x8000 : 0x20000;
            int flags = OperatingSystem.IsMacOS() ? 0x4 | noFollow | 0x1000000
                : 0x800 | noFollow | 0x80000;
            int fd;
            do { fd = OpenNoFollow(nativePath, flags); } while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
            if (fd < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                // ENXIO对应Unix socket/不可作为文本打开的设备，保持非普通文件拒绝。
                if (error == (OperatingSystem.IsMacOS() ? 62 : 40) || error == 6)
                    throw DifflineException.NotAFile(displayPath);
                throw ErrnoToIoException(error);
            }
            handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if ((GetFileType(handle) & ~FileTypeRemote) != FileTypeDisk) throw DifflineException.NotAFile(displayPath);
                if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info)) throw Win32ToIoException(Marshal.GetLastPInvokeError());
                uint attr = info.FileAttributes;
                if ((attr & (0x400 | FileAttributeDevice)) != 0 || (attr & FileAttributeDirectory) != 0)
                    throw DifflineException.NotAFile(displayPath);
            }
            else if (HandleFileType(handle) != UnixRegular) throw DifflineException.NotAFile(displayPath);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static uint HandleFileType(SafeFileHandle handle)
    {
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                try
                {
                    if (Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, StatxType, buffer) == 0
                        && (unchecked((uint)Marshal.ReadInt32(buffer)) & StatxType) != 0)
                        return unchecked((ushort)Marshal.ReadInt16(buffer, 28)) & UnixTypeMask;
                }
                catch (EntryPointNotFoundException) { }
            }
            if (FStat(handle.DangerousGetHandle().ToInt32(), buffer) != 0) throw ErrnoToIoException(Marshal.GetLastPInvokeError());
            (int offset, int width) = UnixModeField();
            uint mode = width == 2 ? unchecked((ushort)Marshal.ReadInt16(buffer, offset)) : unchecked((uint)Marshal.ReadInt32(buffer, offset));
            return mode & UnixTypeMask;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenNoFollow(string path, int flags);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStat(int fd, IntPtr buffer);
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int FLock(int fd, int operation);
}
