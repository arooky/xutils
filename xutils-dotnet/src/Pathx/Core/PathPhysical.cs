using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pathx;

/// <summary>
/// 物理路径解析与文件身份比较（设计文档 §2.3 resolve / same --physical，§7 实现要点）。
/// 本类是 pathx 中唯一触碰文件系统的部分，与词法核心（PathLexical）完全隔离。
/// .NET API 优先（FileSystemInfo.LinkTarget / File.GetAttributes）；Windows 真实大小写、
/// 8.3 短名展开与 FileID 用源生成 P/Invoke（LibraryImport，无反射，AOT 兼容）。
/// </summary>
public static partial class PathPhysical
{
    /// <summary>符号链接跟随上限，超出即判定为循环（symlink_loop，退出码 3）。</summary>
    private const int MaxLinkHops = 40;

    /// <summary>物理解析（resolve）：跟随符号链接/junction，还原真实大小写并展开 8.3 短名。</summary>
    public static ResolveResult Resolve(string input, bool logical)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        // 默认行协议可携带 NUL，但本机文件系统路径不能包含它；在任何探测前按既定无效路径映射。
        if (input.Contains('\0'))
        {
            throw PathxException.InvalidPath("path contains NUL");
        }
        char sep = PathLexical.NativeSeparator;
        PathStyle style = PathLexical.NativeStyle;
        string cwd = Environment.CurrentDirectory;
        // 输入带 \\?\ 前缀时输出保留前缀；输入不带时输出不添加（§2.3）
        bool keepPrefix = input.StartsWith(@"\\?\", StringComparison.Ordinal);

        // is_symlink 描述输入路径本身（末端组件，绝对化后、解析前）是否为链接
        bool isSymlink = IsLink(PathLexical.Absolute(input, style, cwd, style, sep));

        string walked = Walk(input, logical, style, cwd, sep);
        string resolved = RealPath(walked, keepPrefix);
        return new ResolveResult(input, resolved, logical ? "logical" : "physical", isSymlink);
    }

