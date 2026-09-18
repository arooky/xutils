namespace Kvx;

/// <summary>
/// TOML 标量子集解析（设计文档 §2.4.1）：纯函数，零 I/O。
/// 表映射为限定名 <c>section.key</c>；标量一律变成字符串。
/// </summary>
internal static class TomlParser
{
    private readonly record struct Folded(string Section, string Value, int Line, int Occurrences);

    /// <summary>解析整份 TOML 子集。首条非法行抛 <see cref="KvxException"/>（退出码 3）。</summary>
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

    /// <summary>表名 / 本地键：<c>[A-Za-z_][A-Za-z0-9_-]*</c>（不含点，拒绝点分键）。</summary>
    internal static bool IsValidName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        if (!IsNameStart(name[0]))
        {
            return false;
        }

        for (int i = 1; i < name.Length; i++)
        {
            if (!IsNameContinue(name[i]))
            {
                return false;
            }
        }

        return true;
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

        if (line[t] == '#')
        {
            return;
        }

        ReadOnlySpan<char> rest = line[t..];
        if (rest[0] == '[')
        {
            currentSection = ParseTableHeader(rest, lineNo);
            return;
        }

        int eq = IndexOfEquals(rest);
        if (eq < 0)
        {
            throw KvxException.InvalidLine(lineNo, "missing '=' separator");
        }

        string localKey = rest[..eq].ToString().Trim();
        if (localKey.Length == 0)
        {
            throw KvxException.InvalidLine(lineNo, "empty key");
        }

        if (!IsValidName(localKey))
        {
            throw KvxException.InvalidLine(lineNo, $"invalid key '{localKey}'");
        }

        string value = ParseScalar(TrimLeadingWs(rest[(eq + 1)..]), lineNo);
        string qualified = KvParser.Qualify(currentSection, localKey);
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

    private static string ParseTableHeader(ReadOnlySpan<char> rest, int lineNo)
    {
        if (rest.Length >= 2 && rest[1] == '[')
        {
            throw KvxException.InvalidLine(lineNo, "array of tables is not supported");
        }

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
            throw KvxException.InvalidLine(lineNo, "unclosed table header");
        }

        for (int i = close + 1; i < rest.Length; i++)
        {
            if (rest[i] is not (' ' or '\t'))
            {
                throw KvxException.InvalidLine(lineNo, "trailing characters after table header");
            }
        }

        ReadOnlySpan<char> inner = TrimWsBoth(rest[1..close]);
        if (inner.Length == 0)
        {
            throw KvxException.InvalidLine(lineNo, "empty table name");
        }

        string name = inner.ToString();
        if (!IsValidName(name))
        {
            throw KvxException.InvalidLine(lineNo, $"invalid table '{name}'");
        }

