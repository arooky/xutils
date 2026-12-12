using System.Text;

namespace Gitrecent;

internal sealed record NetChange(string Status, string Path, string? OldPath, int? Similarity);

internal sealed record NetSummary(string Repo, ResolvedRange Range, bool Renames, string? Status,
    string[] Paths, string[]? Extensions, NetChange[] Changes)
{
    public int ChangeCount => Changes.Length;

    internal string ToHuman(bool quiet, bool verbose)
    {
        var text = new StringBuilder();
        if (!quiet)
        {
            text.Append("净变化 ").Append(ChangeCount).Append(" 项\n");
            if (verbose) text.Append(Range.FromSha).Append(" → ").Append(Range.ToSha).Append('\n');
        }
        foreach (NetChange item in Changes)
        {
            text.Append(item.Status);
            if (item.OldPath is not null)
                text.Append(item.Similarity).Append("%\t").Append(JsonOut.Quote(item.OldPath));
            text.Append('\t').Append(JsonOut.Quote(item.Path)).Append('\n');
        }
        return text.ToString();
    }
}