    /// <summary>
    /// 物理同一性比较（same --physical）：两路径各自按 resolve 的 -P 语义解析后比较文件真实身份
    /// （Windows：volume serial + FileID；POSIX：st_dev + st_ino），硬链接同 inode 判相同。
    /// 无法取得身份信息时回退为比较解析后路径字符串（按平台默认大小写规则）。
    /// </summary>
    public static SameResult SamePhysical(string a, string b)
    {
        string resolvedA = Resolve(a, logical: false).Resolved;
        string resolvedB = Resolve(b, logical: false).Resolved;
        FileIdentity? idA = TryGetIdentity(resolvedA);
        FileIdentity? idB = TryGetIdentity(resolvedB);
        bool same = idA is not null && idB is not null
            ? idA.Value == idB.Value
            : string.Equals(resolvedA, resolvedB, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
        // 物理模式按身份比较，大小写选项无意义 → ignore_case 固定为 null（§2.3 schema）
        return new SameResult(a, b, "physical", null, same, resolvedA, resolvedB);
    }

    // ---- 逐组件解析 ----

    /// <summary>
    /// 逐组件解析出完全解析的物理路径。
    /// -P（默认）：先逐组件解析符号链接，后折叠 ..（.. 作用于链接目标的父目录）；
    /// -L：先词法折叠 ..，后对结果整体解析符号链接（.. 作用于链接本身所在目录）。
    /// </summary>
    private static string Walk(string input, bool logical, PathStyle style, string cwd, char sep)
    {
        bool posix = style == PathStyle.Unix;
        var pending = new LinkedList<string>();
        string current;

        if (logical)
        {
            // -L：词法折叠后已无 ..，剩余段序列直接逐组件解析链接
            string abs = PathLexical.Absolute(input, style, cwd, style, sep);
            var (absRoot, absRest) = PathLexical.SplitRoot(abs, posix);
            current = RootOf(absRoot, input, sep);
            Append(pending, absRest, posix);
        }
        else
        {
            var (inRoot, inRest) = PathLexical.SplitRoot(input, posix);
            if (inRoot is not null)
            {
                current = RootOf(inRoot, input, sep);
                Append(pending, inRest, posix);
            }
            else
            {
                // 相对路径先基于 cwd 绝对化（cwd 自身按本机规则解析并折叠）
                var (cwdRoot, cwdParts) = PathLexical.AbsoluteParts(".", style, cwd, style);
                current = PathLexical.Render(cwdRoot, cwdParts, sep);
                Append(pending, inRest, posix);
            }
        }

        string root = RootPrefixOf(current, posix, sep);
        int hops = 0;
        while (pending.First is { } head)
        {
            pending.RemoveFirst();
            string segment = head.Value;
            if (segment is "" or ".")
            {
                continue;
            }
            if (segment == "..")
            {
                current = ParentOf(current, root, sep);
                continue;
            }

            string candidate = Combine(current, segment, sep);
            FileAttributes attributes = AttributesOrThrow(candidate);
            string? target = (attributes & FileAttributes.ReparsePoint) != 0 ? LinkTargetOf(candidate) : null;
            if (target is null)
            {
                current = candidate;
                continue;
            }
            if (++hops > MaxLinkHops)
            {
                throw PathxException.SymlinkLoop(input);
            }
            var (targetRoot, targetRest) = PathLexical.SplitRoot(target, posix);
            if (targetRoot is not null)
            {
                // 绝对链接目标：换根重新开始；相对目标则基于链接所在目录（current 保持不变）
                current = PathLexical.NormalizeRootSeparators(targetRoot, sep);
                root = current;
                Prepend(pending, targetRest, posix);
            }
            else
            {
                Prepend(pending, target, posix);
            }
        }

        // 全链路（含最终目标）必须存在：对齐 GNU realpath -e 的严格语义（§2.3 边界用例）
        AttributesOrThrow(current);
        return current;
    }

    private static string RootOf(string? root, string input, char sep)
        => root is null
            ? throw PathxException.InvalidPath($"cannot absolutize path '{input}'")
            : PathLexical.NormalizeRootSeparators(root, sep);

    /// <summary>取绝对路径的根前缀，作为 .. 吸收的边界。</summary>
    private static string RootPrefixOf(string absolute, bool posix, char sep)
    {
        var (root, _) = PathLexical.SplitRoot(absolute, posix);
        return root is null ? absolute : PathLexical.NormalizeRootSeparators(root, sep);
    }

    /// <summary>.. 弹出末段；根之上的 .. 吸收（与词法核心同规则）。</summary>
    private static string ParentOf(string current, string root, char sep)
    {
        if (current.Length <= root.Length)
        {
            return root;
        }
        int lastSep = current.LastIndexOf(sep);
        if (lastSep < root.Length)
        {
            return root;
        }
        string parent = current[..lastSep];
        return parent.Length < root.Length ? root : parent;
    }

    private static string Combine(string current, string segment, char sep)
        => current[^1] == sep ? current + segment : current + sep + segment;

    private static void Append(LinkedList<string> queue, string rest, bool posix)
    {
        foreach (string segment in Segments(rest, posix))
        {
            queue.AddLast(segment);
        }
    }

    private static void Prepend(LinkedList<string> queue, string rest, bool posix)
    {
        string[] segments = Segments(rest, posix);
        for (int i = segments.Length - 1; i >= 0; i--)
        {
            queue.AddFirst(segments[i]);
        }
    }

    private static string[] Segments(string rest, bool posix)
        => posix ? rest.Split('/') : rest.Split('/', '\\');

    // ---- 文件系统探测（错误映射见 §4.3） ----

    /// <summary>
    /// 读取属性并映射错误：不存在 → not_found（4），无权访问 → permission_denied（5）。
    /// 不跟随链接（链接自身的 ReparsePoint 属性可见），故悬空链接也能被识别后再报其目标不存在。
    /// </summary>
    private static FileAttributes AttributesOrThrow(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            throw PathxException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw PathxException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw PathxException.PermissionDenied(path);
        }
        catch (IOException)
        {
            throw PathxException.NotFound(path);
        }
    }

