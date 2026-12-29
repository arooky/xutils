using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using XUtils.Cli;

namespace Newerx;

/// <summary>只获取元数据的节点。Win/Linux的属性和时间来自同一句柄，不打开文件内容、不加共享锁。</summary>
internal sealed partial class MetadataNode : IDisposable
{
    private readonly SafeFileHandle? handle;
    internal string FullPath { get; }
    internal FileAttributes Attributes { get; }
    internal bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    internal bool IsLink => (Attributes & FileAttributes.ReparsePoint) != 0;
    internal DateTime MtimeUtc { get; }

    private MetadataNode(SafeFileHandle? handle, string path, string? directoryOperand, bool resolveRoot)
    {
        this.handle = handle;
        FullPath = path;
        try
        {
            Attributes = handle is null ? File.GetAttributes(path) : File.GetAttributes(handle);
            if (directoryOperand is not null && !IsDirectory && !IsLink) throw NewerxException.NotFound(directoryOperand);
            if (resolveRoot && IsDirectory && !IsLink)
            {
                // 枚举也使用这个句柄。避免对含链接与 .. 的根再次按字面折叠，导致证据指向同名目录。
                FullPath = new DirectoryInfo(DescriptorPath).LinkTarget ?? throw NewerxException.NotFound(path);
            }
            MtimeUtc = DateTime.SpecifyKind(handle is null ? File.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(handle), DateTimeKind.Utc);
        }
        catch { handle?.Dispose(); throw; }
    }

    internal static MetadataNode Open(string path, bool enumerate = false, MetadataNode? parent = null, string? name = null)
    {
        try
        {
            string full = path;
            bool requireDirectory = false;
            if (parent is null)
            {
                // Linux 交由 openat 逐段解析。提前 GetFullPath 会吞掉链接或无效目录后的 ..。
                ArgumentException.ThrowIfNullOrEmpty(path);
                if (path.Contains('\0')) throw new ArgumentException("路径含 NUL", nameof(path));
                if (!OperatingSystem.IsLinux()) full = Path.GetFullPath(path);

                // 去掉末尾的分隔符和 Linux 的 /.，使 O_NOFOLLOW 作用于用户指定的末段。
                // 仍需检查目录约束，不能误把 regular/ 当成 regular。
                int end = full.Length, root = Path.GetPathRoot(full.AsSpan()).Length;
                while (end > root)
                {
                    if (Path.EndsInDirectorySeparator(full.AsSpan(0, end))) end--;
                    else if (OperatingSystem.IsLinux() && end >= 2 && full[end - 2] == '/' && full[end - 1] == '.') end--;
                    else break;
                }
                requireDirectory = end != full.Length;
                full = full[..end];
            }
            SafeFileHandle? opened = null;
            if (OperatingSystem.IsWindows())
            {
                // FILE_READ_ATTRIBUTES；目录枚举另需FILE_LIST_DIRECTORY。全共享，保留只读检查器的不加锁契约。
                uint access = 0x80u | (enumerate ? 1u : 0u);
                if (parent?.handle is not null)
                    opened = OpenRelative(parent.handle, name!, access, path);
                else
                {
                    string native = full.StartsWith("\\\\?\\", StringComparison.Ordinal) ? full
                        : full.StartsWith("\\\\", StringComparison.Ordinal) ? "\\\\?\\UNC\\" + full[2..] : "\\\\?\\" + full;
                    opened = CreateFileW(native, access, 7, 0, 3, 0x02200000, 0);
                    if (opened.IsInvalid) { int error = Marshal.GetLastPInvokeError(); opened.Dispose(); throw NativeError(path, error); }
                }
            }
            else if (OperatingSystem.IsLinux())
            {
                // O_PATH|O_NOFOLLOW|O_CLOEXEC：FIFO/socket/不可读内容文件都只取得元数据，不阻塞。
                int noFollow = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? 0x8000 : 0x20000;
                int fd = openat(parent?.handle is not null ? parent.handle.DangerousGetHandle().ToInt32() : -100,
                    parent is null ? full : name!, 0x200000 | noFollow | 0x80000);
                if (fd < 0) throw NativeError(path, Marshal.GetLastPInvokeError());
                opened = new SafeFileHandle(fd, ownsHandle: true);
            }
            return new MetadataNode(opened, full, requireDirectory ? path : null,
                OperatingSystem.IsLinux() && parent is null && enumerate);
        }
        catch (NewerxException) { throw; }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        { throw NewerxException.InvalidPath($"路径无效：'{path}'"); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw NewerxException.NotFound(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw NewerxException.PermissionDenied(path); }
    }

    private string DescriptorPath => $"/proc/self/fd/{handle!.DangerousGetHandle()}";

    internal List<string> Names()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsNames();
            if (OperatingSystem.IsLinux())
            {
                var names = new List<string>();
                foreach (string? name in LinuxDirectory.Enumerate(DescriptorPath, includeDirectory: false))
                {
                    if (name is null)
                        throw NewerxException.InvalidPath($"目录 '{FullPath}' 中有非 UTF-8 名称，无法比较整棵目录树。");
                    names.Add(name);
                }
                return names;
            }
            return Directory.EnumerateFileSystemEntries(FullPath).Select(Path.GetFileName).Select(name => name!).ToList();
        }
        catch (NewerxException) { throw; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw NewerxException.NotFound(FullPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw NewerxException.PermissionDenied(FullPath); }
    }

