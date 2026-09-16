using System.Text;

namespace Jsoncheck;

/// <summary>
/// 单次校验结果（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record CheckResult(
    string Source,
    bool Valid,
    string? RootKind,
    int? PropertyCount,
    int? ElementCount,
    int? Depth,
    int Bytes,
    int? Line,
    int? Column,
    string? Message)
{
    internal static CheckResult Ok(
        string source, string rootKind, int? propertyCount, int? elementCount, int depth, int bytes)
        => new(source, Valid: true, rootKind, propertyCount, elementCount, depth, bytes, Line: null, Column: null, Message: null);

    internal static CheckResult Invalid(string source, int bytes, int line, int column, string message)
        => new(source, Valid: false, RootKind: null, PropertyCount: null, ElementCount: null, Depth: null, bytes, line, column, message);

    /// <summary>-q 人类轨：仅 valid / invalid 一词。</summary>
    internal string ToQuietLine() => Valid ? "valid" : "invalid";

    /// <summary>默认人类轨摘要块（设计文档 §2.2）。</summary>
    internal string ToHumanBlock(bool color)
    {
        var sb = new StringBuilder();
        sb.Append(Valid ? Status("valid", color, ok: true) : Status("invalid", color, ok: false));
        sb.Append('\n');
        sb.Append($"{Label("source", color)} {Source}\n");
        if (Valid)
        {
            sb.Append($"{Label("root_kind", color)} {RootKind}\n");
            if (PropertyCount is int properties)
            {
                sb.Append($"{Label("properties", color)} {properties}\n");
            }
            if (ElementCount is int elements)
            {
                sb.Append($"{Label("elements", color)} {elements}\n");
            }
            sb.Append($"{Label("depth", color)} {Depth}\n");
            sb.Append($"{Label("bytes", color)} {Bytes}\n");
        }
        else
        {
            sb.Append($"{Label("line", color)} {Line}\n");
            sb.Append($"{Label("column", color)} {Column}\n");
            sb.Append($"{Label("message", color)} {Message}\n");
        }
        return sb.ToString();
    }

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(10);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }

    private static string Status(string text, bool color, bool ok)
    {
        if (!color) return text;
        string code = ok ? "32" : "31";
        return $"\e[{code}m{text}\e[0m";
    }
}
