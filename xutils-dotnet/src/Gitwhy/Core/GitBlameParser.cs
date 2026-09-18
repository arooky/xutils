using System.Globalization;

namespace Gitwhy;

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
                if (token.Length == 40)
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

    /// <summary>工作区未提交行：porcelain sha 为 40 个 0。</summary>
    internal static bool IsUncommitted(string sha)
    {
        if (sha.Length != 40)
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
}
