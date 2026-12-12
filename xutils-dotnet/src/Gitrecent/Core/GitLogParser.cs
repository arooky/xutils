using System.Globalization;
using System.Text;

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
    /// <summary>pretty 字段分隔符。用 NUL：作者名和主题可以含 Unit Separator，但不能含 NUL。</summary>
    internal const char UnitSep = '\0';
    internal const int DefaultLimit = 10;
    internal const int MinLimit = 1;
    internal const int MaxLimit = 1000;
    internal const int MinDays = 1;
    internal const int MaxDays = 36500;
    /// <summary>完整范围最多接受的候选提交数。多一条用于判定超限，不进入摘要。</summary>
    internal const int DefaultMaxRangeCommits = 100_000;
    /// <summary>产品上限。测试可临时改小，结束后必须还原。</summary>
    internal static int MaxRangeCommits = DefaultMaxRangeCommits;
    internal const int ShortShaLength = 7;
    /// <summary>--group 唯一合法值（设计文档 §2.2）。</summary>
    internal const string GroupDirectory = "directory";
    /// <summary>无斜杠顶层文件的组名（写死，设计文档 §2.2）。</summary>
    internal const string TopLevelGroupName = "_";

    /// <summary>交给 git log 的 --pretty=format: 字符串（%x00 = NUL = <see cref="UnitSep"/>）。</summary>
    internal const string PrettyFormat = "%H%x00%an%x00%ae%x00%aI%x00%s";

    /// <summary>校验 --limit / --days / --since；越界或空白 since 抛 <see cref="GitrecentException"/>。</summary>
    internal static void ValidateQuery(LogQuery query)
    {
        if (query.Endpoints is null)
        {
            if (query.Limit is not int limit || limit < MinLimit || limit > MaxLimit)
            {
                throw GitrecentException.InvalidLimit(query.Limit ?? 0);
            }
        }
        else if (query.Limit is int ranged && (ranged < MinLimit || ranged > MaxLimit))
        {
            throw GitrecentException.InvalidLimit(ranged);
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
    /// 只接受一个两点范围。三点、空端点、多组 <c>..</c> 都是 <c>invalid_range</c>。
    /// 不解释端点本身；调用方把两端交给 git rev-parse。
    /// </summary>
    internal static RangeEndpoints ParseRangeExpression(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression) || expression.Contains("...", StringComparison.Ordinal))
        {
            throw GitrecentException.InvalidRangeSyntax();
        }

        int first = expression.IndexOf("..", StringComparison.Ordinal);
        if (first < 0)
        {
            throw GitrecentException.InvalidRangeSyntax();
        }

        if (expression.IndexOf("..", first + 2, StringComparison.Ordinal) >= 0)
        {
            throw GitrecentException.InvalidRangeSyntax();
        }

        string from = expression[..first].Trim();
        string to = expression[(first + 2)..].Trim();
        if (from.Length == 0 || to.Length == 0)
        {
            throw GitrecentException.InvalidRangeSyntax();
        }

        return new RangeEndpoints(expression.Trim(), from, to);
    }

    /// <summary>
    /// 显式 limit 时多取的那一条只用来置 <c>truncated</c>，然后丢掉，再交给扩展名过滤。
    /// 完整范围超过 <paramref name="completeCap"/> 时不返回半截摘要。
    /// </summary>
    internal static (ParsedCommit[] Commits, bool Truncated) TakeCandidates(
        ParsedCommit[] parsed,
        int? limit,
        int completeCap)
    {
        if (limit is int n)
        {
            if (parsed.Length > n)
            {
                var kept = new ParsedCommit[n];
                Array.Copy(parsed, kept, n);
                return (kept, true);
            }

            return (parsed, false);
        }

        if (parsed.Length > completeCap)
        {
            throw GitrecentException.RangeTooLarge();
        }

        return (parsed, false);
    }

    internal static ParsedCommit[] Parse(string text)
    {
        var parser = new Incremental();
        parser.Append(text);
        return parser.Complete();
    }

    /// <summary>每次只拼接跨块的不完整行；完整文件行直接转为结果路径。</summary>
    internal sealed class Incremental(int maxCommits = int.MaxValue, int maxLine = 64 * 1024 * 1024, LogQuery? listQuery = null) : IGitStream
    {
        private readonly List<ParsedCommit> commits = [];
        private readonly List<string> files = [];
        private readonly HashSet<string> seen = new(StringComparer.Ordinal);
        // 清单只需每个路径的累计次数和当前提交内去重，头部不拆出作者或主题。
        private readonly Dictionary<string, int>? counts = listQuery is null ? null : new(StringComparer.Ordinal);
        private int completed;
        private string[]? header;
        private StringBuilder? pending;

        public void Append(ReadOnlySpan<char> chunk)
        {
            while (!chunk.IsEmpty)
            {
                int end = chunk.IndexOf('\n');
                ReadOnlySpan<char> part = end < 0 ? chunk : chunk[..end];
                if (part.Length > maxLine - (pending?.Length ?? 0))
                    throw GitrecentException.GitFailed("Git 日志单行超过长度限制");
                if (end < 0)
                {
                    (pending ??= new StringBuilder()).Append(part);
                    return;
                }
                if (pending is null) ReadLine(part);
                else
                {
                    ReadLine(pending.Append(part).ToString());
                    pending = null;
                }
                chunk = chunk[(end + 1)..];
            }
        }

        public ParsedCommit[] Complete()
        {
            if (pending is not null) ReadLine(pending.ToString());
            Flush();
            return [.. commits];
        }

        public FileItem[] CompleteFiles()
        {
            Complete();
            if (listQuery?.Limit is null && completed > MaxRangeCommits)
                throw GitrecentException.RangeTooLarge();
            return OrderFiles(counts!);
        }

        private void ReadLine(ReadOnlySpan<char> line)
        {
            if (!line.IsEmpty && line[^1] == '\r') line = line[..^1];
            if (line.IsEmpty) return;
            if (line.Contains(UnitSep))
            {
                Flush();
                if (completed >= maxCommits)
                    throw GitrecentException.GitFailed("Git 返回的提交数超过请求数量");
                if (line.Count(UnitSep) < 4)
                    throw GitrecentException.GitFailed("Git 日志字段不完整");
                header = counts is null ? line.ToString().Split(UnitSep, 5) : [];
            }
            else if (header is not null)
            {
                string path = UnquoteGitPath(line.ToString());
                if (!seen.Add(path)) return;
                if (counts is null) files.Add(path);
                else if (completed < (listQuery!.Limit ?? MaxRangeCommits) && MatchesExtension(path, listQuery.Extensions))
                    counts[path] = counts.GetValueOrDefault(path) + 1;
            }
        }

        private void Flush()
        {
            if (header is null) return;
            completed++;
            if (counts is null)
                commits.Add(new ParsedCommit(header[0], header[1], header[2], header[3], header[4], [.. files]));
            header = null;
            files.Clear();
            seen.Clear();
        }
    }

    /// <summary>
    /// 规范化 <c>--extensions</c>。null 表示未指定。非法 CSV 抛 <see cref="GitrecentException"/>，调用方必须在 spawn git 之前调用。
    /// </summary>
    internal static string[]? NormalizeExtensions(string? csv)
    {
        if (csv is null)
        {
            return null;
        }

        string[] parts = csv.Split(',');
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (!TryNormalizeExtension(part.Trim(), out string normalized))
            {
                throw GitrecentException.InvalidExtensions();
            }
            if (seen.Add(normalized))
            {
                list.Add(normalized);
            }
        }

        if (list.Count == 0)
        {
            throw GitrecentException.InvalidExtensions();
        }
        return [.. list];
    }

    /// <summary>
    /// Git 路径的扩展名（含点，保留原大小写）。文件名只按 <c>/</c> 取最后一段。
    /// 没有「非首位且非末位」的点时返回 null。
    /// </summary>
    internal static string? FileExtension(string gitPath)
    {
        int slash = gitPath.LastIndexOf('/');
        ReadOnlySpan<char> name = slash < 0 ? gitPath.AsSpan() : gitPath.AsSpan(slash + 1);
        int last = -1;
        for (int i = 1; i < name.Length - 1; i++)
        {
            if (name[i] == '.')
            {
                last = i;
            }
        }
        return last < 0 ? null : name[last..].ToString();
    }

    /// <summary>
    /// 按扩展名过滤已解析提交。extensions 为 null 时原样返回（含无文件提交）。
    /// 指定时只保留命中文件，并删掉因此没有任何文件的提交；不改变其余提交的顺序。
    /// </summary>
    internal static ParsedCommit[] FilterCommits(ParsedCommit[] parsed, string[]? extensions)
    {
        if (extensions is null)
        {
            return parsed;
        }

        var kept = new List<ParsedCommit>(parsed.Length);
        foreach (ParsedCommit commit in parsed)
        {
            string[] files = FilterFiles(commit.Files, extensions);
            if (files.Length == 0)
            {
                continue;
            }
            kept.Add(files.Length == commit.Files.Length ? commit : commit with { Files = files });
        }
        return [.. kept];
    }

    /// <summary>把解析结果聚合成双轨共用的 <see cref="RecentSummary"/>。扩展名过滤先于作者、文件与目录汇总。</summary>
    internal static RecentSummary ToSummary(
        string repo,
        string branch,
        string? head,
        LogQuery query,
        ParsedCommit[] parsed,
        RangeInfo? range = null)
    {
        ParsedCommit[] selected = FilterCommits(parsed, query.Extensions);
        var authorCounts = new Dictionary<(string Name, string Email), int>();
        var fileCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var commits = new CommitItem[selected.Length];

        for (int i = 0; i < selected.Length; i++)
        {
            ParsedCommit c = selected[i];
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

        FileItem[] files = OrderFiles(fileCounts);

        GroupItem[]? groups = query.Group is null ? null : BuildDirectoryGroups(selected);
        HeatmapDay[]? heatmap = query.Heatmap ? BuildHeatmap(selected) : null;

        return new RecentSummary(
            repo, branch, head, query.Limit, query.Days, query.Since, query.Author, query.FirstParent, query.Paths,
            commits.Length, authors.Length, files.Length,
            commits, authors, files, query.Group, groups, query.Extensions, heatmap, range);
    }

    /// <summary>
    /// 按作者日期的原偏移日历日计数。每条提交一次；不换算时区，不填补没有提交的日期。
    /// 日期字符串 Ordinal 升序。空输入得到空数组，不是 null。
    /// </summary>
    private static HeatmapDay[] BuildHeatmap(ParsedCommit[] selected)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (ParsedCommit commit in selected)
        {
            string day = CalendarDate(commit.AuthorDate);
            counts[day] = counts.GetValueOrDefault(day) + 1;
        }

        return [.. counts
            .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => new HeatmapDay(pair.Key, pair.Value))];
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
            Span<byte> encoded = stackalloc byte[4];
            int count = Utf8Strict.GetBytes(chars, encoded);
            bytes.AddRange(encoded[..count]);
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
            return Utf8Strict.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes));
        }
        catch (DecoderFallbackException)
        {
            throw BadPathQuote();
        }
    }

    /// <summary>不把原始路径写进错误正文，避免控制字符或意外内容进入 stderr。</summary>
    private static GitrecentException BadPathQuote()
        => GitrecentException.GitFailed("unreadable git path quoting");

    private static bool TryNormalizeExtension(string item, out string normalized)
    {
        normalized = "";
        if (item.Length == 0)
        {
            return false;
        }
        string body = item[0] == '.' ? item[1..] : item;
        if (body.Length == 0)
        {
            return false;
        }
        foreach (char c in body)
        {
            if (c is '.' or '/' or '\\' or '*' or '?' or '[' or ']')
            {
                return false;
            }
        }
        normalized = "." + body.ToLowerInvariant();
        return true;
    }

    internal static FileItem[] OrderFiles(Dictionary<string, int> counts)
        => [.. counts.Select(kv => new FileItem(kv.Key, kv.Value))
            .OrderByDescending(f => f.Commits)
            .ThenBy(f => f.Path, StringComparer.Ordinal)];

    internal static bool MatchesExtension(string path, string[]? extensions)
    {
        if (extensions is null) return true;
        string? ext = FileExtension(path);
        if (ext is null) return false;
        foreach (string wanted in extensions)
            if (ext.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string[] FilterFiles(string[] files, string[] extensions)
    {
        var matched = new List<string>(files.Length);
        foreach (string path in files)
        {
            if (MatchesExtension(path, extensions)) matched.Add(path);
        }
        return matched.Count == files.Length ? files : [.. matched];
    }
}
