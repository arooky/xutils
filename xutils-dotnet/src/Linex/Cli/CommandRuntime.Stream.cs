using System.Buffers;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Linex;

internal static partial class CommandRuntime
{
    private const int BlockSize = 64 * 1024;

    // 一次调用串行读取。只共享原始字节的存储，计数器和有效字节范围属于单份文本。
    private sealed class FileBatch : IDisposable
    {
        private byte[]? buffer;
        internal byte[] Buffer => buffer ??= ArrayPool<byte>.Shared.Rent(BlockSize);
        internal HashSet<string> Seen { get; } = new(PathComparer);
        internal List<string> Entries { get; } = [];

        public void Dispose()
        {
            if (buffer is not null) ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>只读取一次。前缀探测按原始偏移计数，跨块暂存的 UTF-8 字节不重复探测。</summary>
    internal static Utf8Count? CountStream(Stream input, string path, bool checkBinary,
        int? longerThan, List<LongLineHit>? hits, bool textMetrics, byte[]? sharedBuffer = null)
    {
        byte[] buffer = sharedBuffer ?? ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            var counter = new LineCounter(path, longerThan, textMetrics);
            int remaining = 0;
            int prefix = checkBinary ? 8192 : 0;
            bool binary = false;
            int read;
            while ((read = input.Read(buffer, remaining, BlockSize - remaining)) != 0)
            {
                if (prefix > 0)
                {
                    binary |= LineCounter.HasNulPrefix(buffer.AsSpan(remaining, read), prefix);
                    prefix -= Math.Min(read, prefix);
                }
                // 与整份读取一样，I/O 失败先于二进制和解码错误。丢弃内容时仍读至 EOF。
                if (binary) continue;
                int count = remaining + read;
                remaining = counter.AppendUtf8(buffer.AsSpan(0, count));
                if (remaining > 0)
                    buffer.AsSpan(count - remaining, remaining).CopyTo(buffer);
            }
            return binary ? null : counter.Finish(remaining, hits);
        }
        finally
        {
            if (sharedBuffer is null) ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    // 重定向始终读取字节，避免控制台解码替换非法 UTF-8。真实 Windows 控制台和
    // Console.SetIn 提供已解码文本，保留其原 Unicode 输入语义。
    private static T ReadInput<T>(Func<Stream, T> read)
    {
        // 只写句柄有时能构造 FileStream，直到首次读取才会失败。
        try
        {
            using Stream input = !ReferenceEquals(Console.In, InitialIn)
                || (OperatingSystem.IsWindows() && !Console.IsInputRedirected)
                ? new MemoryStream(Encoding.UTF8.GetBytes(Console.In.ReadToEnd()), writable: false)
                : new FileStream(new SafeFileHandle(OperatingSystem.IsWindows()
                    ? GetInputStandardHandle(-10) : 0, ownsHandle: false), FileAccess.Read);
            return read(input);
        }
        catch (Exception error) when (error is ArgumentException or UnauthorizedAccessException)
        {
            throw new IOException("standard input cannot be read", error);
        }
    }
}
