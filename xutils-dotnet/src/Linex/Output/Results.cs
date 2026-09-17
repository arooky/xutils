using System.Text;

namespace Linex;

/// <summary>单个计入文件的行统计（设计文档 §4.2）。</summary>
internal sealed record FileStat(string Path, int Lines, int Empty, int Nonempty, int Longest);

/// <summary>目录展开中跳过的项。</summary>
internal sealed record SkipError(string Path, string Code, string Message);

/// <summary>
/// 一次调用的汇总报告（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record LineReport(
    int Files,
    int Lines,
    int Empty,
    int Nonempty,
    int Longest,
    string? LongestPath,
    FileStat[] Items,
    SkipError[] Errors)
{
    internal bool Ok => Errors.Length == 0;

    /// <summary>-q 人类轨：四个整数。</summary>
    internal string ToQuietLine() => $"{Lines} {Empty} {Nonempty} {Longest}";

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

        return sb.ToString();
    }

    private static string Pad(int value) => value.ToString().PadLeft(7);

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
