using System.Text;
using System.Text.Encodings.Web;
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

/// <summary>仅记录指针、类型和检查结果，不复制节点内容。类型名 "null" 和未命中的 null 不同。</summary>
internal sealed record AssertionResult(
    string Pointer,
    string? ExpectedType,
    string? ActualType,
    bool Passed,
    string? ErrorCode);

/// <summary>
/// 单次校验结果（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record CheckResult(
    string Source,
    bool Valid,
    string? RootKind,
    int? PropertyCount,
    long? ElementCount,
    int? Depth,
    long Bytes,
    long? Line,
    long? Column,
    string? Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Pretty = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    DuplicateHit[]? Duplicates = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? Get = null,
    /// <summary>所要求的根类型。未传 --expect-type 时为 null，序列化时省略；字符串 "null" 表示期望 JSON null。</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ExpectedType = null,
    /// <summary>jsonl 记录在该路径实例内的物理行号（从 1 开始，64 位）。json 模式为 null，序列化时省略。</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    long? RecordLine = null,
    [property: JsonIgnore]
    string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    AssertionResult[]? Assertions = null)
{
    internal static CheckResult Ok(
        string source,
        string rootKind,
        int? propertyCount,
        long? elementCount,
        int depth,
        long bytes,
        string? pretty = null,
        DuplicateHit[]? duplicates = null,
        JsonElement? get = null,
        string? expectedType = null)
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
            get,
            expectedType);

    internal static CheckResult Invalid(
        string source, long bytes, long line, long column, string message, string? expectedType = null)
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
            message,
            ExpectedType: expectedType);

    internal static CheckResult DuplicateKeys(
        string source,
        string rootKind,
        int? propertyCount,
        long? elementCount,
        int depth,
        long bytes,
        DuplicateHit[] duplicates,
        string? pretty,
        string? expectedType = null)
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
            duplicates,
            ExpectedType: expectedType);
    }

    /// <summary>
    /// 根类型不符（设计文档 §2.2）。保留真实结构字段，不编造行列。
    /// pretty / duplicates 沿用语法已通过后的既有保留规则。
    /// </summary>
    internal static CheckResult TypeMismatch(
        string source,
        string rootKind,
        int? propertyCount,
        long? elementCount,
        int depth,
        long bytes,
        string expectedType,
        string? pretty,
        DuplicateHit[]? duplicates)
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
            Message: $"expected root type '{expectedType}', found '{rootKind}'",
            pretty,
            duplicates,
            Get: null,
            expectedType,
            ErrorCode: "type_mismatch");

    internal static CheckResult PointerNotFound(
        string source,
        string rootKind,
        int? propertyCount,
        long? elementCount,
        int depth,
        long bytes,
        string pointer,
        string? expectedType = null)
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
            ExpectedType: expectedType,
            ErrorCode: "not_found");

    /// <summary>
    /// 引用了当前对象中不唯一的成员（RFC 6901 §4）。保留结构统计，不编造行列，不写入任一候选值。
    /// </summary>
    internal static CheckResult AmbiguousPointer(
        string source,
        string rootKind,
        int? propertyCount,
        long? elementCount,
        int depth,
        long bytes,
        string pointer,
        string member,
        string? expectedType = null)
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
            Message: $"JSON Pointer '{pointer}' is ambiguous; object member '{member}' is not unique",
            ExpectedType: expectedType,
            ErrorCode: "ambiguous_pointer");

    /// <summary>
    /// jsonl 记录不是严格 UTF-8。保留 source、行号和原始内容长度，不编造结构或行列。
    /// </summary>
    internal static CheckResult InvalidEncoding(string source, long bytes, long recordLine)
        => RecordError(source, bytes, recordLine, JsoncheckException.InvalidEncoding(source));

    internal static CheckResult RecordError(string source, long bytes, long recordLine, JsoncheckException error)
        => new(
            source,
            Valid: false,
            RootKind: null,
            PropertyCount: null,
            ElementCount: null,
            Depth: null,
            bytes,
            Line: null,
            Column: null,
            Message: error.Message,
            RecordLine: recordLine,
            ErrorCode: error.Code);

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
            if (ElementCount is long elements)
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
            // 语法失败与重复键失败有行列。根类型不符没有位置，不能印出空的 line= / column=。
            if (Line is long line)
            {
                sb.Append("  line=");
                sb.Append(line);
            }

            if (Column is long column)
            {
                sb.Append("  column=");
                sb.Append(column);
            }

            sb.Append("  ");
            sb.Append(OneLine(Message));
        }
        AppendAssertions(sb, inline: true);
        sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// jsonl 人类轨：每条记录一行。成功只有状态、source 和 record_line；
    /// 失败再附记录内行列（若有）和消息，不印空的 line= / column=。
    /// </summary>
    internal string ToJsonlLine(bool color)
    {
        var sb = new StringBuilder();
        sb.Append(Valid ? Status("valid", color, ok: true) : Status("invalid", color, ok: false));
        sb.Append("  ");
        sb.Append(Source);
        sb.Append("  record_line=");
        sb.Append(RecordLine);
        if (!Valid)
        {
            if (Line is long line)
            {
                sb.Append("  line=");
                sb.Append(line);
            }

            if (Column is long column)
            {
                sb.Append("  column=");
                sb.Append(column);
            }

            sb.Append("  ");
            sb.Append(OneLine(Message));
        }

        AppendAssertions(sb, inline: true);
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
            if (ElementCount is long elements)
            {
                sb.Append($"{Label("elements", color)} {elements}\n");
            }
            sb.Append($"{Label("depth", color)} {Depth}\n");
            sb.Append($"{Label("bytes", color)} {Bytes}\n");
        }
        else
        {
            if (Line is long line)
            {
                sb.Append($"{Label("line", color)} {line}\n");
            }
            if (Column is long column)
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
        AppendAssertions(sb, inline: false);
        return sb.ToString();
    }

    private void AppendAssertions(StringBuilder sb, bool inline)
    {
        if (Assertions is null) return;
        for (int i = 0; i < Assertions.Length; i++)
        {
            AssertionResult item = Assertions[i];
            JsonEncodedText pointer = JsonEncodedText.Encode(item.Pointer, JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
            if (inline) sb.Append("  ");
            sb.Append($"assert[{i + 1}] pointer=\"{pointer}\" expected={item.ExpectedType ?? "exists"}");
            sb.Append($" actual={item.ActualType ?? "-"} status={item.ErrorCode ?? "passed"}");
            if (!inline) sb.Append('\n');
        }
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
