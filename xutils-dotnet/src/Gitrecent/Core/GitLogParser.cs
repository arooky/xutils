using System.Globalization;

namespace Gitrecent;

/// <summary>git log 一行提交（纯数据；文件路径已按 Ordinal 去重）。</summary>
internal sealed record ParsedCommit(
    string Sha,
    string AuthorName,
    string AuthorEmail,
    string AuthorDate,
    string Subject,
    string[] Files);

/// <summary>
/// git log 文本解析与摘要聚合（conventions §6：纯函数，零 I/O）。
/// 字段分隔符与 <see cref="PrettyFormat"/> 必须和 GitProcess 实际传入的 --pretty 一致。
/// </summary>
internal static class GitLogParser
{
    internal const char UnitSep = '\x1f';
    internal const int DefaultLimit = 10;
    internal const int MinLimit = 1;
    internal const int MaxLimit = 1000;
    internal const int MinDays = 1;
    internal const int MaxDays = 36500;
    internal const int ShortShaLength = 7;
    /// <summary>--group 唯一合法值（设计文档 §2.2）。</summary>
    internal const string GroupDirectory = "directory";
    /// <summary>无斜杠顶层文件的组名（写死，设计文档 §2.2）。</summary>
    internal const string TopLevelGroupName = "_";

    /// <summary>交给 git log 的 --pretty=format: 字符串（%x1f = UnitSep）。</summary>
    internal const string PrettyFormat = "%H%x1f%an%x1f%ae%x1f%aI%x1f%s";

    /// <summary>校验 --limit / --days / --since；越界或空白 since 抛 <see cref="GitrecentException"/>。</summary>
    internal static void ValidateQuery(LogQuery query)
    {
        if (query.Limit < MinLimit || query.Limit > MaxLimit)
        {
            throw GitrecentException.InvalidLimit(query.Limit);
        }
        if (query.Days is int d && (d < MinDays || d > MaxDays))
        {
            throw GitrecentException.InvalidDays(d);
        }
        if (query.Since is not null && string.IsNullOrWhiteSpace(query.Since))
        {
            throw GitrecentException.InvalidSince();
        }
        if (query.Days is not null && query.Since is not null)
        {
            throw GitrecentException.DaysAndSince();
        }
        if (query.Group is not null &&
            !string.Equals(query.Group, GroupDirectory, StringComparison.Ordinal))
        {
            throw GitrecentException.InvalidGroup(query.Group);
        }
    }

    /// <summary>
    /// 解析 <c>git log --pretty=format:PrettyFormat --name-only</c> 的 stdout。
    /// CRLF / CR 规范为 LF；空输入得到空数组。
    /// </summary>
    internal static ParsedCommit[] Parse(string logText)
    {
        if (string.IsNullOrEmpty(logText))
        {
            return [];
        }

        string text = logText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var commits = new List<ParsedCommit>();
        string? sha = null;
        string name = "";
        string email = "";
        string date = "";
        string subject = "";
        var files = new List<string>();

        void Flush()
        {
            if (sha is null)
            {
                return;
            }
            commits.Add(new ParsedCommit(sha, name, email, date, subject, DistinctOrdinal(files)));
            sha = null;
            files.Clear();
        }

        foreach (string line in text.Split('\n'))
        {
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

            if (line.Length == 0 || sha is null)
            {
                continue;
            }
            files.Add(line);
        }

        Flush();
        return [.. commits];
    }

