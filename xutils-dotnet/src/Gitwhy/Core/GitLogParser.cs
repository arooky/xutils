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

    /// <summary>交给 git log 的 --pretty=tformat: 字符串（%x1f = UnitSep）。</summary>
    internal const string PrettyFormat = "%H%x1f%an%x1f%ae%x1f%aI%x1f%s";

    /// <summary>--history 省略 n 时的缺省条数（设计文档 §2.1.2）。</summary>
    internal const int DefaultHistoryCount = 10;

    /// <summary>
    /// 解析 <c>git log --pretty=tformat:PrettyFormat --numstat</c> 的 stdout（可多条）。
    /// CRLF / CR 规范为 LF；空输入返回空列表。
    /// </summary>
    internal static IReadOnlyList<ParsedChange> ParseAll(string logText)
    {
        if (string.IsNullOrWhiteSpace(logText))
        {
            return [];
        }

        string text = logText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var results = new List<ParsedChange>();
        string? sha = null;
        string name = "";
        string email = "";
        string date = "";
        string subject = "";
        int insertions = 0;
        int deletions = 0;
        bool anyNumeric = false;

        void Flush()
        {
            if (sha is null)
            {
                return;
            }

            int? ins = anyNumeric ? insertions : null;
            int? dels = anyNumeric ? deletions : null;
            results.Add(new ParsedChange(sha, name, email, date, subject, ins, dels));
            sha = null;
            name = "";
            email = "";
            date = "";
            subject = "";
            insertions = 0;
            deletions = 0;
            anyNumeric = false;
        }

        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Contains(UnitSep, StringComparison.Ordinal))
            {
                Flush();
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
                continue;
            }

            anyNumeric = true;
            insertions += add.Value;
            deletions += del.Value;
        }

        Flush();
        return results;
    }

    /// <summary>
    /// 解析 <c>git log -1 --pretty=tformat:PrettyFormat --numstat</c> 的 stdout。
    /// 空输入或无 pretty 行返回 null。
    /// </summary>
    internal static ParsedChange? Parse(string logText)
    {
        IReadOnlyList<ParsedChange> all = ParseAll(logText);
        return all.Count == 0 ? null : all[0];
    }

    /// <summary>
    /// 解析 <c>--history</c> 的 n：十进制正整数（≥ 1）。空白、符号、非数字均失败。
    /// </summary>
    internal static bool TryParseHistoryCount(string? raw, out int count)
    {
        count = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out count))
        {
            return false;
        }

        return count >= 1;
    }

    /// <summary>独立 token 是否为无符号十进制整数（含 0；不含正负号）。</summary>
    internal static bool IsUnsignedIntegerToken(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        foreach (char c in raw)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>把解析结果变成双轨共用的 <see cref="WhyReport"/>。缺省 <paramref name="line"/> / <paramref name="history"/> 为 null。</summary>
    internal static WhyReport ToReport(
        string path,
        string repo,
        ParsedChange parsed,
        bool follow,
        int? line = null,
        int? history = null,
        IReadOnlyList<ParsedChange>? all = null,
        string? revision = null)
    {
        WhyCommit[]? commits = null;
        if (history is not null)
        {
            IReadOnlyList<ParsedChange> source = all ?? [parsed];
            commits = new WhyCommit[source.Count];
            for (int i = 0; i < source.Count; i++)
            {
                commits[i] = ToCommit(source[i]);
            }
        }

        return new WhyReport(
            path,
            repo,
            parsed.Sha,
            ToShortSha(parsed.Sha),
            parsed.AuthorName,
            parsed.AuthorEmail,
            parsed.AuthorDate,
            parsed.Subject,
            parsed.Insertions,
            parsed.Deletions,
            follow,
            line,
            history,
            commits,
            revision);
    }

    internal static WhyCommit ToCommit(ParsedChange parsed)
        => new(
            parsed.Sha,
            ToShortSha(parsed.Sha),
            parsed.AuthorName,
            parsed.AuthorEmail,
            parsed.AuthorDate,
            parsed.Subject,
            parsed.Insertions,
            parsed.Deletions);

    internal static string ToShortSha(string sha)
        => sha.Length >= ShortShaLength ? sha[..ShortShaLength] : sha;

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
