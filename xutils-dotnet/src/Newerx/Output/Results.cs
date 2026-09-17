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
    NewerSide Newer)
{
    /// <summary>-q 人类轨：一行 first / second / equal。</summary>
    internal string ToQuietLine() => SideName(Newer);

    /// <summary>默认人类轨摘要块（设计文档 §2.2）。</summary>
    internal string ToHumanBlock(bool color, bool verbose)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("newer", color)} {SideName(Newer)}\n");
        sb.Append($"{Label("first", color)} {First}\n");
        sb.Append($"{Label("second", color)} {Second}\n");
        sb.Append($"{Label("first_mtime", color)} {FormatMtime(FirstMtime)}\n");
        sb.Append($"{Label("second_mtime", color)} {FormatMtime(SecondMtime)}\n");
        if (verbose)
        {
            sb.Append($"{Label("first_ticks", color)} {FirstMtime.Ticks}\n");
            sb.Append($"{Label("second_ticks", color)} {SecondMtime.Ticks}\n");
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

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(13);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
