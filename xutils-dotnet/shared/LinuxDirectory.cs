using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Unicode;

namespace XUtils.Cli;

/// <summary>只枚举调用方固定的 Linux 目录。每个非 UTF-8 名称返回一次 null，禁止用替换字符重开。</summary>
internal static partial class LinuxDirectory
{
    internal static IEnumerable<string?> Enumerate(string directory, bool includeDirectory)
    {
        nint stream;
        do { stream = opendir(directory); } while (stream == 0 && Marshal.GetLastPInvokeError() == 4);
        if (stream == 0) throw ReadError(Marshal.GetLastPInvokeError());
        try
        {
            while (true)
            {
                // SetLastError 使运行时在调用前清零 errno。只有空指针且 errno 为零才是正常结束。
                nint record = readdir64(stream);
                if (record == 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == 0) yield break;
                    if (error == 4) continue; // EINTR
                    throw ReadError(error);
                }
                string? entry = Decode(record, includeDirectory ? directory : null);
                if (entry != string.Empty) yield return entry;
            }
        }
        finally { closedir(stream); }
    }

    private static unsafe string? Decode(nint record, string? directory)
    {
        // Linux dirent64：ino64、off64、reclen、type 后是 NUL 结尾的名称。按记录长度取界，
        // 不把常见的 255 字节当成挂载文件系统的上限。下次 readdir64 前完成解码。
        const int nameOffset = 19;
        int size = (ushort)Marshal.ReadInt16(record, 16);
        if (size <= nameOffset) throw new IOException("目录项长度无效");
        ReadOnlySpan<byte> bytes = new((byte*)record + nameOffset, size - nameOffset);
        int length = bytes.IndexOf((byte)0);
        if (length <= 0) throw new IOException("目录项名称无效");
        bytes = bytes[..length];
        if (bytes.SequenceEqual("."u8) || bytes.SequenceEqual(".."u8)) return string.Empty;

        Span<char> chars = length <= 256 ? stackalloc char[256] : new char[length];
        if (Utf8.ToUtf16(bytes, chars, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
            return null;
        return directory is null ? new string(chars[..written]) : Path.Join(directory.AsSpan(), chars[..written]);
    }

    private static IOException ReadError(int error) => error is 2 or 20
        ? new DirectoryNotFoundException()
        : new IOException($"读取目录失败 (errno {error})");

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint opendir(string path);
    [LibraryImport("libc", SetLastError = true)]
    private static partial nint readdir64(nint stream);
    [LibraryImport("libc")]
    private static partial int closedir(nint stream);
}
