using System.Text;
using XUtils.Cli;

namespace Diffline;

/// <summary>
/// 一次调用的差异摘要（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record DiffReport(
    string Left,
    string Right,
    bool Identical,
    int Added,
    int Deleted,
    int Changed,
    int? FirstLine,
    DiffHunk[] Hunks)
{
    /// <summary>-q 人类轨：四个整数 added deleted changed first（相同时 first 为 0）。</summary>
    internal string ToQuietLine() => $"{Added} {Deleted} {Changed} {FirstLine ?? 0}";

    /// <summary>默认人类轨摘要块（设计文档 §2.2）。</summary>
    internal StringBuilder ToHumanBlock(bool color, bool verbose, CancellationToken token = default)
    {
        var sb = new StringBuilder();
        if (verbose)
        {
            foreach (DiffHunk hunk in Hunks)
            {
                token.ThrowIfCancellationRequested();
                sb.Append(KindName(hunk.Kind));
                sb.Append(" left=");
                sb.Append(hunk.LeftStart);
                sb.Append(" right=");
                sb.Append(hunk.RightStart);
                sb.Append('\n');
            }
        }

        sb.Append($"{Label("identical", color)} {(Identical ? "true" : "false")}\n");
        sb.Append($"{Label("left", color)} {DisplayText.Escape(Left)}\n");
        sb.Append($"{Label("right", color)} {DisplayText.Escape(Right)}\n");
        sb.Append($"{Label("added", color)} {Added}\n");
        sb.Append($"{Label("deleted", color)} {Deleted}\n");
        sb.Append($"{Label("changed", color)} {Changed}\n");
        if (FirstLine is int first)
        {
            sb.Append($"{Label("first", color)} {first}\n");
        }

        return sb;
    }

    private static string KindName(HunkKind kind) => kind switch
    {
        HunkKind.Add => "add",
        HunkKind.Delete => "delete",
        _ => "change",
    };

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
