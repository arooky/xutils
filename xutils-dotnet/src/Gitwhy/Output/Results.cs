using System.Text;

namespace Gitwhy;

/// <summary>一次提交的变更记录（设计文档 §4.2 <c>commits[]</c> 项）。</summary>
internal sealed record WhyCommit(
    string Sha,
    string ShortSha,
    string AuthorName,
    string AuthorEmail,
    string CommittedAt,
    string Subject,
    int? Insertions,
    int? Deletions);

/// <summary>
/// 一次查询的变更报告（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// 顶层 sha / author / subject 始终是最近一次；<see cref="History"/> / <see cref="Commits"/> 仅在 <c>--history</c> 时非 null。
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
    int? Line,
    int? History,
    WhyCommit[]? Commits)
{
    /// <summary>-q 人类轨：缺省一行短 sha；--history 时一行一个短 sha。</summary>
    internal string ToQuietText()
    {
        if (Commits is { Length: > 0 } commits)
        {
            var sb = new StringBuilder();
            foreach (WhyCommit commit in commits)
            {
                sb.Append(commit.ShortSha);
                sb.Append('\n');
            }

            return sb.ToString();
        }

        return ShortSha + "\n";
    }

    /// <summary>--history 人类轨：一行一次变更（设计文档 §2.1.2）。</summary>
    internal string ToHistoryText(bool color, bool verbose, bool showStat)
    {
        WhyCommit[] items = Commits ?? [];
        var sb = new StringBuilder();
        foreach (WhyCommit commit in items)
        {
            string sha = verbose ? commit.Sha : commit.ShortSha;
            sb.Append(color ? $"\e[36m{sha}\e[0m" : sha);
            sb.Append("  ");
            sb.Append(verbose ? commit.CommittedAt : GitLogParser.CalendarDate(commit.CommittedAt));
            sb.Append("  ");
            sb.Append(verbose ? $"{commit.AuthorName} <{commit.AuthorEmail}>" : commit.AuthorName);
            sb.Append("  ");
            sb.Append(commit.Subject);
            if (verbose || showStat)
            {
                sb.Append("  +");
                sb.Append(FormatCount(commit.Insertions));
                sb.Append("/-");
                sb.Append(FormatCount(commit.Deletions));
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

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