    private unsafe List<string> WindowsNames()
    {
        // 官方FILE_FULL_DIR_INFO，按当前目录句柄枚举；不依赖NTFS file-id或再次解析原目录路径。
        byte[] buffer = new byte[65536];
        var names = new List<string>();
        bool restart = true;
        fixed (byte* pointer = buffer)
        {
            while (true)
            {
                if (!GetFileInformationByHandleEx(handle!, restart ? 15 : 14, pointer, (uint)buffer.Length))
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == 18) break; // ERROR_NO_MORE_FILES
                    throw NativeError(FullPath, error);
                }
                restart = false;
                int offset = 0;
                while (true)
                {
                    if (offset > buffer.Length - 68) throw NewerxException.PermissionDenied(FullPath);
                    uint next = *(uint*)(pointer + offset);
                    uint length = *(uint*)(pointer + offset + 60);
                    if ((length & 1) != 0 || length > buffer.Length - offset - 68)
                        throw NewerxException.PermissionDenied(FullPath);
                    string name = new((char*)(pointer + offset + 68), 0, (int)length / 2);
                    if (name is not ("." or "..")) names.Add(name);
                    if (next == 0) break;
                    if (next < 68 || next > buffer.Length - offset) throw NewerxException.PermissionDenied(FullPath);
                    offset += (int)next;
                }
            }
        }
        return names;
    }

    private static unsafe SafeFileHandle OpenRelative(SafeFileHandle parent, string name, uint access, string display)
    {
        bool added = false;
        try
        {
            parent.DangerousAddRef(ref added);
            fixed (char* text = name)
            {
                var unicode = new UnicodeString { Length = checked((ushort)(name.Length * 2)), MaximumLength = checked((ushort)(name.Length * 2)), Buffer = (nint)text };
                var attributes = new ObjectAttributes { Length = (uint)sizeof(ObjectAttributes), RootDirectory = parent.DangerousGetHandle(), ObjectName = (nint)(&unicode) };
                // 后续按句柄读取/枚举使用同步API；明确SYNCHRONIZE和同步非alert打开，不能留下未决目录IO。
                int status = NtOpenFile(out SafeFileHandle child, access | 0x00100000, ref attributes, out _, 7, 0x00200020);
                if (status < 0) { child.Dispose(); throw NativeError(display, (int)RtlNtStatusToDosError(status)); }
                return child;
            }
        }
        finally { if (added) parent.DangerousRelease(); }
    }

    private static NewerxException NativeError(string path, int error)
    {
        bool windows = OperatingSystem.IsWindows();
        if (windows ? error is 2 or 3 : error is 2 or 20) return NewerxException.NotFound(path);
        if (windows ? error is 123 or 161 or 206 : error is 22 or 36) return NewerxException.InvalidPath($"路径无效：'{path}'");
        return NewerxException.PermissionDenied(path);
    }

    public void Dispose() => handle?.Dispose();
    [StructLayout(LayoutKind.Sequential)] private struct UnicodeString { internal ushort Length, MaximumLength; internal nint Buffer; }
    [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes { internal uint Length; internal nint RootDirectory, ObjectName; internal uint Attributes; internal nint SecurityDescriptor, SecurityQualityOfService; }
    [StructLayout(LayoutKind.Sequential)] private struct IoStatusBlock { internal nint Status; internal nuint Information; }
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, void* buffer, uint size);
    [LibraryImport("ntdll.dll")]
    private static partial int NtOpenFile(out SafeFileHandle file, uint access, ref ObjectAttributes attributes, out IoStatusBlock status, uint share, uint options);
    [LibraryImport("ntdll.dll")] private static partial uint RtlNtStatusToDosError(int status);
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int openat(int parent, string name, int flags);
}
