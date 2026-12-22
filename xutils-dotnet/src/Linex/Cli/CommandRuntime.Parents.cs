using System.Runtime.InteropServices;
using System.Text;

namespace Linex;

internal static partial class CommandRuntime
{
    private static readonly UTF8Encoding StrictPath = new(false, true);

    /// <summary>
    /// Unix 先进入链接目标再处理 ..。只解析截至最后一个 .. 的前缀，避免 BCL 在属性
    /// 预检和去重时提前折叠。尾部原样保留，最终链接仍由属性探测和打开的句柄复核。
    /// </summary>
    internal static unsafe string ResolveParentPrefix(string path)
    {
        if (OperatingSystem.IsWindows()) return path;
        int start = path.EndsWith("/..", StringComparison.Ordinal)
            ? path.Length - 3 : path.LastIndexOf("/../", StringComparison.Ordinal);
        if (start < 0) return path;
        if (path.Contains('\0')) throw new ArgumentException("路径含 NUL", nameof(path));
        int end = start + 3;
        IntPtr pointer = RealPath(path[..end], IntPtr.Zero);
        if (pointer == IntPtr.Zero) throw ErrnoToIoException(Marshal.GetLastPInvokeError());
        try
        {
            string parent = StrictPath.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)pointer));
            return end == path.Length ? parent : parent.TrimEnd('/') + path[end..];
        }
        finally { FreePath(pointer); }
    }

    [LibraryImport("libc", EntryPoint = "realpath", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr RealPath(string path, IntPtr resolved);

    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void FreePath(IntPtr path);
}
