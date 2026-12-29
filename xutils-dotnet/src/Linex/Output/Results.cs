using System.Text;
using System.Text.Json.Serialization;

namespace Linex;

/// <summary>单个计入文件的行统计（设计文档 §4.2）。四桶不进 items JSON。</summary>
internal sealed record FileStat(
    string Path,
    int Lines,
    int Empty,
    int Nonempty,
    int Longest,
    [property: JsonIgnore] int Bucket0To40 = 0,
    [property: JsonIgnore] int Bucket41To80 = 0,
    [property: JsonIgnore] int Bucket81To120 = 0,
    [property: JsonIgnore] int Bucket121Plus = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    TextMetrics? Metrics = null,
    [property: JsonIgnore] int? LongestLine = null);

/// <summary>
/// 固定四桶行长分布（设计文档 §2.2 / §4.2）。键名即桶界。
/// 多文件汇总按 64 位整数表示；JSON 仍是 number。
/// </summary>
internal sealed record HistogramCounts(
    [property: JsonPropertyName("0-40")] long Bucket0To40,
    [property: JsonPropertyName("41-80")] long Bucket41To80,
    [property: JsonPropertyName("81-120")] long Bucket81To120,
    [property: JsonPropertyName("121+")] long Bucket121Plus);

/// <summary>一条超长行命中（设计文档 §2.2 / §4.2）。</summary>
internal sealed record LongLineHit(string Path, int Line, int Length);

/// <summary>目录展开中跳过的项。</summary>
internal sealed record SkipError(string Path, string Code, string Message);

/// <summary>
/// 一次调用的汇总报告（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// <see cref="Lines"/> / <see cref="Empty"/> / <see cref="Nonempty"/> 为 64 位汇总；
/// 文件数、最长行与 <see cref="FileStat"/> 仍为 32 位。
/// </summary>
internal sealed record LineReport(
    int Files,
    long Lines,
    long Empty,
    long Nonempty,
    int Longest,
    string? LongestPath,
    IReadOnlyList<FileStat> Items,
    IReadOnlyList<SkipError> Errors,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? LongerThan = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<LongLineHit>? Hits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    HistogramCounts? Histogram = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    TextMetrics? Metrics = null,
    LongLineHit? LongestAt = null)
{
    internal bool Ok => Errors.Count == 0;

    /// <summary>-q 人类轨：四个整数；启用文本量度时在其后追加 bytes scalars words。</summary>
    internal string ToQuietLine()
    {
        if (Metrics is TextMetrics metrics)
        {
            return $"{Lines} {Empty} {Nonempty} {Longest} {metrics.Bytes} {metrics.Scalars} {metrics.Words}";
        }

        return $"{Lines} {Empty} {Nonempty} {Longest}";
    }

    /// <summary>默认人类轨摘要块（设计文档 §2.2）。</summary>
    internal string ToHumanBlock(bool color, bool verbose)
    {
        var sb = new StringBuilder();
        if (verbose)
        {
            foreach (FileStat item in Items)
            {
                sb.Append(Pad(item.Lines));
                sb.Append(' ');
                sb.Append(Pad(item.Empty));
                sb.Append(' ');
                sb.Append(Pad(item.Nonempty));
                sb.Append(' ');
                sb.Append(Pad(item.Longest));
                if (item.Metrics is TextMetrics fileMetrics)
                {
                    sb.Append(' ');
                    sb.Append(Pad(fileMetrics.Bytes));
                    sb.Append(' ');
                    sb.Append(Pad(fileMetrics.Scalars));
                    sb.Append(' ');
                    sb.Append(Pad(fileMetrics.Words));
                }

                sb.Append(' ');
                sb.Append(item.Path);
                sb.Append('\n');
            }
        }

        sb.Append($"{Label("files", color)} {Files}\n");
        sb.Append($"{Label("lines", color)} {Lines}\n");
        sb.Append($"{Label("empty", color)} {Empty}\n");
        sb.Append($"{Label("nonempty", color)} {Nonempty}\n");
        sb.Append($"{Label("longest", color)} {Longest}\n");
        if (LongestPath is not null)
        {
            sb.Append($"{Label("longest_in", color)} {LongestPath}\n");
        }
        if (verbose)
        {
            string position = LongestAt is { } hit ? $"{hit.Path}:{hit.Line}" : "无行";
            sb.Append($"{Label("longest_at", color)} {position}\n");
        }

        if (Metrics is TextMetrics metrics)
        {
            sb.Append($"{Label("bytes", color)} {metrics.Bytes}\n");
            sb.Append($"{Label("scalars", color)} {metrics.Scalars}\n");
            sb.Append($"{Label("words", color)} {metrics.Words}\n");
        }

        return sb.ToString();
    }

    /// <summary>--longer-than 人类轨：每行 path:line length。</summary>
    internal string ToLongerThanHuman()
    {
        if (Hits is null || Hits.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (LongLineHit hit in Hits)
        {
            sb.Append(hit.Path);
            sb.Append(':');
            sb.Append(hit.Line);
            sb.Append(' ');
            sb.Append(hit.Length);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>--longer-than -q：每行 path:line。</summary>
    internal string ToLongerThanQuiet()
    {
        if (Hits is null || Hits.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (LongLineHit hit in Hits)
        {
            sb.Append(hit.Path);
            sb.Append(':');
            sb.Append(hit.Line);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>--histogram 人类轨：四行桶计数（设计文档 §2.2）。</summary>
    internal string ToHistogramHuman(bool color)
    {
        HistogramCounts h = Histogram ?? new HistogramCounts(0, 0, 0, 0);
        var sb = new StringBuilder();
        sb.Append($"{Label("0-40", color)} {h.Bucket0To40}\n");
        sb.Append($"{Label("41-80", color)} {h.Bucket41To80}\n");
        sb.Append($"{Label("81-120", color)} {h.Bucket81To120}\n");
        sb.Append($"{Label("121+", color)} {h.Bucket121Plus}\n");
        return sb.ToString();
    }

    /// <summary>--histogram -q：一行四个桶计数。</summary>
    internal string ToHistogramQuiet()
    {
        HistogramCounts h = Histogram ?? new HistogramCounts(0, 0, 0, 0);
        return $"{h.Bucket0To40} {h.Bucket41To80} {h.Bucket81To120} {h.Bucket121Plus}";
    }

    private static string Pad(long value) => value.ToString().PadLeft(7);

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