    /// <summary>把解析结果聚合成双轨共用的 <see cref="RecentSummary"/>。</summary>
    internal static RecentSummary ToSummary(
        string repo,
        string branch,
        string? head,
        LogQuery query,
        ParsedCommit[] parsed)
    {
        var authorCounts = new Dictionary<(string Name, string Email), int>();
        var fileCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var commits = new CommitItem[parsed.Length];

        for (int i = 0; i < parsed.Length; i++)
        {
            ParsedCommit c = parsed[i];
            string shortSha = c.Sha.Length >= ShortShaLength ? c.Sha[..ShortShaLength] : c.Sha;
            commits[i] = new CommitItem(c.Sha, shortSha, c.AuthorName, c.AuthorEmail, c.AuthorDate, c.Subject, c.Files);

            (string Name, string Email) key = (c.AuthorName, c.AuthorEmail);
            authorCounts[key] = authorCounts.GetValueOrDefault(key) + 1;

            foreach (string path in c.Files)
            {
                fileCounts[path] = fileCounts.GetValueOrDefault(path) + 1;
            }
        }

        AuthorItem[] authors = [.. authorCounts
            .Select(kv => new AuthorItem(kv.Key.Name, kv.Key.Email, kv.Value))
            .OrderByDescending(a => a.Commits)
            .ThenBy(a => a.Name, StringComparer.Ordinal)
            .ThenBy(a => a.Email, StringComparer.Ordinal)];

        FileItem[] files = [.. fileCounts
            .Select(kv => new FileItem(kv.Key, kv.Value))
            .OrderByDescending(f => f.Commits)
            .ThenBy(f => f.Path, StringComparer.Ordinal)];

        GroupItem[]? groups = query.Group is null ? null : BuildDirectoryGroups(parsed);

        return new RecentSummary(
            repo, branch, head, query.Limit, query.Days, query.Since, query.Author, query.FirstParent, query.Paths,
            commits.Length, authors.Length, files.Length,
            commits, authors, files, query.Group, groups);
    }

    /// <summary>
    /// 仓库相对路径的第一段目录；无 <c>/</c> 或 <c>\</c> 时归 <see cref="TopLevelGroupName"/>。
    /// 纯函数，零 I/O。
    /// </summary>
    internal static string DirectoryGroupName(string path)
    {
        int slash = path.IndexOf('/');
        int backslash = path.IndexOf('\\');
        int cut = slash < 0 ? backslash : backslash < 0 ? slash : Math.Min(slash, backslash);
        if (cut <= 0)
        {
            return TopLevelGroupName;
        }
        return path[..cut];
    }

    /// <summary>按第一段目录聚合已解析提交（同源，不再 spawn git）。</summary>
    private static GroupItem[] BuildDirectoryGroups(ParsedCommit[] parsed)
    {
        var fileSets = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var commitSets = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (ParsedCommit commit in parsed)
        {
            var seenInCommit = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in commit.Files)
            {
                string name = DirectoryGroupName(path);
                if (!fileSets.TryGetValue(name, out HashSet<string>? files))
                {
                    files = new HashSet<string>(StringComparer.Ordinal);
                    fileSets[name] = files;
                }
                files.Add(path);

                if (seenInCommit.Add(name))
                {
                    if (!commitSets.TryGetValue(name, out HashSet<string>? shas))
                    {
                        shas = new HashSet<string>(StringComparer.Ordinal);
                        commitSets[name] = shas;
                    }
                    shas.Add(commit.Sha);
                }
            }
        }

        return [.. fileSets
            .Select(kv => new GroupItem(
                kv.Key,
                kv.Value.Count,
                commitSets.GetValueOrDefault(kv.Key)?.Count ?? 0))
            .OrderByDescending(g => g.Commits)
            .ThenByDescending(g => g.Files)
            .ThenBy(g => g.Name, StringComparer.Ordinal)];
    }

    /// <summary>人类轨默认提交行用的日历日：取 ISO-8601 中 T 之前的部分。</summary>
    internal static string CalendarDate(string iso)
    {
        int t = iso.IndexOf('T', StringComparison.Ordinal);
        return t > 0 ? iso[..t] : iso;
    }

    internal static string FormatLimit(int limit) => limit.ToString(CultureInfo.InvariantCulture);

    internal static string FormatDays(int days) => days.ToString(CultureInfo.InvariantCulture);

    private static string[] DistinctOrdinal(List<string> files)
    {
        if (files.Count == 0)
        {
            return [];
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<string>(files.Count);
        foreach (string path in files)
        {
            if (seen.Add(path))
            {
                unique.Add(path);
            }
        }
        return [.. unique];
    }
}