        return name;
    }

    private static string ParseScalar(ReadOnlySpan<char> rest, int lineNo)
    {
        if (rest.Length == 0)
        {
            throw KvxException.InvalidLine(lineNo, "missing value");
        }

        if (StartsWith(rest, "\"\"\"") || StartsWith(rest, "'''"))
        {
            throw KvxException.InvalidLine(lineNo, "multiline strings are not supported");
        }

        char lead = rest[0];
        if (lead == '{')
        {
            throw KvxException.InvalidLine(lineNo, "inline tables are not supported");
        }

        if (lead == '[')
        {
            throw KvxException.InvalidLine(lineNo, "arrays are not supported");
        }

        if (lead == '"')
        {
            return ParseBasicString(rest, lineNo);
        }

        if (lead == '\'')
        {
            return ParseLiteralString(rest, lineNo);
        }

        ReadOnlySpan<char> token = TrimTrailingWs(rest);
        if (token.Length == 0)
        {
            throw KvxException.InvalidLine(lineNo, "missing value");
        }

        if (token.Equals("true", StringComparison.Ordinal) || token.Equals("false", StringComparison.Ordinal))
        {
            return token.ToString();
        }

        if (IsIntegerToken(token) || IsFloatToken(token))
        {
            return token.ToString();
        }

        throw KvxException.InvalidLine(lineNo, "unsupported scalar");
    }

    private static string ParseBasicString(ReadOnlySpan<char> rest, int lineNo)
    {
        var sb = new System.Text.StringBuilder();
        int i = 1;
        while (i < rest.Length)
        {
            char c = rest[i];
            if (c == '"')
            {
                RequireOnlyTrailingWs(rest[(i + 1)..], lineNo);
                return sb.ToString();
            }

            if (c == '\\')
            {
                i++;
                if (i >= rest.Length)
                {
                    throw KvxException.InvalidLine(lineNo, "unterminated string");
                }

                sb.Append(rest[i] switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    'n' => '\n',
                    't' => '\t',
                    'r' => '\r',
                    _ => throw KvxException.InvalidLine(lineNo, "unsupported string escape"),
                });
                i++;
                continue;
            }

            sb.Append(c);
            i++;
        }

        throw KvxException.InvalidLine(lineNo, "unterminated string");
    }

    private static string ParseLiteralString(ReadOnlySpan<char> rest, int lineNo)
    {
        int close = -1;
        for (int i = 1; i < rest.Length; i++)
        {
            if (rest[i] == '\'')
            {
                close = i;
                break;
            }
        }

        if (close < 0)
        {
            throw KvxException.InvalidLine(lineNo, "unterminated string");
        }

        RequireOnlyTrailingWs(rest[(close + 1)..], lineNo);
        return rest[1..close].ToString();
    }

    private static void RequireOnlyTrailingWs(ReadOnlySpan<char> rest, int lineNo)
    {
        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] is not (' ' or '\t'))
            {
                throw KvxException.InvalidLine(lineNo, "trailing characters after value");
            }
        }
    }

    private static bool IsIntegerToken(ReadOnlySpan<char> token)
    {
        int i = 0;
        if (token[0] == '-')
        {
            if (token.Length == 1)
            {
                return false;
            }

            i = 1;
        }

        if (token[i] == '0')
        {
            return i + 1 == token.Length;
        }

        for (; i < token.Length; i++)
        {
            if (token[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsFloatToken(ReadOnlySpan<char> token)
    {
        int i = 0;
        if (token[0] == '-')
        {
            if (token.Length == 1)
            {
                return false;
            }

            i = 1;
        }

        if (!TryTakeUnsignedInt(token, ref i))
        {
            return false;
        }

        bool hasFrac = false;
        bool hasExp = false;
        if (i < token.Length && token[i] == '.')
        {
            i++;
            int fracStart = i;
            while (i < token.Length && token[i] is >= '0' and <= '9')
            {
                i++;
            }

            if (i == fracStart)
            {
                return false;
            }

            hasFrac = true;
        }

        if (i < token.Length && token[i] is 'e' or 'E')
        {
            i++;
            if (i < token.Length && token[i] is '+' or '-')
            {
                i++;
            }

            int expStart = i;
            while (i < token.Length && token[i] is >= '0' and <= '9')
            {
                i++;
            }

            if (i == expStart)
            {
                return false;
            }

            hasExp = true;
        }

        return i == token.Length && (hasFrac || hasExp);
    }

    private static bool TryTakeUnsignedInt(ReadOnlySpan<char> token, ref int i)
    {
        if (i >= token.Length || token[i] is < '0' or > '9')
        {
            return false;
        }

        if (token[i] == '0')
        {
            i++;
            return true;
        }

        while (i < token.Length && token[i] is >= '0' and <= '9')
        {
            i++;
        }

        return true;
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

    private static bool StartsWith(ReadOnlySpan<char> s, string prefix)
        => s.Length >= prefix.Length && s[..prefix.Length].Equals(prefix, StringComparison.Ordinal);

    private static ReadOnlySpan<char> TrimLeadingWs(ReadOnlySpan<char> s)
        => s[SkipWs(s, 0)..];

    private static ReadOnlySpan<char> TrimTrailingWs(ReadOnlySpan<char> s)
    {
        int end = s.Length;
        while (end > 0 && s[end - 1] is ' ' or '\t')
        {
            end--;
        }

        return s[..end];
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

    private static bool IsNameStart(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';

    private static bool IsNameContinue(char c)
        => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-';
}
