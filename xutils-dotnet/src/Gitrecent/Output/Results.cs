using System.Text;
using System.Text.Json.Serialization;
using XUtils.Cli;

namespace Gitrecent;

/// <summary>单条提交（设计文档 §4.2）。</summary>
internal sealed record CommitItem(
    string Sha,
    string ShortSha,
    string AuthorName,
    string AuthorEmail,
    string CommittedAt,
    string Subject,
    string[] Files);

/// <summary>作者聚合（name+email）。</summary>
internal sealed record AuthorItem(string Name, string Email, int Commits);

/// <summary>文件触及计数（按选定提交）。</summary>
internal sealed record FileItem(string Path, int Commits);

/// <summary>顶层目录分组（设计文档 §2.2；仅 --group directory）。</summary>
internal sealed record GroupItem(string Name, int Files, int Commits);

/// <summary>按日计数的一桶（设计文档 §2.2；仅 --heatmap）。date 是作者日期的原偏移日历日。</summary>
internal sealed record HeatmapDay(string Date, int Commits);

/// <summary>两点范围的原文端点。只做 <c>A..B</c> 切分，不解释修订语法。</summary>
internal sealed record RangeEndpoints(string Expression, string From, string To);

/// <summary>rev-parse 确认后的提交 OID。随后的 git log 只携带这两个值。</summary>
internal sealed record ResolvedRange(string Expression, string FromSha, string ToSha);

/// <summary>
/// 机器轨 <c>range</c> 对象。未使用 <c>--range</c> 时整个字段缺省。
/// <see cref="Truncated"/> 在扩展名过滤之前判定。
/// </summary>
internal sealed record RangeInfo(string Expression, string FromSha, string ToSha, bool Truncated);

/// <summary>
/// 一次 git log 查询条件（设计文档 §2.2）。spawn 与摘要共用，避免两套参数列表。
/// Group 为 null 表示不分组；为 <see cref="GitLogParser.GroupDirectory"/> 时对已选出的 files 聚合。
/// Extensions 为 null 表示不过滤；非 null 时是已经规范化的 <c>.ext</c> 列表，汇总前先过滤文件。
/// Heatmap 为 true 时对过滤后的提交按作者日历日计数；不增加 git 参数。
/// Limit 为 null 只出现在 <c>--range</c> 且用户没写 <c>--limit</c> 时，表示完整范围。
/// </summary>
internal sealed record LogQuery(
    int? Limit,
    int? Days,
    string? Since,
    string? Author,
    bool FirstParent,
    string[] Paths,
    string? Group = null,
    string[]? Extensions = null,
    bool Heatmap = false,
    RangeEndpoints? Endpoints = null);

