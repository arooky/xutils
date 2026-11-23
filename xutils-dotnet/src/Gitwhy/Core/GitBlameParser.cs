using System.Globalization;
using System.Text;

namespace Gitwhy;

/// <summary><c>--line-porcelain</c> 的一行归属。不含源码正文。</summary>
internal sealed record BlameLineRecord(
    int Line,
    int OriginalLine,
    string Sha,
    string AuthorName,
    string AuthorEmail,
    string AuthorDate,
    string Subject,
    string OriginalPath);

/// <summary>
/// git blame --porcelain 文本解析（conventions §6：纯函数，零 I/O）。
/// 字段约定与 <see cref="GitProcess.Blame"/> 实际传入的 --porcelain 一致。
/// </summary>
internal static class GitBlameParser
{
    private const string AuthorPrefix = "author ";
    private const string AuthorMailPrefix = "author-mail ";
    private const string AuthorTimePrefix = "author-time ";
    private const string AuthorTzPrefix = "author-tz ";
    private const string SummaryPrefix = "summary ";

    /// <summary>
    /// 解析 <c>git blame -L N,N --porcelain</c> 的 stdout。
    /// CRLF / CR 规范为 LF；空输入或无 sha 行返回 null。
    /// </summary>
    internal static ParsedChange? Parse(string porcelain)
    {
        if (string.IsNullOrWhiteSpace(porcelain))
        {
            return null;
        }

        string text = porcelain.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string? sha = null;
        string name = "";
        string email = "";
        string subject = "";
        long? authorTime = null;
        string? authorTz = null;

        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0 || line[0] == '\t')
            {
                continue;
            }

            if (sha is null)
            {
                int space = line.IndexOf(' ', StringComparison.Ordinal);
                string token = space < 0 ? line : line[..space];
                if (IsOid(token))
                {
                    sha = token;
                }

                continue;
            }

