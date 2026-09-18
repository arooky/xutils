using System.Globalization;

namespace Gitwhy;

/// <summary>git log -1 解析结果（纯数据；numstat 二进制时 Insertions/Deletions 为 null）。</summary>
internal sealed record ParsedChange(
    string Sha,
    string AuthorName,
    string AuthorEmail,
    string AuthorDate,
    string Subject,
    int? Insertions,
    int? Deletions);

/// <summary>
/// git log 文本解析（conventions §6：纯函数，零 I/O）。
/// 字段分隔符与 <see cref="PrettyFormat"/> 必须和 GitProcess 实际传入的 --pretty 一致。
/// </summary>
internal static class GitLogParser
{
    internal const char UnitSep = '\x1f';
    internal const int ShortShaLength = 7;

    /// <summary>交给 git log 的 --pretty=format: 字符串（%x1f = UnitSep）。</summary>
    internal const string PrettyFormat = "%H%x1f%an%x1f%ae%x1f%aI%x1f%s";

    /// <summary>
    /// 解析 <c>git log -1 --pretty=format:PrettyFormat --numstat</c> 的 stdout。
    /// CRLF / CR 规范为 LF；空输入或无 pretty 行返回 null。
    /// </summary>
    internal static ParsedChange? Parse(string logText)
    {
        if (string.IsNullOrWhiteSpace(logText))
        {
            return null;
        }

        string text = logText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string? sha = null;
        string name = "";
        string email = "";
        string date = "";
        string subject = "";
        int insertions = 0;
        int deletions = 0;
        bool anyNumeric = false;
        bool anyBinary = false;

        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Contains(UnitSep, StringComparison.Ordinal))
            {
                string[] parts = line.Split(UnitSep);
                if (parts.Length < 5)
                {
                    continue;
                }

                sha = parts[0];
                name = parts[1];
                email = parts[2];
                date = parts[3];
                subject = string.Join(UnitSep.ToString(), parts, 4, parts.Length - 4);
                continue;
            }

            if (sha is null)
            {
                continue;
            }

            if (!TryReadNumstat(line, out int? add, out int? del))
            {
                continue;
            }

            if (add is null || del is null)
            {
                anyBinary = true;
                continue;
            }

            anyNumeric = true;
            insertions += add.Value;
            deletions += del.Value;
        }

        if (sha is null)
        {
            return null;
        }

        int? ins = anyNumeric ? insertions : null;
        int? dels = anyNumeric ? deletions : null;
        if (!anyNumeric && anyBinary)
        {
            ins = null;
            dels = null;
        }

        return new ParsedChange(sha, name, email, date, subject, ins, dels);
    }

    /// <summary>把解析结果变成双轨共用的 <see cref="WhyReport"/>。缺省 <paramref name="line"/> 为 null。</summary>
    internal static WhyReport ToReport(string path, string repo, ParsedChange parsed, bool follow, int? line = null)
    {
        string shortSha = parsed.Sha.Length >= ShortShaLength
            ? parsed.Sha[..ShortShaLength]
            : parsed.Sha;
        return new WhyReport(
            path,
            repo,
            parsed.Sha,
            shortSha,
            parsed.AuthorName,
            parsed.AuthorEmail,
            parsed.AuthorDate,
            parsed.Subject,
            parsed.Insertions,
            parsed.Deletions,
            follow,
            line);
    }

    /// <summary>人类轨默认日期：取 ISO-8601 中 T 之前的部分。</summary>
    internal static string CalendarDate(string iso)
    {
        int t = iso.IndexOf('T', StringComparison.Ordinal);
        return t > 0 ? iso[..t] : iso;
    }

    /// <summary>
    /// 解析 numstat 行：<c>insertions\tdeletions\tpath</c>。二进制为 <c>-\t-\tpath</c>。
    /// </summary>
    internal static bool TryReadNumstat(string line, out int? insertions, out int? deletions)
    {
        insertions = null;
        deletions = null;
        int first = line.IndexOf('\t');
        if (first <= 0)
        {
            return false;
        }

        int second = line.IndexOf('\t', first + 1);
        if (second <= first)
        {
            return false;
        }

        string addToken = line[..first];
        string delToken = line[(first + 1)..second];
        if (addToken == "-" || delToken == "-")
        {
            return true;
        }

        if (!int.TryParse(addToken, NumberStyles.None, CultureInfo.InvariantCulture, out int add)
            || !int.TryParse(delToken, NumberStyles.None, CultureInfo.InvariantCulture, out int del))
        {
            return false;
        }

        insertions = add;
        deletions = del;
        return true;
    }
}
