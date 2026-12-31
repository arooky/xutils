namespace Envx;

/// <summary>
/// KEY=VALUE 文本解析（设计文档 §2.2 <c>--file</c>）。纯函数，零 I/O。
/// 不是 dotenv 注入器：不剥 <c>export</c>、不插值、不剥引号。
/// </summary>
internal static class EnvFileParser
{
    /// <summary>
    /// 解析整份文本为 Ordinal 键值表。重复键后写覆盖。
    /// 首条非法行抛 <see cref="EnvxException"/>（退出码 3）。
    /// </summary>
    internal static Dictionary<string, string> Parse(ReadOnlySpan<char> text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        int lineNo = 1;
        int i = 0;
        while (i <= text.Length)
        {
            int start = i;
            while (i < text.Length && text[i] != '\n' && text[i] != '\r')
            {
                i++;
            }

            ParseLine(text[start..i], lineNo, map);

            if (i >= text.Length)
            {
                break;
            }

            if (text[i] == '\r')
            {
                i++;
                if (i < text.Length && text[i] == '\n')
                {
                    i++;
                }
            }
            else
            {
                i++;
            }

            lineNo++;
        }

        return map;
    }

    private static void ParseLine(ReadOnlySpan<char> line, int lineNo, Dictionary<string, string> map)
    {
        int t = SkipWs(line, 0);
        if (t >= line.Length)
        {
            return;
        }

        if (line[t] == '#')
        {
            return;
        }

        ReadOnlySpan<char> rest = line[t..];
        if (StartsWithExportPrefix(rest))
        {
            throw EnvxException.InvalidLine(lineNo, "export prefix is not allowed");
        }

        int eq = IndexOfEquals(rest);
        if (eq < 0)
        {
            throw EnvxException.InvalidLine(lineNo, "missing '='");
        }

        string key = rest[..eq].ToString().Trim();
        if (EnvName.InvalidReason(key) is string reason)
        {
            throw EnvxException.InvalidLine(lineNo, key.Length == 0 ? "empty key" : reason);
        }

        string value = rest[(eq + 1)..].ToString();
        map[key] = value;
    }

    /// <summary>trim 后以 <c>export</c> + 空白开头则视为非法前缀；<c>export=1</c> 不算。</summary>
    internal static bool StartsWithExportPrefix(ReadOnlySpan<char> rest)
    {
        if (rest.Length < 7 || !rest.StartsWith("export", StringComparison.Ordinal))
        {
            return false;
        }

        return rest[6] is ' ' or '\t';
    }

    private static int IndexOfEquals(ReadOnlySpan<char> rest)
    {
        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] == '=')
            {
                return i;
            }
        }

        return -1;
    }

    private static int SkipWs(ReadOnlySpan<char> s, int start)
    {
        int i = start;
        while (i < s.Length && char.IsWhiteSpace(s[i]))
        {
            i++;
        }

        return i;
    }
}