            if (line.StartsWith(AuthorMailPrefix, StringComparison.Ordinal))
            {
                email = StripMail(line[AuthorMailPrefix.Length..]);
            }
            else if (line.StartsWith(AuthorTimePrefix, StringComparison.Ordinal))
            {
                if (long.TryParse(
                    line[AuthorTimePrefix.Length..],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out long unix))
                {
                    authorTime = unix;
                }
            }
            else if (line.StartsWith(AuthorTzPrefix, StringComparison.Ordinal))
            {
                authorTz = line[AuthorTzPrefix.Length..].Trim();
            }
            else if (line.StartsWith(AuthorPrefix, StringComparison.Ordinal))
            {
                name = line[AuthorPrefix.Length..];
            }
            else if (line.StartsWith(SummaryPrefix, StringComparison.Ordinal))
            {
                subject = line[SummaryPrefix.Length..];
            }
        }

        if (sha is null)
        {
            return null;
        }

        return new ParsedChange(
            sha,
            name,
            email,
            FormatAuthorDate(authorTime, authorTz),
            subject,
            Insertions: null,
            Deletions: null);
    }

    /// <summary>
    /// 工作区未提交行：porcelain sha 为全 0。SHA-1 长 40，SHA-256 长 64，不写死其中一种。
    /// </summary>
    internal static bool IsUncommitted(string sha)
    {
        if (!IsOid(sha))
        {
            return false;
        }

        foreach (char c in sha)
        {
            if (c != '0')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>完整提交 OID：小写十六进制，长度 40 或 64。</summary>
    internal static bool IsOid(string token)
    {
        if (token.Length is not (40 or 64))
        {
            return false;
        }

        foreach (char c in token)
        {
            if (c is < '0' or > '9' and < 'a' or > 'f')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>--lines 闭区间最多覆盖的行数。</summary>
    internal const int MaxLineSpan = 10_000;

    /// <summary>闭区间 <c>START:END</c>。正整数，<c>START&lt;=END</c>，跨度不超过 <see cref="MaxLineSpan"/>。</summary>
    internal readonly record struct LineSpan(int Start, int End);

    /// <summary>
    /// 解析 <c>--lines START:END</c>。两端都不接受空白、符号或前导加号。
    /// </summary>
    internal static bool TryParseLineSpan(string? raw, out LineSpan span)
    {
        span = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string text = raw;
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon != text.LastIndexOf(':'))
        {
            return false;
        }

        if (!TryParseStrictPositive(text[..colon], out int start)
            || !TryParseStrictPositive(text[(colon + 1)..], out int end)
            || start > end
            || (long)end - start + 1 > MaxLineSpan)
        {
            return false;
        }

        span = new LineSpan(start, end);
        return true;
    }

    /// <summary>
    /// 解析 <c>git blame --line-porcelain</c>。每个源码行一条记录，不按 SHA 合并作者。
    /// 制表符开头的正文只用于分界，不进入记录。
    /// </summary>
    internal static IReadOnlyList<BlameLineRecord> ParseLines(string porcelain)
    {
        if (string.IsNullOrEmpty(porcelain))
        {
            return [];
        }

        string text = porcelain.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var results = new List<BlameLineRecord>();
        string? sha = null;
        int originalLine = 0;
        int finalLine = 0;
        string name = "";
        string email = "";
        string subject = "";
        string filename = "";
        long? authorTime = null;
        string? authorTz = null;

        void ResetMeta()
        {
            name = "";
            email = "";
            subject = "";
            filename = "";
            authorTime = null;
            authorTz = null;
        }

        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == '\t')
            {
                if (sha is not null)
                {
                    results.Add(new BlameLineRecord(
                        finalLine,
                        originalLine,
                        sha,
                        name,
                        email,
                        FormatAuthorDate(authorTime, authorTz),
                        subject,
                        filename));
                    sha = null;
                }

                continue;
            }

            if (TryParseHeader(line, out string headerSha, out int orig, out int final))
            {
                sha = headerSha;
                originalLine = orig;
                finalLine = final;
                ResetMeta();
                continue;
            }

            if (sha is null)
            {
                continue;
            }

            if (line.StartsWith(AuthorMailPrefix, StringComparison.Ordinal))
            {
                email = StripMail(line[AuthorMailPrefix.Length..]);
            }
            else if (line.StartsWith(AuthorTimePrefix, StringComparison.Ordinal))
            {
                if (long.TryParse(
                    line[AuthorTimePrefix.Length..],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out long unix))
                {
                    authorTime = unix;
                }
            }
            else if (line.StartsWith(AuthorTzPrefix, StringComparison.Ordinal))
            {
                authorTz = line[AuthorTzPrefix.Length..].Trim();
            }
            else if (line.StartsWith(AuthorPrefix, StringComparison.Ordinal))
            {
                name = line[AuthorPrefix.Length..];
            }
            else if (line.StartsWith(SummaryPrefix, StringComparison.Ordinal))
            {
                subject = line[SummaryPrefix.Length..];
            }
            else if (line.StartsWith("filename ", StringComparison.Ordinal))
            {
                filename = UnquoteGitPath(line["filename ".Length..]);
            }
        }

        results.Sort(static (a, b) =>
        {
            int byLine = a.Line.CompareTo(b.Line);
            return byLine != 0 ? byLine : a.OriginalLine.CompareTo(b.OriginalLine);
        });
        return results;
    }

    private static bool TryParseHeader(string line, out string sha, out int originalLine, out int finalLine)
    {
        sha = "";
        originalLine = 0;
        finalLine = 0;
        int space = line.IndexOf(' ');
        if (space <= 0)
        {
            return false;
        }

        string token = line[..space];
        if (!IsOid(token))
        {
            return false;
        }

        string rest = line[(space + 1)..];
        int first = rest.IndexOf(' ');
        if (first <= 0)
        {
            return false;
        }

        int second = rest.IndexOf(' ', first + 1);
        string origToken = rest[..first];
        string finalToken = second < 0 ? rest[(first + 1)..] : rest[(first + 1)..second];
        if (!int.TryParse(origToken, NumberStyles.None, CultureInfo.InvariantCulture, out originalLine)
            || !int.TryParse(finalToken, NumberStyles.None, CultureInfo.InvariantCulture, out finalLine))
        {
            return false;
        }

        sha = token;
        return true;
    }

    private static bool TryParseStrictPositive(string raw, out int value)
    {
        value = 0;
        if (raw.Length == 0)
        {
            return false;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        return value >= 1;
    }

    /// <summary>
    /// 解析 <c>--line</c> 参数：十进制正整数（≥ 1）。空白、符号、非数字均失败。
    /// </summary>
    internal static bool TryParseLineNumber(string? raw, out int line)
    {
        line = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out line))
        {
            return false;
        }

        return line >= 1;
    }

    internal static string StripMail(string raw)
    {
        string value = raw.Trim();
        if (value.Length >= 2 && value[0] == '<' && value[^1] == '>')
        {
            return value[1..^1];
        }

        return value;
    }

    internal static string FormatAuthorDate(long? unixSeconds, string? tz)
    {
        if (unixSeconds is not long unix)
        {
            return "";
        }

        TimeSpan offset = ParseTz(tz);
        DateTimeOffset dto = DateTimeOffset.FromUnixTimeSeconds(unix).ToOffset(offset);
        return dto.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    private static TimeSpan ParseTz(string? tz)
    {
        if (string.IsNullOrWhiteSpace(tz) || tz.Length < 5)
        {
            return TimeSpan.Zero;
        }

        char signChar = tz[0];
        if (signChar is not ('+' or '-'))
        {
            return TimeSpan.Zero;
        }

        if (!int.TryParse(tz.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours)
            || !int.TryParse(tz.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
        {
            return TimeSpan.Zero;
        }

        int sign = signChar == '-' ? -1 : 1;
        return new TimeSpan(sign * hours, sign * minutes, 0);
    }
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Git <c>quote_c_style</c> 反引用。未以引号开头的行原样返回（已由进程按 UTF-8 解码）。
    /// 引号内的八进制转义是原始字节，不是 Latin-1 码位。
    /// </summary>
    private static string UnquoteGitPath(string line)
    {
        if (line.Length == 0 || line[0] != '"')
        {
            return line;
        }

        var bytes = new List<byte>(line.Length);
        int i = 1;
        while (i < line.Length)
        {
            char c = line[i];
            if (c == '"')
            {
                if (i != line.Length - 1)
                {
                    throw BadPathQuote();
                }
                return DecodeQuotedPath(bytes);
            }
            if (c != '\\')
            {
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= line.Length || !char.IsLowSurrogate(line[i + 1]))
                    {
                        throw BadPathQuote();
                    }
                    AppendUtf8(bytes, line.AsSpan(i, 2));
                    i += 2;
                    continue;
                }
                if (char.IsLowSurrogate(c))
                {
                    throw BadPathQuote();
                }
                if (c <= 0x7F)
                {
                    bytes.Add((byte)c);
                }
                else
                {
                    AppendUtf8(bytes, line.AsSpan(i, 1));
                }
                i++;
                continue;
            }
            if (i + 1 >= line.Length)
            {
                throw BadPathQuote();
            }
            i++;
            char escaped = line[i];
            if (escaped is >= '0' and <= '7')
            {
                int value = 0;
                int digits = 0;
                while (digits < 3 && i < line.Length && line[i] is >= '0' and <= '7')
                {
                    value = (value << 3) + (line[i] - '0');
                    digits++;
                    i++;
                }
                if (value > 255)
                {
                    throw BadPathQuote();
                }
                bytes.Add((byte)value);
                continue;
            }
            byte simple = escaped switch
            {
                'a' => 0x07,
                'b' => 0x08,
                't' => 0x09,
                'n' => 0x0A,
                'v' => 0x0B,
                'f' => 0x0C,
                'r' => 0x0D,
                '\\' => (byte)'\\',
                '"' => (byte)'"',
                _ => throw BadPathQuote(),
            };
            bytes.Add(simple);
            i++;
        }
        throw BadPathQuote();
    }

    /// <summary>引号内未转义的 Unicode 按严格 UTF-8 并入字节流，不替换非法序列。</summary>
    private static void AppendUtf8(List<byte> bytes, ReadOnlySpan<char> chars)
    {
        try
        {
            int count = Utf8Strict.GetByteCount(chars);
            byte[] encoded = new byte[count];
            Utf8Strict.GetBytes(chars, encoded);
            bytes.AddRange(encoded);
        }
        catch (ArgumentException)
        {
            throw BadPathQuote();
        }
    }

    private static string DecodeQuotedPath(List<byte> bytes)
    {
        try
        {
            return Utf8Strict.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            throw BadPathQuote();
        }
    }

    /// <summary>不把原始路径写进错误正文，避免控制字符或意外内容进入 stderr。</summary>
    private static GitwhyException BadPathQuote()
        => GitwhyException.GitFailed("unreadable git path quoting");

}
