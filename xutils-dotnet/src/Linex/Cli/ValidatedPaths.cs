using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Linex;

internal static partial class CommandRuntime
{
    // 文件与目录都在实际打开后核定同一句柄，不信任早先路径探测的类型。
    private static byte[] ReadRegularBytes(string nativePath, string displayPath)
    {
        using Stream input = OpenRegularInput(nativePath, displayPath, followLinks: false);
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal static Stream OpenResponseFile(string path) => OpenRegularInput(path, path, followLinks: true);

    private static Stream OpenRegularInput(string nativePath, string displayPath, bool followLinks, int bufferSize = 4096)
    {
        SafeFileHandle handle = OpenValidated(nativePath, displayPath, directory: false, followLinks);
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
            return new FileStream(handle, FileAccess.Read, bufferSize);
        }
        catch { handle.Dispose(); throw; }
    }

    /// <summary>祖先句柄随深度栈持有；Unix从自己拥有的fd别名枚举，Windows禁止更改/删除当前目录节点。</summary>
    private sealed class DirectoryPin : IDisposable
    {
        private readonly SafeFileHandle handle;
        internal string NativePath { get; }
        internal string DisplayPath { get; }
        internal DirectoryPin(string nativePath, string displayPath)
        {
            handle = OpenValidated(nativePath, displayPath, directory: true);
            DisplayPath = displayPath;
            NativePath = OperatingSystem.IsWindows() ? Path.GetFullPath(nativePath)
                : (OperatingSystem.IsLinux() ? "/proc/self/fd/" : "/dev/fd/") + handle.DangerousGetHandle().ToInt32();
        }
        public void Dispose() => handle.Dispose();
    }

    private static SafeFileHandle OpenValidated(string nativePath, string displayPath, bool directory, bool followLinks = false)
    {
        SafeFileHandle handle;
        if (OperatingSystem.IsWindows())
        {
            // OPEN_REPARSE_POINT直接打开节点；目录在深度栈内不共享写/删除，防止检验后被改成junction。
            handle = CreateFileW(ToExtendedWin32Path(nativePath), directory ? FileReadAttributes | 1u : 0x80000000u,
                1, IntPtr.Zero, OpenExisting, (directory ? FileFlagBackupSemantics : 0) | (followLinks ? 0 : 0x00200000u), IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError(); handle.Dispose();
                if (error == ErrorPipeBusy) throw LinexException.NotAFile(displayPath);
                throw Win32ToIoException(error);
            }
        }
        else
        {
            bool arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
            int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x1000000 : 0x800 | 0x80000;
            flags |= followLinks ? (OperatingSystem.IsMacOS() ? 0x20000 : 0x100)
                : (OperatingSystem.IsMacOS() ? 0x100 : arm ? 0x8000 : 0x20000);
            if (directory) flags |= OperatingSystem.IsMacOS() ? 0x100000 : arm ? 0x4000 : 0x10000;
            int fd;
            do { fd = OpenNoFollow(nativePath, flags); } while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
            if (fd < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                // ENXIO：Unix socket/不可打开设备没有文本读句柄；目录展开仍按原契约静默跳过。
                if (error == (OperatingSystem.IsMacOS() ? 62 : 40) || directory && error == 20 || !directory && error == 6)
                    throw LinexException.NotAFile(displayPath);
                throw ErrnoToIoException(error);
            }
            handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if ((GetFileType(handle) & ~FileTypeRemote) != FileTypeDisk) throw LinexException.NotAFile(displayPath);
                if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info)) throw Win32ToIoException(Marshal.GetLastPInvokeError());
                uint attr = info.FileAttributes;
                if ((attr & (0x400 | FileAttributeDevice)) != 0 || ((attr & FileAttributeDirectory) != 0) != directory)
                    throw LinexException.NotAFile(displayPath);
            }
            else if (HandleFileType(handle) != (directory ? 0x4000 : UnixRegular)) throw LinexException.NotAFile(displayPath);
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
