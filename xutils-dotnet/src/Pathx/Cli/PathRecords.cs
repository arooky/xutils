using System.Text;

namespace Pathx;

/// <summary>先分帧再解码，避免解码器预读时连带丢掉坏记录两侧的合法路径。</summary>
internal static class PathRecords
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // null 只表示编码错误。空字符串和字面 U+FFFD 都是合法的输入记录。
    internal static IEnumerable<string?> Read(Stream input, bool read0)
    {
        byte[] buffer = new byte[16384];
        using var pending = new MemoryStream();
        bool skipLf = false;
        int count;
        while ((count = input.Read(buffer)) != 0)
        {
            int start = 0;
            for (int i = 0; i < count; i++)
            {
                byte b = buffer[i];
                if (skipLf)
                {
                    skipLf = false;
                    if (b == '\n')
                    {
                        start = i + 1;
                        continue;
                    }
                }
                if (read0 ? b != 0 : b != '\r' && b != '\n') continue;
                skipLf = !read0 && b == '\r';
                if (pending.Length == 0)
                {
                    yield return Decode(buffer, start, i - start);
                }
                else
                {
                    pending.Write(buffer, start, i - start);
                    yield return Decode(pending.GetBuffer(), 0, checked((int)pending.Length));
                    pending.SetLength(0);
                }
                start = i + 1;
            }
            pending.Write(buffer, start, count - start);
        }
        if (pending.Length != 0) yield return Decode(pending.GetBuffer(), 0, checked((int)pending.Length));
    }

    private static string? Decode(byte[] bytes, int start, int count)
    {
        try { return Utf8.GetString(bytes, start, count); }
        catch (DecoderFallbackException) { return null; }
    }
}