    /// <summary>末端组件是否为符号链接/junction（不存在或无权访问时视为否，由后续解析报告错误）。</summary>
    private static bool IsLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 && LinkTargetOf(path) is not null;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>链接目标（非链接或非符号链接型 reparse point 时为 null）。</summary>
    private static string? LinkTargetOf(string path)
    {
        string? target = new FileInfo(path).LinkTarget ?? new DirectoryInfo(path).LinkTarget;
        // junction 的原始目标可能带 \??\ 设备前缀
        return target is not null && target.StartsWith(@"\??\", StringComparison.Ordinal)
            ? target[4..]
            : target;
    }

    // ---- Windows 真实大小写 / 8.3 短名展开 ----

    /// <summary>
    /// Windows：用 GetFinalPathNameByHandle 一次性得到真实大小写与长文件名（8.3 短名展开）；
    /// 其他平台路径本就大小写真实，原样返回。
    /// </summary>
    private static string RealPath(string path, bool keepPrefix)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }
        string? finalPath = TryGetFinalPathName(path);
        if (finalPath is null)
        {
            return path; // 取不到（如特殊文件系统）则退回逐组件解析结果
        }
        if (keepPrefix)
        {
            return finalPath;
        }
        if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + finalPath[8..];
        }
        if (finalPath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            string bare = finalPath[4..];
            return bare.Length == 2 && bare[1] == ':' ? bare + '\\' : bare;
        }
        return finalPath;
    }

    private static unsafe string? TryGetFinalPathName(string path)
    {
        using SafeFileHandle handle = OpenMetadataHandle(path);
        char[] buffer = new char[512];
        uint length;
        fixed (char* pointer = buffer)
        {
            length = GetFinalPathNameByHandleW(handle, pointer, (uint)buffer.Length, VolumeNameDos);
        }
        if (length == 0)
        {
            return null;
        }
        if (length >= buffer.Length)
        {
            buffer = new char[length + 1];
            fixed (char* pointer = buffer)
            {
                length = GetFinalPathNameByHandleW(handle, pointer, (uint)buffer.Length, VolumeNameDos);
            }
            if (length == 0 || length >= buffer.Length)
            {
                return null;
            }
        }
        return new string(buffer, 0, (int)length);
    }

    // ---- 文件真实身份 ----

    /// <summary>文件真实身份：Windows 为 volume serial + FileID，POSIX 为 st_dev + st_ino。</summary>
    private readonly record struct FileIdentity(ulong Volume, ulong Index);

    private static FileIdentity? TryGetIdentity(string path)
        => OperatingSystem.IsWindows() ? TryGetWindowsIdentity(path) : TryGetUnixIdentity(path);

    private static FileIdentity? TryGetWindowsIdentity(string path)
    {
        using SafeFileHandle handle = OpenMetadataHandle(path);
        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
        {
            return null;
        }
        ulong index = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        return new FileIdentity(info.VolumeSerialNumber, index);
    }

    /// <summary>
    /// POSIX：libc stat 的 st_dev / st_ino（Linux 均为 8 字节；macOS 的 st_dev 为 4 字节，
    /// 两者 st_ino 同在偏移 8）。符号无法解析或调用失败时返回 null，由调用方回退为路径字符串比较。
    /// </summary>
    private static unsafe FileIdentity? TryGetUnixIdentity(string path)
    {
        try
        {
            byte[] buffer = new byte[512];
            int rc;
            fixed (byte* pointer = buffer)
            {
                rc = Stat(path, pointer);
            }
            if (rc != 0)
            {
                return null;
            }
            ulong device = OperatingSystem.IsMacOS()
                ? BitConverter.ToUInt32(buffer, 0)
                : BitConverter.ToUInt64(buffer, 0);
            return new FileIdentity(device, BitConverter.ToUInt64(buffer, 8));
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    // ---- P/Invoke（LibraryImport 源生成，无反射，AOT 兼容） ----

    private const uint FileShareAll = 0x00000007;          // READ | WRITE | DELETE
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000; // 允许打开目录句柄
    private const uint VolumeNameDos = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;

    /// <summary>以“仅查询元数据”的方式打开句柄（dwDesiredAccess=0），失败即按 §4.3 映射错误。</summary>
    private static SafeFileHandle OpenMetadataHandle(string path)
    {
        SafeFileHandle handle = CreateFileW(
            path, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (!handle.IsInvalid)
        {
            return handle;
        }
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw error switch
        {
            ErrorAccessDenied => PathxException.PermissionDenied(path),
            ErrorFileNotFound or ErrorPathNotFound => PathxException.NotFound(path),
            _ => PathxException.NotFound(path),
        };
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandleW(
        SafeFileHandle file, char* filePath, uint filePathLength, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    [LibraryImport("libc", EntryPoint = "stat", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int Stat(string path, byte* statBuffer);

    /// <summary>BY_HANDLE_FILE_INFORMATION（仅取卷序列号与文件索引；其余字段占位保持布局）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
