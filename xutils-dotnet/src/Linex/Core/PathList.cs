using System.Text;
using System.Text.Unicode;

namespace Linex;

internal static class PathList
{
    // 本方法不使用 yield，返回前已校验整份输入。无效编码优先于分隔错误和文件错误。
    internal static IEnumerable<string> Decode(byte[] bytes, string source)
    {
        if (bytes.Length == 0) return [];
        if (!Utf8.IsValid(bytes)) throw LinexException.InvalidEncoding(source);
        if (bytes[^1] != 0) throw LinexException.InvalidPath("路径清单的末项缺少 NUL 终止符。");
        if (bytes[0] == 0 || bytes.AsSpan().IndexOf("\0\0"u8) >= 0)
            throw LinexException.InvalidPath("路径清单包含空项。");
        return Enumerate(bytes);
    }

    private static IEnumerable<string> Enumerate(byte[] bytes)
    {
        // UTF-8 多字节序列不含 NUL。只在已验证的私有字节数组上逐项解码，不重新打开清单。
        int start = 0;
        while (start < bytes.Length)
        {
            int end = Array.IndexOf(bytes, (byte)0, start);
            yield return Encoding.UTF8.GetString(bytes, start, end - start);
            start = end + 1;
        }
    }
}
