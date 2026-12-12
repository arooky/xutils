using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>
/// JSON 语法与基本结构校验（设计文档 §2.2）：纯函数，零 I/O。
/// 输入为 UTF-8 字节（可含 BOM）；输出人类轨与机器轨共用的 <see cref="CheckResult"/>。
/// </summary>
internal static class JsonChecker
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
    };

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
    };

    private static readonly JsonWriterOptions PrettyWriterOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonWriterOptions CompactWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>六个根类型名。JSON true/false 都对应 boolean；字符串 "null" 是类型名，不是未指定。</summary>
    internal static bool IsRootTypeName(string value)
        => value is "object" or "array" or "string" or "number" or "boolean" or "null";

    /// <summary>
    /// 校验一份 JSON 文档。非法 UTF-8 抛 <see cref="JsoncheckException"/>（退出码 3）；
    /// 语法失败返回 <c>valid=false</c> 的结果（由调用方映射退出码 1），不抛。
    /// 顺序固定：严格解码与语法 → 显式重复键检查 → 原文档根类型断言 → Pointer 语法 → 逐段求值。
    /// 类型断言使用同一次 <see cref="JsonDocument"/> 的根，不第二次解析，也不改成断言取出的节点。
    /// <paramref name="jsonPointer"/> 非空时仅在语法、重复键与根类型都通过后求值；非法指针语法抛退出码 3。
    /// 被引用的对象成员不唯一时返回 <c>ambiguous_pointer</c>，不选取任一候选值。
    /// </summary>
    internal static CheckResult Check(
        ReadOnlySpan<byte> utf8,
        string source,
        bool pretty = false,
        bool duplicateKeys = false,
        string? jsonPointer = null,
        string? expectedType = null,
        bool sortKeys = false,
        bool allowLeadingBom = true,
        PointerAssertion[]? assertions = null)
    {
        // jsonl 记录不允许前导 BOM。非法 UTF-8 先于 BOM 拒绝，避免把坏字节交给剥 BOM 路径。
        if (!allowLeadingBom)
        {
            EnsureUtf8(utf8, source);
            if (HasBom(utf8))
            {
                return CheckResult.Invalid(
                    source,
                    utf8.Length,
                    line: 1,
                    column: 1,
                    message: "UTF-8 BOM is not allowed in a JSONL record",
                    expectedType);
            }
        }

        ReadOnlySpan<byte> payload = StripBom(utf8);
        int bytes = payload.Length;
        EnsureUtf8(payload, source);

        try
        {
            using JsonDocument doc = JsonDocument.Parse(payload.ToArray(), ParseOptions);
            JsonElement root = doc.RootElement;
            string kind = RootKind(root.ValueKind);
            int? propertyCount = root.ValueKind == JsonValueKind.Object ? CountProperties(root) : null;
            int? elementCount = root.ValueKind == JsonValueKind.Array ? root.GetArrayLength() : null;
            int depth = MeasureDepth(root);
            string? prettyText = pretty ? FormatPretty(root, sortKeys) : null;
            DuplicateHit[]? duplicates = duplicateKeys ? FindDuplicateKeys(payload) : null;
            if (duplicates is { Length: > 0 })
            {
                return CheckResult.DuplicateKeys(
                    source,
                    kind,
                    propertyCount,
                    elementCount,
                    depth,
                    bytes,
                    duplicates,
                    prettyText,
                    expectedType);
            }

            if (expectedType is not null
                && !string.Equals(kind, expectedType, StringComparison.Ordinal))
            {
                return CheckResult.TypeMismatch(
                    source,
                    kind,
                    propertyCount,
                    elementCount,
                    depth,
                    bytes,
                    expectedType,
                    prettyText,
                    duplicates);
            }

            JsonElement? getValue = null;
            if (jsonPointer is not null)
            {
                if (!JsonPointer.TryParse(jsonPointer, out string[] tokens, out string? pointerError))
                {
                    throw JsoncheckException.InvalidPointer(pointerError ?? "invalid JSON Pointer");
                }

                switch (JsonPointer.Evaluate(root, tokens, out JsonElement found, out string? ambiguousMember))
                {
                    case PointerEvaluation.Missing:
                        return CheckResult.PointerNotFound(
                            source,
                            kind,
                            propertyCount,
                            elementCount,
                            depth,
                            bytes,
                            jsonPointer,
                            expectedType);
                    case PointerEvaluation.Ambiguous:
                        return CheckResult.AmbiguousPointer(
                            source,
                            kind,
                            propertyCount,
                            elementCount,
                            depth,
                            bytes,
                            jsonPointer,
                            ambiguousMember ?? "",
                            expectedType);
                    default:
                        getValue = found.Clone();
                        break;
                }
            }

            CheckResult result = CheckResult.Ok(
                source,
                kind,
                propertyCount,
                elementCount,
                depth,
                bytes,
                prettyText,
                duplicates,
                getValue,
                expectedType);
            if (assertions is not { Length: > 0 })
            {
                return result;
            }

            var items = new AssertionResult[assertions.Length];
            int failures = 0;
            for (int i = 0; i < assertions.Length; i++)
            {
                items[i] = assertions[i].Evaluate(root);
                if (!items[i].Passed) failures++;
            }

            return result with
            {
                Assertions = items,
                Valid = failures == 0,
                ErrorCode = failures == 0 ? null : "assertion_failed",
                Message = failures == 0 ? null : $"{items.Length} 条节点断言中有 {failures} 条未通过",
            };
        }
        catch (JsonException ex)
        {
            int line = ToOneBased(ex.LineNumber);
            int column = ToOneBased(ex.BytePositionInLine);
            string message = ex.Message;
            return CheckResult.Invalid(source, bytes, line, column, message, expectedType);
        }
    }

    /// <summary>
    /// 取出出错行。非法 UTF-8 返回 false，不把原始字节送进会抛错的严格解码后再冒泡。
    /// </summary>
    internal static bool TryGetErrorLine(ReadOnlySpan<byte> utf8, int line1Based, out string line)
    {
        try
        {
            line = ErrorLine(utf8, line1Based);
            return true;
        }
        catch (DecoderFallbackException)
        {
            line = "";
            return false;
        }
    }

    /// <summary>从原始 UTF-8（可含 BOM）取出出错行文本，供 -v 摘录。行号 1-based。</summary>
    internal static string ErrorLine(ReadOnlySpan<byte> utf8, int line1Based)
    {
        ReadOnlySpan<byte> payload = StripBom(utf8);
        int current = 1;
        int start = 0;
        for (int i = 0; i <= payload.Length; i++)
        {
            bool atEnd = i == payload.Length;
            bool isLf = !atEnd && payload[i] == (byte)'\n';
            if (!atEnd && !isLf) continue;
            if (current == line1Based)
            {
                int end = i;
                if (end > start && payload[end - 1] == (byte)'\r') end--;
                return Utf8Strict.GetString(payload[start..end]);
            }
            current++;
            start = i + 1;
        }
        return "";
    }

    /// <summary>
    /// 美化重序列化（2 空格、LF、末尾换行）。<paramref name="sortKeys"/> 时递归按解码后键名 Ordinal 稳定排序对象成员，
    /// 重复键全部保留且保持原相对顺序；数组元素不重排。
    /// </summary>
    internal static string FormatPretty(JsonElement root, bool sortKeys = false)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, PrettyWriterOptions))
        {
            if (sortKeys)
            {
                WriteSorted(root, writer);
            }
            else
            {
                root.WriteTo(writer);
            }
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WriteSorted(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var members = new List<(string Name, JsonElement Value)>();
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    members.Add((property.Name, property.Value));
                }

                writer.WriteStartObject();
                // OrderBy 是稳定排序：同名键按原文出现顺序写出，不丢键。
                foreach ((string name, JsonElement value) in members.OrderBy(m => m.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(name);
                    WriteSorted(value, writer);
                }
                writer.WriteEndObject();
                break;
            }
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement child in element.EnumerateArray())
                {
                    WriteSorted(child, writer);
                }
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>把节点重序列化为紧凑 JSON 并追加末尾 LF（设计文档 §2.2 --get 人类轨）。</summary>
    internal static string FormatCompact(JsonElement node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, CompactWriterOptions))
        {
            node.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>
    /// 在原始字节上扫描重复对象键（设计文档 §2.2）。用 Utf8JsonReader 才能给出每次多余出现的行列。
    /// </summary>
    internal static DuplicateHit[] FindDuplicateKeys(ReadOnlySpan<byte> payload)
    {
        var hits = new List<DuplicateHit>();
        var reader = new Utf8JsonReader(payload, ReaderOptions);
        var scopes = new List<Scope>();
        var path = new List<string>();

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    BeginValue(scopes, path);
                    scopes.Add(new Scope(isArray: false));
                    break;
                case JsonTokenType.StartArray:
                    BeginValue(scopes, path);
                    scopes.Add(new Scope(isArray: true));
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    if (scopes.Count > 0)
                    {
                        scopes.RemoveAt(scopes.Count - 1);
                    }
                    EndValue(path);
                    break;
                case JsonTokenType.PropertyName:
                {
                    string key = reader.GetString() ?? "";
                    Scope obj = scopes[^1];
                    obj.Keys!.TryGetValue(key, out int n);
                    n++;
                    obj.Keys[key] = n;
                    if (n >= 2)
                    {
                        (int line, int col) = OffsetToLineColumn(payload, checked((int)reader.TokenStartIndex));
                        hits.Add(new DuplicateHit(FormatPointer(path, key), key, line, col, n));
                    }
                    obj.PendingProperty = key;
                    break;
                }
                case JsonTokenType.String:
                case JsonTokenType.Number:
                case JsonTokenType.True:
                case JsonTokenType.False:
                case JsonTokenType.Null:
                    BeginValue(scopes, path);
                    EndValue(path);
                    break;
            }
        }

        return hits.ToArray();
    }

    private static void BeginValue(List<Scope> scopes, List<string> path)
    {
        if (scopes.Count == 0)
        {
            return;
        }

        Scope parent = scopes[^1];
        if (parent.IsArray)
        {
            path.Add(parent.ArrayIndex.ToString());
            parent.ArrayIndex++;
        }
        else
        {
            path.Add(parent.PendingProperty ?? "");
            parent.PendingProperty = null;
        }
    }

    private static void EndValue(List<string> path)
    {
        if (path.Count == 0)
        {
            return;
        }

        path.RemoveAt(path.Count - 1);
    }

    private static string FormatPointer(List<string> path, string key)
    {
        var sb = new StringBuilder();
        foreach (string segment in path)
        {
            sb.Append('/');
            sb.Append(EscapePointerSegment(segment));
        }

        sb.Append('/');
        sb.Append(EscapePointerSegment(key));
        return sb.ToString();
    }

    private static string EscapePointerSegment(string segment)
        => segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static (int Line, int Column) OffsetToLineColumn(ReadOnlySpan<byte> payload, int offset)
    {
        int line = 1;
        int column = 1;
        int limit = Math.Min(offset, payload.Length);
        for (int i = 0; i < limit; i++)
        {
            if (payload[i] == (byte)'\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }

        return (line, column);
    }

    private sealed class Scope(bool isArray)
    {
        internal bool IsArray { get; } = isArray;
        internal Dictionary<string, int>? Keys { get; } = isArray
            ? null
            : new Dictionary<string, int>(StringComparer.Ordinal);
        internal int ArrayIndex { get; set; }
        internal string? PendingProperty { get; set; }
    }

    private static void EnsureUtf8(ReadOnlySpan<byte> utf8, string source)
    {
        try
        {
            _ = Utf8Strict.GetCharCount(utf8);
        }
        catch (DecoderFallbackException)
        {
            throw JsoncheckException.InvalidEncoding(source);
        }
    }

    private static bool HasBom(ReadOnlySpan<byte> utf8)
        => utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF;

    private static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> utf8)
        => HasBom(utf8) ? utf8[3..] : utf8;

    private static int ToOneBased(long? zeroBased)
        => (int)Math.Max(0, zeroBased ?? 0) + 1;

    internal static string RootKind(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null => "null",
        _ => "null",
    };

    private static int CountProperties(JsonElement obj)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            seen.Add(property.Name);
        }

        return seen.Count;
    }

    /// <summary>最大嵌套深度：标量与空容器为 1（设计文档 §2.2）。</summary>
    private static int MeasureDepth(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                int depth = 1;
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    depth = Math.Max(depth, 1 + MeasureDepth(property.Value));
                }
                return depth;
            }
            case JsonValueKind.Array:
            {
                int depth = 1;
                foreach (JsonElement child in element.EnumerateArray())
                {
                    depth = Math.Max(depth, 1 + MeasureDepth(child));
                }
                return depth;
            }
            default:
                return 1;
        }
    }
}
