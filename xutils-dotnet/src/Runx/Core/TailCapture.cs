namespace Runx;

/// <summary>
/// 从已经打开的捕获流有界读取末尾字节（I/O）。
/// 调用方必须先 drain 并 flush。不按路径重新打开，也不把整个文件读入内存。
/// </summary>
internal static class TailCapture
{
    /// <summary>
    /// 读取 <paramref name="capture"/> 末尾至多 <paramref name="maxBytes"/> 个字节。
    /// 流必须可搜索、可读取（捕获文件句柄）。返回数组长度等于实际保留量，额外内存 O(N)。
    /// </summary>
    internal static byte[] Read(Stream capture, int maxBytes)
    {
        long length = capture.Length;
        if (length <= 0 || maxBytes <= 0)
        {
            return [];
        }

        int take = (int)Math.Min(length, maxBytes);
        capture.Seek(length - take, SeekOrigin.Begin);
        byte[] buffer = new byte[take];
        capture.ReadExactly(buffer);
        return buffer;
    }
}
