using System.Text;

namespace Pathx;

/// <summary>
/// file URI 互转（设计文档 §2.3 uri；RFC 8089 + RFC 3986）。
/// 纯词法：encode 方向的相对路径绝对化需要 cwd（由调用方传入），但不验证存在性。
/// 编解码规则在文档中已定死，不依赖 System.Uri 的平台相关行为。
/// </summary>
public static class PathUri
{
    /// <summary>RFC 3986 非保留字符（ALPHA / DIGIT / -._~）之外一律百分号编码。</summary>
    private static bool IsUnreserved(byte b)
        => char.IsAsciiLetterOrDigit((char)b) || b is (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~';

    /// <summary>正向：路径 → file URI。相对路径先基于 basePath 绝对化，再词法规范化。</summary>
    public static UriResult Encode(string input, string basePath, PathStyle baseStyle)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        var (root, parts) = PathLexical.AbsoluteParts(input, PathStyle.Auto, basePath, baseStyle);
        if (root is null)
        {
            throw PathxException.InvalidPath($"cannot absolutize path '{input}' for URI encoding");
        }

        // \\?\ 前缀去掉后按其内层结构处理（\\?\UNC\server\share 视为 UNC，\\?\C:\ 视为盘符）
        string bare = root;
        if (bare.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            string after = bare[4..];
            bare = after.StartsWith("UNC", StringComparison.OrdinalIgnoreCase)
                ? @"\\" + (after.Length > 3 ? after[4..] : "")
                : after;
        }

        string uri;
        if (bare.Length >= 2 && PathLexical.IsSep(bare[0]) && PathLexical.IsSep(bare[1]))
        {
            // UNC：server 进入 authority 位，share 成为路径首段
            string[] hostAndShare = bare[2..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            string host = hostAndShare.Length > 0 ? EncodeComponent(hostAndShare[0]) : "";
            List<string> segments = [.. hostAndShare.Skip(1), .. parts];
            uri = $"file://{host}/{JoinEncoded(segments)}";
        }
        else if (bare.Length >= 2 && bare[1] == ':')
        {
            // 盘符：file:///D:/x（盘符大小写保留，冒号不编码，RFC 8089 习惯形式）
            uri = $"file:///{bare[0]}:/{JoinEncoded(parts)}";
        }
        else
        {
            // Unix 绝对：file:///a/b
            uri = $"file:///{JoinEncoded(parts)}";
        }
        return new UriResult(input, "encode", uri, null);
    }

    /// <summary>反向：file URI → 路径。仅接受 file: scheme（大小写不敏感）。</summary>
    public static UriResult Decode(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("uri is empty");
        }
        int colon = input.IndexOf(':');
        if (colon < 0 || !input[..colon].Equals("file", StringComparison.OrdinalIgnoreCase))
        {
            throw PathxException.NotFileUri($"not a file URI: '{input}'");
        }
        string rest = input[(colon + 1)..];
        if (rest.AsSpan().IndexOfAny('?', '#') >= 0)
        {
            throw PathxException.InvalidUri($"file URI must not carry query or fragment: '{input}'");
        }

        string authority = "";
        string path;
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            string afterSlashes = rest[2..];
            int slash = afterSlashes.IndexOf('/');
            authority = slash < 0 ? afterSlashes : afterSlashes[..slash];
            path = slash < 0 ? "" : afterSlashes[slash..];
        }
        else if (rest.StartsWith('/'))
        {
            path = rest; // RFC 8089 的单斜杠形式 file:/D:/x
        }
        else
        {
            throw PathxException.InvalidUri($"not an absolute file URI: '{input}'");
        }

        List<string> segments = [];
        foreach (string raw in path.Split('/'))
        {
            if (raw.Length > 0)
            {
                segments.Add(PercentDecode(raw, input));
            }
        }

        // authority 为空或 localhost → 本机路径；其他 authority → UNC
        if (authority.Length > 0 && !authority.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            string host = PercentDecode(authority, input);
            string uncTail = segments.Count == 0 ? "" : "\\" + string.Join('\\', segments);
            return new UriResult(input, "decode", null, $@"\\{host}{uncTail}");
        }
        if (segments.Count > 0 && IsDriveSegment(segments[0], out char letter))
        {
            // 盘符形式（含古体竖线 file:///d|/x）：输出分隔符为 \
            string driveTail = segments.Count == 1 ? "" : string.Join('\\', segments.Skip(1));
            return new UriResult(input, "decode", null, $@"{letter}:\{driveTail}");
        }
        return new UriResult(input, "decode", null, "/" + string.Join('/', segments));
    }

    /// <summary>盘符段识别：`D:` 与古体竖线形式 `d|`。</summary>
    private static bool IsDriveSegment(string segment, out char letter)
    {
        if (segment.Length == 2 && char.IsAsciiLetter(segment[0]) && segment[1] is ':' or '|')
        {
            letter = segment[0];
            return true;
        }
        letter = '\0';
        return false;
    }

    private static string JoinEncoded(IEnumerable<string> segments)
        => string.Join('/', segments.Select(EncodeComponent));

    /// <summary>
    /// 单个路径段的百分号编码：非 ASCII 先 UTF-8 字节化再逐字节编码（测 → %E6%B5%8B）；
    /// 空格 → %20（不用 +）；十六进制大写。
    /// </summary>
    private static string EncodeComponent(string segment)
    {
        var sb = new StringBuilder(segment.Length);
        foreach (byte b in Encoding.UTF8.GetBytes(segment))
        {
            if (IsUnreserved(b))
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append($"%{b:X2}");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// 单个路径段的百分号解码：非法序列（%ZZ、截断的 %E6）、非法 UTF-8 或解码后含 NUL → invalid_uri。
    /// 逐段解码保证 %2F 不会退化为分隔符。
    /// </summary>
    private static string PercentDecode(string segment, string original)
    {
        List<byte> bytes = new(segment.Length);
        var literal = new StringBuilder();
        for (int i = 0; i < segment.Length; i++)
        {
            if (segment[i] != '%')
            {
                literal.Append(segment[i]);
                continue;
            }
            if (i + 2 >= segment.Length
                || !TryHex(segment[i + 1], out int high) || !TryHex(segment[i + 2], out int low))
            {
                throw PathxException.InvalidUri($"invalid percent-encoding in '{original}'");
            }
            Flush(literal, bytes);
            bytes.Add((byte)((high << 4) | low));
            i += 2;
        }
        Flush(literal, bytes);

        string decoded;
        try
        {
            decoded = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString([.. bytes]);
        }
        catch (ArgumentException)
        {
            throw PathxException.InvalidUri($"invalid UTF-8 percent-encoding in '{original}'");
        }
        if (decoded.Contains('\0'))
        {
            throw PathxException.InvalidUri($"decoded path contains NUL: '{original}'");
        }
        return decoded;

        // 字面量段整体 UTF-8 字节化（正确处理代理对）
        static void Flush(StringBuilder literal, List<byte> bytes)
        {
            if (literal.Length > 0)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(literal.ToString()));
                literal.Clear();
            }
        }
    }

    private static bool TryHex(char c, out int value)
    {
        value = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
        return value >= 0;
    }
}
