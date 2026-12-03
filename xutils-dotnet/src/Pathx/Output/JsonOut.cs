using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Pathx;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
public sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2 / 设计文档 §4.1）：
/// result 先经源生成序列化为 JsonElement，再嵌入 envelope，保持 AOT 兼容的同时支持任意子命令 result。
/// </summary>
public sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    JsonElement? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(NormalizeResult))]
[JsonSerializable(typeof(AbsoluteResult))]
[JsonSerializable(typeof(RelativeResult))]
[JsonSerializable(typeof(SplitResult))]
[JsonSerializable(typeof(IsAbsResult))]
[JsonSerializable(typeof(SameResult))]
[JsonSerializable(typeof(ResolveResult))]
[JsonSerializable(typeof(ConvertResult))]
[JsonSerializable(typeof(UriResult))]
[JsonSerializable(typeof(QuoteResult))]
[JsonSerializable(typeof(BasenameResult))]
[JsonSerializable(typeof(JoinResult))]
[JsonSerializable(typeof(DirnameResult))]
[JsonSerializable(typeof(IsUnderResult))]
[JsonSerializable(typeof(CommonPathResult))]
[JsonSerializable(typeof(ChangeExtensionResult))]
public sealed partial class PathxJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（docs/conventions.md §3.2；envelope 与 JSONL 两种形态）。</summary>
public static class JsonOut
{
    public const string ToolName = "pathx";
    public const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(PathxJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>单路径调用：完整 envelope（成功时 error 为 null，失败时 result 为 null）。</summary>
    public static string Envelope(string command, object? result, PathxException? error = null)
    {
        JsonElement? resultElement = result is null
            ? null
            : JsonSerializer.SerializeToElement(result, TypeInfo(result.GetType()));
        var envelope = new EnvelopeDto(
            ToolName,
            ToolVersion,
            command,
            Ok: error is null,
            resultElement,
            error is null ? null : new ErrorDto(error.Code, error.Message));
        return JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)TypeInfo(typeof(EnvelopeDto)));
    }

    /// <summary>stdin 批处理：JSONL，每行一个完整 result 对象，不带外层 envelope（设计文档 §2.4）。</summary>
    public static string Line(object result)
        => JsonSerializer.Serialize(result, TypeInfo(result.GetType()));

    /// <summary>从带转义器的选项中取源生成元数据（无反射，AOT 安全）。</summary>
    private static JsonTypeInfo TypeInfo(Type type) => Options.GetTypeInfo(type);
}
