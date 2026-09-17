namespace Kvx;

/// <summary>
/// 简单 key=value 方言解析（设计文档 §2.4）：纯函数，零 I/O。
/// </summary>
internal static class KvParser
{
    private readonly record struct Folded(string Value, int Line, int Occurrences);

    /// <summary>解析整份文本。首条非法行抛 <see cref="KvxException"/>（退出码 3）。</summary>
    internal static KvDocument Parse(ReadOnlySpan<char> text)
    {
        var order = new List<string>();
        var map = new Dictionary<string, Folded>(StringComparer.Ordinal);

        int lineNo = 1;
        int i = 0;
        while (i <= text.Length)
        {
            int start = i;
            while (i < text.Length && text[i] != '\n' && text[i] != '\r')
            {
                i++;
            }

            ParseLine(text[start..i], lineNo, order, map);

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

        var entries = new KvAssignment[order.Count];
        for (int n = 0; n < order.Count; n++)
        {
            string key = order[n];
            Folded folded = map[key];
            entries[n] = new KvAssignment(key, folded.Value, folded.Line, folded.Occurrences);
        }

        return new KvDocument(entries);
    }

    private static void ParseLine(
        ReadOnlySpan<char> line,
        int lineNo,
        List<string> order,
        Dictionary<string, Folded> map)
    {
        int t = SkipWs(line, 0);
        if (t >= line.Length)
        {
            return;
        }

        char lead = line[t];
        if (lead is '#' or '!' or ';')
        {
            return;
        }

        ReadOnlySpan<char> rest = line[t..];
        if (TryStripExport(rest, out ReadOnlySpan<char> afterExport))
        {
            rest = afterExport;
        }

        int sep = IndexOfSeparator(rest);
        if (sep < 0)
        {
            throw KvxException.InvalidLine(lineNo, "missing '=' or ':' separator");
        }

        string key = rest[..sep].ToString().Trim();
        if (key.Length == 0)
        {
            throw KvxException.InvalidLine(lineNo, "empty key");
        }

        if (!IsValidKey(key))
        {
            throw KvxException.InvalidLine(lineNo, $"invalid key '{key}'");
        }

        string value = UnwrapQuotes(TrimLeadingWs(rest[(sep + 1)..]).ToString());
        if (map.TryGetValue(key, out Folded existing))
        {
            map[key] = new Folded(value, lineNo, existing.Occurrences + 1);
        }
        else
        {
            order.Add(key);
            map[key] = new Folded(value, lineNo, 1);
        }
    }

    /// <summary>键：<c>[A-Za-z_][A-Za-z0-9_.-]*</c>（ordinal）。</summary>
    internal static bool IsValidKey(string key)
    {
        if (key.Length == 0)
        {
            return false;
        }

        if (!IsKeyStart(key[0]))
        {
            return false;
        }

        for (int i = 1; i < key.Length; i++)
        {
            if (!IsKeyContinue(key[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryStripExport(ReadOnlySpan<char> rest, out ReadOnlySpan<char> after)
    {
        after = rest;
        if (rest.Length < 7 || !rest.StartsWith("export", StringComparison.Ordinal))
        {
            return false;
        }

        char next = rest[6];
        if (next is not (' ' or '\t'))
        {
            return false;
        }

        after = TrimLeadingWs(rest[6..]);
        return true;
    }

    private static int IndexOfSeparator(ReadOnlySpan<char> rest)
    {
        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] is '=' or ':')
            {
                return i;
            }
        }

        return -1;
    }

    private static ReadOnlySpan<char> TrimLeadingWs(ReadOnlySpan<char> s)
    {
        int i = SkipWs(s, 0);
        return s[i..];
    }

    private static int SkipWs(ReadOnlySpan<char> s, int start)
    {
        int i = start;
        while (i < s.Length && s[i] is ' ' or '\t')
        {
            i++;
        }

        return i;
    }

    private static string UnwrapQuotes(string value)
    {
        if (value.Length >= 2)
        {
            char q = value[0];
            if (q is '"' or '\'' && value[^1] == q)
            {
                return value[1..^1];
            }
        }

        return value;
    }

    private static bool IsKeyStart(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';

    private static bool IsKeyContinue(char c)
        => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '.' or '-';
}
