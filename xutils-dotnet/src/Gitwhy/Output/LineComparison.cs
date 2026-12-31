using System.Globalization;
using System.Text;
using XUtils.Cli;

namespace Gitwhy;

/// <summary>同一目标行号的两个快照。空侧代表该快照没有这一行。</summary>
internal sealed record LineChange(int Line, string Status, LineAttribution? Before, LineAttribution? After)
{
    internal static LineChange Compare(int number, LineAttribution? before, LineAttribution? after)
    {
        string status = (before, after) switch
        {
            (null, null) => "missing",
            (null, _) => "after_only",
            (_, null) => "before_only",
            _ when before.Sha == after.Sha && before.OriginalLine == after.OriginalLine
                && before.OriginalPath == after.OriginalPath => "unchanged",
            _ => "changed",
        };
        return new(number, status, before, after);
    }
}

internal sealed record LineComparison(
    string Path, string Repo, string FromRevision, string ToRevision,
    int StartLine, int EndLine, bool BeforeExists, bool AfterExists,
    LineChange[] Changes) : WhyResult
{
    public string Alignment => "line_number";

    internal static LineComparison Create(string path, string repo, string from, string to,
        GitBlameParser.LineSpan span, LineAttribution[]? before, LineAttribution[]? after)
    {
        if (before is null && after is null) throw GitwhyException.NoHistory(path);
        var changes = new LineChange[span.End - span.Start + 1];
        for (int i = 0; i < changes.Length; ++i)
        {
            changes[i] = LineChange.Compare(span.Start + i,
                before is not null && i < before.Length ? before[i] : null,
                after is not null && i < after.Length ? after[i] : null);
        }
        return new(path, repo, from, to, span.Start, span.End, before is not null, after is not null, changes);
    }

    internal string ToText(bool quiet, bool verbose)
    {
        var text = new StringBuilder();
        if (!quiet)
        {
            text.Append("文件  ").Append(DisplayText.Escape(Path)).Append('\n');
            text.Append("基准  ").Append(FromRevision).Append(BeforeExists ? "" : "（文件不存在）").Append('\n');
            text.Append("目标  ").Append(ToRevision).Append(AfterExists ? "" : "（文件不存在）").Append('\n');
            text.Append("按行号比较归属，插入或删除可使后续行错位。\n");
        }
        foreach (LineChange row in Changes)
        {
            text.Append(row.Line.ToString(CultureInfo.InvariantCulture));
            if (quiet)
            {
                text.Append('\t').Append(row.Status).Append('\t').Append(row.Before?.ShortSha ?? "-")
                    .Append('\t').Append(row.After?.ShortSha ?? "-").Append('\n');
                continue;
            }

            string status = row.Status switch
            {
                "before_only" => "仅基准有",
                "after_only" => "仅目标有",
                "unchanged" => "归属相同",
                "changed" => "归属变化",
                "missing" => "两侧均无",
                _ => throw new InvalidOperationException(),
            };
            text.Append("  ").Append(status).Append("  ");
            AppendSide(text, row.Before, verbose);
            text.Append(" → ");
            AppendSide(text, row.After, verbose);
            text.Append('\n');
        }
        return text.ToString();
    }

    private static void AppendSide(StringBuilder text, LineAttribution? side, bool verbose)
    {
        if (side is null)
        {
            text.Append('-');
            return;
        }
        text.Append(verbose ? side.Sha : side.ShortSha).Append(' ').Append(DisplayText.Escape(side.AuthorName));
        if (verbose)
            text.Append(" <").Append(DisplayText.Escape(side.AuthorEmail)).Append("> ").Append(DisplayText.Escape(side.CommittedAt));
        text.Append("  ").Append(DisplayText.Escape(side.OriginalPath)).Append('#')
            .Append(side.OriginalLine.ToString(CultureInfo.InvariantCulture));
    }
}
