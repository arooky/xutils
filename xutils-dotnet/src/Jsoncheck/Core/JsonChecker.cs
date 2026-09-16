using System.Text;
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

    /// <summary>
    /// 校验一份 JSON 文档。非法 UTF-8 抛 <see cref="JsoncheckException"/>（退出码 3）；
    /// 语法失败返回 <c>valid=false</c> 的结果（由调用方映射退出码 1），不抛。
    /// </summary>
    internal static CheckResult Check(ReadOnlySpan<byte> utf8, string source)
    {
        ReadOnlySpan<byte> payload = StripBom(utf8);
        int bytes = payload.Length;
        try
        {
            _ = Utf8Strict.GetCharCount(payload);
        }
        catch (DecoderFallbackException)
        {
            throw JsoncheckException.InvalidEncoding(source);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(payload.ToArray(), ParseOptions);
            JsonElement root = doc.RootElement;
            return CheckResult.Ok(
                source,
                RootKind(root.ValueKind),
                propertyCount: root.ValueKind == JsonValueKind.Object ? CountProperties(root) : null,
                elementCount: root.ValueKind == JsonValueKind.Array ? root.GetArrayLength() : null,
                depth: MeasureDepth(root),
                bytes);
        }
        catch (JsonException ex)
        {
            int line = ToOneBased(ex.LineNumber);
            int column = ToOneBased(ex.BytePositionInLine);
            string message = ex.Message;
            return CheckResult.Invalid(source, bytes, line, column, message);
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

    private static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> utf8)
        => utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF
            ? utf8[3..]
            : utf8;

    private static int ToOneBased(long? zeroBased)
        => (int)Math.Max(0, zeroBased ?? 0) + 1;

    private static string RootKind(JsonValueKind kind) => kind switch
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
        int n = 0;
        foreach (JsonProperty _ in obj.EnumerateObject()) n++;
        return n;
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
