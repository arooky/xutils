using System.Text;
using System.Text.Json.Serialization;

namespace Gitrecent;

internal sealed record NetChange(string Status, string Path, string? OldPath, int? Similarity);

internal sealed record NetSummary(string Repo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ResolvedRange? Range,
    bool Renames, string? Status, string[] Paths, string[]? Extensions, NetChange[] Changes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source = null)
{
    public int ChangeCount => Changes.Length;

    internal string ToHuman(bool quiet, bool verbose)
    {
        var text = new StringBuilder();
        if (!quiet)
        {
            text.Append(Source switch
            {
                "staged" => "已暂存",
                "unstaged" => "未暂存",
                "untracked" => "未跟踪",
                _ => "净变化",
            }).Append(' ').Append(ChangeCount).Append(" 项\n");
            if (verbose && Range is not null) text.Append(Range.FromSha).Append(" → ").Append(Range.ToSha).Append('\n');
            else if (verbose) text.Append("仓库 ").Append(JsonOut.Quote(Repo)).Append('\n');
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
