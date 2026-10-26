using System.Text;

namespace Newerx;

/// <summary>
/// 一次调用的 mtime 比较报告（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record NewerReport(
    string First,
    string Second,
    DateTime FirstMtime,
    DateTime SecondMtime,
    NewerSide Newer,
    string? FirstEvidencePath = null,
    string? SecondEvidencePath = null)
{
    /// <summary>-q 人类轨：一行 first / second / equal。不输出证据路径。</summary>
    internal string ToQuietLine() => SideName(Newer);

    /// <summary>默认人类轨摘要块（设计文档 §2.2）。缺省五行间距保持 13 列；仅递归时加宽并追加证据路径。</summary>
    internal string ToHumanBlock(bool color, bool verbose)
    {
        bool recursive = FirstEvidencePath is not null;
        int width = recursive ? 21 : 13;
        var sb = new StringBuilder();
        sb.Append($"{Label("newer", color, width)} {SideName(Newer)}\n");
        sb.Append($"{Label("first", color, width)} {First}\n");
        sb.Append($"{Label("second", color, width)} {Second}\n");
        sb.Append($"{Label("first_mtime", color, width)} {FormatMtime(FirstMtime)}\n");
        sb.Append($"{Label("second_mtime", color, width)} {FormatMtime(SecondMtime)}\n");
        if (recursive)
        {
            sb.Append($"{Label("first_evidence_path", color, width)} {FirstEvidencePath}\n");
            sb.Append($"{Label("second_evidence_path", color, width)} {SecondEvidencePath}\n");
        }

        if (verbose)
        {
            sb.Append($"{Label("first_ticks", color, width)} {FirstMtime.Ticks}\n");
            sb.Append($"{Label("second_ticks", color, width)} {SecondMtime.Ticks}\n");
        }

        return sb.ToString();
    }

    internal static string SideName(NewerSide side) => side switch
    {
        NewerSide.First => "first",
        NewerSide.Second => "second",
        _ => "equal",
    };

    internal static string FormatMtime(DateTime utc)
        => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ");

    private static string Label(string name, bool color, int width)
    {
        string padded = name.PadRight(width);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
