using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kvx;

internal static partial class CommandRuntime
{
    /// <summary>预探测只保留旧错误优先级，真正读取之前再核定同一句柄，不信任路径两次打开间的类型。</summary>
    private static FileStream OpenVerifiedFile(string path)
    {
        SafeFileHandle handle;
        if (OperatingSystem.IsWindows())
        {
            handle = CreateFileW(ToExtendedWin32Path(path), 0x80000000, 1, IntPtr.Zero,
                OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                if (error == ErrorPipeBusy) throw KvxException.NotAFile(path);
                throw Win32ToIoException(error);
            }
        }
        else
        {
            // O_NONBLOCK | O_NOCTTY | O_CLOEXEC；只读为0，不在FIFO上等写端。
            int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x20000 | 0x1000000 : 0x800 | 0x100 | 0x80000;
            int fd;
            do { fd = Open(path, flags); } while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
            if (fd < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error is 6 or 19) throw KvxException.NotAFile(path); // ENXIO/ENODEV，socket/设备拒绝打开
                throw ErrnoToIoException(error);
            }
            handle = new SafeFileHandle((IntPtr)fd, true);
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if ((GetFileType(handle) & ~FileTypeRemote) != FileTypeDisk) throw KvxException.NotAFile(path);
                if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
                    throw Win32ToIoException(Marshal.GetLastPInvokeError());
                if ((info.FileAttributes & (FileAttributeDirectory | FileAttributeDevice)) != 0)
                    throw KvxException.NotAFile(path);
            }
            else
            {
                IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
                try
                {
                    if (FStat(handle.DangerousGetHandle().ToInt32(), buffer) != 0)
                        throw ErrnoToIoException(Marshal.GetLastPInvokeError());
                    (int offset, int width) = UnixModeField();
                    uint mode = width == 2 ? unchecked((ushort)Marshal.ReadInt16(buffer, offset)) : unchecked((uint)Marshal.ReadInt32(buffer, offset));
                    if ((mode & UnixTypeMask) != UnixRegular) throw KvxException.NotAFile(path);
                }
                finally { Marshal.FreeHGlobal(buffer); }
                bool disabled = AppContext.TryGetSwitch("System.IO.DisableFileLocking", out bool setting)
                    ? setting : Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING") is string value
                        && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
                if (!disabled)
                {
                    int rc;
                    do { rc = FLock(handle.DangerousGetHandle().ToInt32(), 1 | 4); } // LOCK_SH | LOCK_NB
                    while (rc < 0 && Marshal.GetLastPInvokeError() == 4);
                    if (rc < 0 && Marshal.GetLastPInvokeError() == (OperatingSystem.IsMacOS() ? 35 : 11))
                        throw new IOException("file is locked");
                }
            }
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStat(int fd, IntPtr buffer);
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int FLock(int fd, int operation);
}