/// <summary>
/// 一次查询的摘要（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record RecentSummary(
    string Repo,
    string Branch,
    string? Head,
    int? Limit,
    int? Days,
    string? Since,
    string? Author,
    bool FirstParent,
    string[] Paths,
    int CommitCount,
    int AuthorCount,
    int FileCount,
    CommitItem[] Commits,
    AuthorItem[] Authors,
    FileItem[] Files,
    string? Group = null,
    GroupItem[]? Groups = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string[]? Extensions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    HeatmapDay[]? Heatmap = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RangeInfo? Range = null)
{
    /// <summary>-q 文件排行：直接显示时转义，管道保留原路径。</summary>
    internal string ToQuietText(bool terminal = false)
    {
        if (Files.Length == 0)
        {
            return "";
        }
        var sb = new StringBuilder();
        foreach (FileItem file in Files)
        {
            sb.Append(file.Commits);
            sb.Append('\t');
            sb.Append(terminal ? DisplayText.Escape(file.Path) : file.Path);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>默认 / -v 人类轨摘要块（设计文档 §2.2）。</summary>
    internal string ToHumanBlock(bool color, bool verbose)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("repo", color)} {DisplayText.Escape(Repo)}\n");
        sb.Append($"{Label("branch", color)} {DisplayText.Escape(Branch)}\n");
        sb.Append($"{Label("head", color)} {DisplayText.Escape(HeadDisplay())}\n");
        if (Range is not null)
        {
            sb.Append($"{Label("range", color)} {DisplayText.Escape(Range.Expression)}\n");
            sb.Append($"{Label("status", color)} {(Range.Truncated ? "truncated" : "complete")}\n");
        }
        sb.Append($"{Label("commits", color)} {CommitCount}\n");
        sb.Append($"{Label("authors", color)} {AuthorCount}\n");
        sb.Append($"{Label("files", color)} {FileCount}\n");
        sb.Append('\n');

        sb.Append($"{Section("commits", color)}\n");
        foreach (CommitItem commit in Commits)
        {
            if (verbose)
            {
                sb.Append(DisplayText.Escape(commit.Sha));
                sb.Append("  ");
                sb.Append(DisplayText.Escape(commit.CommittedAt));
                sb.Append("  ");
                sb.Append(DisplayText.Escape(commit.AuthorName));
                sb.Append(" <");
                sb.Append(DisplayText.Escape(commit.AuthorEmail));
                sb.Append(">  ");
                sb.Append(DisplayText.Escape(commit.Subject));
                sb.Append('\n');
                foreach (string path in commit.Files)
                {
                    sb.Append("  ");
                    sb.Append(DisplayText.Escape(path));
                    sb.Append('\n');
                }
            }
            else
            {
                sb.Append(DisplayText.Escape(commit.ShortSha));
                sb.Append("  ");
                sb.Append(DisplayText.Escape(GitLogParser.CalendarDate(commit.CommittedAt)));
                sb.Append("  ");
                sb.Append(DisplayText.Escape(commit.AuthorName));
                sb.Append("  ");
                sb.Append(DisplayText.Escape(commit.Subject));
                sb.Append('\n');
            }
        }

        sb.Append('\n');
        sb.Append($"{Section("authors", color)}\n");
        int authorWidth = CountWidth(Authors.Select(a => a.Commits));
        foreach (AuthorItem author in Authors)
        {
            sb.Append(author.Commits.ToString().PadLeft(authorWidth));
            sb.Append("  ");
            sb.Append(DisplayText.Escape(author.Name));
            sb.Append(" <");
            sb.Append(DisplayText.Escape(author.Email));
            sb.Append('>');
            sb.Append('\n');
        }

        sb.Append('\n');
        sb.Append($"{Section("files", color)}\n");
        int fileWidth = CountWidth(Files.Select(f => f.Commits));
        foreach (FileItem file in Files)
        {
            sb.Append(file.Commits.ToString().PadLeft(fileWidth));
            sb.Append("  ");
            sb.Append(DisplayText.Escape(file.Path));
            sb.Append('\n');
        }

        if (Groups is not null)
        {
            sb.Append('\n');
            sb.Append($"{Section("directories", color)}\n");
            int groupCommitWidth = CountWidth(Groups.Select(g => g.Commits));
            int groupFileWidth = CountWidth(Groups.Select(g => g.Files));
            foreach (GroupItem group in Groups)
            {
                sb.Append(group.Commits.ToString().PadLeft(groupCommitWidth));
                sb.Append("  ");
                sb.Append(group.Files.ToString().PadLeft(groupFileWidth));
                sb.Append("  ");
                sb.Append(DisplayText.Escape(group.Name));
                sb.Append('\n');
            }
        }

        if (Heatmap is not null)
        {
            sb.Append('\n');
            sb.Append($"{Section("heatmap", color)}\n");
            int dayWidth = CountWidth(Heatmap.Select(d => d.Commits));
            foreach (HeatmapDay day in Heatmap)
            {
                sb.Append(DisplayText.Escape(day.Date));
                sb.Append("  ");
                sb.Append(day.Commits.ToString().PadLeft(dayWidth));
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private string HeadDisplay()
    {
        if (Head is null)
        {
            return "-";
        }
        return Head.Length >= GitLogParser.ShortShaLength ? Head[..GitLogParser.ShortShaLength] : Head;
    }

    private static int CountWidth(IEnumerable<int> counts)
    {
        int max = 1;
        foreach (int n in counts)
        {
            int w = n.ToString().Length;
            if (w > max)
            {
                max = w;
            }
        }
        return max;
    }

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }

    private static string Section(string name, bool color)
        => color ? $"\e[1m{name}\e[0m" : name;
}
