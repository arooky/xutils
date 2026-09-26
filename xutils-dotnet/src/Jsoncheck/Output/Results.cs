using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jsoncheck;

/// <summary>一条重复对象键命中（设计文档 §2.2 / §4.2）。</summary>
internal sealed record DuplicateHit(
    string Pointer,
    string Key,
    int Line,
    int Column,
    int Occurrence);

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
    string? Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Pretty = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    DuplicateHit[]? Duplicates = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? Get = null,
    [property: JsonIgnore]
    string? ErrorCode = null)
{
    internal static CheckResult Ok(
        string source,
        string rootKind,
        int? propertyCount,
        int? elementCount,
        int depth,
        int bytes,
        string? pretty = null,
        DuplicateHit[]? duplicates = null,
        JsonElement? get = null)
        => new(
            source,
            Valid: true,
            rootKind,
            propertyCount,
            elementCount,
            depth,
            bytes,
            Line: null,
            Column: null,
            Message: null,
            pretty,
            duplicates,
            get);

    internal static CheckResult Invalid(string source, int bytes, int line, int column, string message)
        => new(
            source,
            Valid: false,
            RootKind: null,
            PropertyCount: null,
            ElementCount: null,
            Depth: null,
            bytes,
            line,
            column,
            message);

    internal static CheckResult DuplicateKeys(
        string source,
        string rootKind,
        int? propertyCount,
        int? elementCount,
        int depth,
        int bytes,
        DuplicateHit[] duplicates,
        string? pretty)
    {
        DuplicateHit first = duplicates[0];
        return new(
            source,
            Valid: false,
            rootKind,
            propertyCount,
            elementCount,
            depth,
            bytes,
            first.Line,
            first.Column,
            $"duplicate object key '{first.Key}'",
            pretty,
            duplicates);
    }

    internal static CheckResult PointerNotFound(
        string source,
        string rootKind,
        int? propertyCount,
        int? elementCount,
        int depth,
        int bytes,
        string pointer)
        => new(
            source,
            Valid: false,
            rootKind,
            propertyCount,
            elementCount,
            depth,
            bytes,
            Line: null,
            Column: null,
            Message: $"JSON Pointer '{pointer}' not found",
            ErrorCode: "not_found");

    /// <summary>-q 人类轨：仅 valid / invalid 一词。</summary>
    internal string ToQuietLine() => Valid ? "valid" : "invalid";

    /// <summary>多文件人类轨：每文件一行摘要（设计文档 §2.2）。</summary>
    internal string ToHumanLine(bool color)
    {
        var sb = new StringBuilder();
        sb.Append(Valid ? Status("valid", color, ok: true) : Status("invalid", color, ok: false));
        sb.Append("  ");
        sb.Append(Source);
        if (Valid)
        {
            sb.Append("  ");
            sb.Append(RootKind);
            if (PropertyCount is int properties)
            {
                sb.Append("  properties=");
                sb.Append(properties);
            }
            if (ElementCount is int elements)
            {
                sb.Append("  elements=");
                sb.Append(elements);
            }
            sb.Append("  depth=");
            sb.Append(Depth);
            sb.Append("  bytes=");
            sb.Append(Bytes);
        }
        else
        {
            sb.Append("  line=");
            sb.Append(Line);
            sb.Append("  column=");
            sb.Append(Column);
            sb.Append("  ");
            sb.Append(OneLine(Message));
        }
        sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>多文件 I/O 失败行：error  source  code。</summary>
    internal static string ToIoErrorLine(string source, string code, bool color)
    {
        string status = color ? "\e[31merror\e[0m" : "error";
        return $"{status}  {source}  {code}\n";
    }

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
            if (Line is int line)
            {
                sb.Append($"{Label("line", color)} {line}\n");
            }
            if (Column is int column)
            {
                sb.Append($"{Label("column", color)} {column}\n");
            }
            sb.Append($"{Label("message", color)} {OneLine(Message)}\n");
            if (Duplicates is { Length: > 0 } hits)
            {
                sb.Append($"{Label("duplicates", color)} {hits.Length}\n");
                foreach (DuplicateHit hit in hits)
                {
                    sb.Append($"{Label("pointer", color)} {OneLine(hit.Pointer)}\n");
                    sb.Append($"{Label("key", color)} {OneLine(hit.Key)}\n");
                    sb.Append($"{Label("line", color)} {hit.Line}\n");
                    sb.Append($"{Label("column", color)} {hit.Column}\n");
                    sb.Append($"{Label("occurrence", color)} {hit.Occurrence}\n");
                }
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// 人类轨按行对齐。诊断文案里的 CR/LF 折成空格；机器轨仍保留原始字符。
    /// </summary>
    private static string OneLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        return text.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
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
