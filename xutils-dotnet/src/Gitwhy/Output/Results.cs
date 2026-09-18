using System.Text;

namespace Gitwhy;

/// <summary>
/// 一次查询的最后变更报告（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record WhyReport(
    string Path,
    string Repo,
    string Sha,
    string ShortSha,
    string AuthorName,
    string AuthorEmail,
    string CommittedAt,
    string Subject,
    int? Insertions,
    int? Deletions,
    bool Follow,
    int? Line)
{
    /// <summary>-q 人类轨：仅一行短 sha。</summary>
    internal string ToQuietText() => ShortSha + "\n";

    /// <summary>默认 / --stat / -v 人类轨摘要块（设计文档 §2.2）。</summary>
    internal string ToHumanBlock(bool color, bool verbose, bool showStat)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("path", color)} {Path}\n");
        if (Line is int line)
        {
            sb.Append($"{Label("line", color)} {line}\n");
        }

        if (verbose)
        {
            sb.Append($"{Label("commit", color)} {Sha}\n");
            sb.Append($"{Label("author", color)} {AuthorName} <{AuthorEmail}>\n");
            sb.Append($"{Label("date", color)} {CommittedAt}\n");
        }
        else
        {
            sb.Append($"{Label("commit", color)} {ShortSha}\n");
            sb.Append($"{Label("author", color)} {AuthorName}\n");
            sb.Append($"{Label("date", color)} {GitLogParser.CalendarDate(CommittedAt)}\n");
        }

        sb.Append($"{Label("message", color)} {Subject}\n");
        if (verbose || showStat)
        {
            sb.Append($"{Label("insertions", color)} {FormatCount(Insertions)}\n");
            sb.Append($"{Label("deletions", color)} {FormatCount(Deletions)}\n");
        }

        return sb.ToString();
    }

    private static string FormatCount(int? n) => n is int v ? v.ToString() : "-";

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
