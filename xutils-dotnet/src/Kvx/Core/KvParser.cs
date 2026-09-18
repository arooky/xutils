namespace Kvx;

/// <summary>
/// 简单 key=value 方言解析（设计文档 §2.4）：纯函数，零 I/O。
/// 缺省（不加 --format）识别 <c>[section]</c>；折叠身份为限定名。TOML 子集见 <see cref="TomlParser"/>。
/// </summary>
internal static class KvParser
{
    private readonly record struct Folded(string Section, string Value, int Line, int Occurrences);

    /// <summary>无节时即本地键；否则 <c>section.key</c>。</summary>
    internal static string Qualify(string section, string key)
        => section.Length == 0 ? key : section + "." + key;

    /// <summary>解析整份文本。首条非法行抛 <see cref="KvxException"/>（退出码 3）。</summary>
    internal static KvDocument Parse(ReadOnlySpan<char> text)
    {
        var order = new List<string>();
        var map = new Dictionary<string, Folded>(StringComparer.Ordinal);
        string currentSection = "";

        int lineNo = 1;
        int i = 0;
        while (i <= text.Length)
        {
            int start = i;
            while (i < text.Length && text[i] != '\n' && text[i] != '\r')
            {
                i++;
            }

            ParseLine(text[start..i], lineNo, order, map, ref currentSection);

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
            entries[n] = new KvAssignment(key, folded.Section, folded.Value, folded.Line, folded.Occurrences);
        }

        return new KvDocument(entries);
    }

    private static void ParseLine(
        ReadOnlySpan<char> line,
        int lineNo,
        List<string> order,
        Dictionary<string, Folded> map,
        ref string currentSection)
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
        if (rest[0] == '[')
        {
            currentSection = ParseSectionHeader(rest, lineNo);
            return;
        }

        if (TryStripExport(rest, out ReadOnlySpan<char> afterExport))
        {
            rest = afterExport;
        }

        int sep = IndexOfSeparator(rest);
        if (sep < 0)
        {
            throw KvxException.InvalidLine(lineNo, "missing '=' or ':' separator");
        }

        string localKey = rest[..sep].ToString().Trim();
        if (localKey.Length == 0)
        {
            throw KvxException.InvalidLine(lineNo, "empty key");
        }

        if (!IsValidKey(localKey))
        {
            throw KvxException.InvalidLine(lineNo, $"invalid key '{localKey}'");
        }

        string qualified = Qualify(currentSection, localKey);
        string value = UnwrapQuotes(TrimLeadingWs(rest[(sep + 1)..]).ToString());
        if (map.TryGetValue(qualified, out Folded existing))
        {
            map[qualified] = new Folded(currentSection, value, lineNo, existing.Occurrences + 1);
        }
        else
        {
            order.Add(qualified);
            map[qualified] = new Folded(currentSection, value, lineNo, 1);
        }
    }

    /// <summary>节头：<c>[name]</c>，括号内 trim 空白；节名与键同一模式。</summary>
    private static string ParseSectionHeader(ReadOnlySpan<char> rest, int lineNo)
    {
        int close = -1;
        for (int i = 1; i < rest.Length; i++)
        {
            if (rest[i] == ']')
            {
                close = i;
                break;
            }
        }

        if (close < 0)
        {
            throw KvxException.InvalidLine(lineNo, "unclosed section header");
        }

        for (int i = close + 1; i < rest.Length; i++)
        {
            if (rest[i] is not (' ' or '\t'))
            {
                throw KvxException.InvalidLine(lineNo, "trailing characters after section header");
            }
        }

        ReadOnlySpan<char> inner = TrimWsBoth(rest[1..close]);
        if (inner.Length == 0)
        {
            throw KvxException.InvalidLine(lineNo, "empty section name");
        }

        string name = inner.ToString();
        if (!IsValidKey(name))
        {
            throw KvxException.InvalidLine(lineNo, $"invalid section '{name}'");
        }

        return name;
    }

    /// <summary>键 / 节名：<c>[A-Za-z_][A-Za-z0-9_.-]*</c>（ordinal）。</summary>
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

    private static ReadOnlySpan<char> TrimWsBoth(ReadOnlySpan<char> s)
    {
        int start = SkipWs(s, 0);
        int end = s.Length;
        while (end > start && s[end - 1] is ' ' or '\t')
        {
            end--;
        }

        return s[start..end];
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
