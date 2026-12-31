using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using XUtils.Cli;

namespace Gitwhy;

/// <summary>双轨结果的公共基类。具体形状是 <see cref="WhyReport"/> 或 <see cref="LineRangeReport"/>。</summary>
[JsonConverter(typeof(WhyResultJsonConverter))]
internal abstract record WhyResult;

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
/// <see cref="Revision"/> 只在显式 <c>--revision</c> 时非 null，序列化时省略 null，以保持旧 schema。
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
    WhyCommit[]? Commits,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Revision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Files = null) : WhyResult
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

    /// <summary>--history 人类轨：一行一次变更（设计文档 §2.1.2）。显式 revision 时先写快照 OID。</summary>
    internal string ToHistoryText(bool color, bool verbose, bool showStat)
    {
        WhyCommit[] items = Commits ?? [];
        var sb = new StringBuilder();
        if (Revision is not null)
        {
            sb.Append($"{Label("revision", color)} {Revision}\n");
        }

        foreach (WhyCommit commit in items)
        {
            string sha = DisplayText.Escape(verbose ? commit.Sha : commit.ShortSha);
            sb.Append(color ? $"\e[36m{sha}\e[0m" : sha);
            sb.Append("  ");
            sb.Append(DisplayText.Escape(verbose ? commit.CommittedAt : GitLogParser.CalendarDate(commit.CommittedAt)));
            sb.Append("  ");
            sb.Append(DisplayText.Escape(commit.AuthorName));
            if (verbose) sb.Append(" <").Append(DisplayText.Escape(commit.AuthorEmail)).Append('>');
            sb.Append("  ");
            sb.Append(DisplayText.Escape(commit.Subject));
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
        sb.Append($"{Label("path", color)} {(Files is null ? DisplayText.Escape(Path) : DisplayPath(Path))}\n");
        if (Line is int line)
        {
            sb.Append($"{Label("line", color)} {line}\n");
            if (Revision is null)
            {
                sb.Append($"{Label("revision", color)} 工作树\n");
            }
        }

        if (Revision is not null)
        {
            sb.Append($"{Label("revision", color)} {Revision}\n");
        }

        if (verbose)
        {
            sb.Append($"{Label("commit", color)} {DisplayText.Escape(Sha)}\n");
            sb.Append($"{Label("author", color)} {DisplayText.Escape(AuthorName)} <{DisplayText.Escape(AuthorEmail)}>\n");
            sb.Append($"{Label("date", color)} {DisplayText.Escape(CommittedAt)}\n");
        }
        else
        {
            sb.Append($"{Label("commit", color)} {DisplayText.Escape(ShortSha)}\n");
            sb.Append($"{Label("author", color)} {DisplayText.Escape(AuthorName)}\n");
            sb.Append($"{Label("date", color)} {DisplayText.Escape(GitLogParser.CalendarDate(CommittedAt))}\n");
        }

        sb.Append($"{Label("message", color)} {DisplayText.Escape(Subject)}\n");
        if (verbose || showStat)
        {
            sb.Append($"{Label("insertions", color)} {FormatCount(Insertions)}\n");
            sb.Append($"{Label("deletions", color)} {FormatCount(Deletions)}\n");
        }

        if (Files is not null)
        {
            sb.Append($"{Label("files", color)} {Files.Length}\n");
            foreach (string file in Files)
                sb.Append("  ").Append(DisplayPath(file)).Append('\n');
        }

        return sb.ToString();
    }

    private static string DisplayPath(string value)
        => value.Any(c => DisplayText.NeedsEscape(c) || c == '"')
            || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])
            ? JsonOut.Quote(value) : value;

    private static string FormatCount(int? n) => n is int v ? v.ToString() : "-";

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}

/// <summary>区间查询的一行归属（设计文档 §4.2 <c>lines[]</c>）。不含源码正文。</summary>
internal sealed record LineAttribution(
    int Line,
    int OriginalLine,
    string Sha,
    string ShortSha,
    string AuthorName,
    string AuthorEmail,
    string CommittedAt,
    string Subject,
    string OriginalPath);

/// <summary>
/// <c>--lines</c> 的区间归属（设计文档 §4.2）。没有顶层唯一作者或提交。
/// 人类轨与 <c>--json</c> 共用此模型。
/// </summary>
internal sealed record LineRangeReport(
    string Path,
    string Repo,
    string Revision,
    int StartLine,
    int EndLine,
    LineAttribution[] Lines) : WhyResult
{
    /// <summary>-q：<c>目标行号&lt;TAB&gt;短 sha</c>。</summary>
    internal string ToQuietText()
    {
        var sb = new StringBuilder();
        foreach (LineAttribution line in Lines)
        {
            sb.Append(line.Line.ToString(CultureInfo.InvariantCulture));
            sb.Append('\t');
            sb.Append(line.ShortSha);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>归属表。颜色只装饰 sha。</summary>
    internal string ToHumanText(bool color, bool verbose)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("path", color)} {DisplayText.Escape(Path)}\n");
        sb.Append($"{Label("revision", color)} {Revision}\n");
        sb.Append($"{Label("lines", color)} {StartLine.ToString(CultureInfo.InvariantCulture)}:{EndLine.ToString(CultureInfo.InvariantCulture)}\n");
        foreach (LineAttribution line in Lines)
        {
            string sha = DisplayText.Escape(verbose ? line.Sha : line.ShortSha);
            sb.Append(line.Line.ToString(CultureInfo.InvariantCulture));
            sb.Append("  ");
            sb.Append(color ? $"\e[36m{sha}\e[0m" : sha);
            sb.Append("  ");
            sb.Append(DisplayText.Escape(verbose ? line.CommittedAt : GitLogParser.CalendarDate(line.CommittedAt)));
            sb.Append("  ");
            sb.Append(DisplayText.Escape(line.AuthorName));
            if (verbose) sb.Append(" <").Append(DisplayText.Escape(line.AuthorEmail)).Append('>');
            sb.Append("  ");
            sb.Append(DisplayText.Escape(line.Subject));
            sb.Append("  ");
            sb.Append(DisplayText.Escape(line.OriginalPath));
            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
