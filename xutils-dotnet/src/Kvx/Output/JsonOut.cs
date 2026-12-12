using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Kvx;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：result 先经源生成序列化为 JsonElement 再嵌入，
/// 以支持 inspect/get/diff/check 各种 result（对齐 pathx）。
/// </summary>
internal sealed record EnvelopeDto(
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
    AllowDuplicateProperties = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(InspectResult))]
[JsonSerializable(typeof(GetResult))]
[JsonSerializable(typeof(DiffResult))]
[JsonSerializable(typeof(KeyDiffResult))]
[JsonSerializable(typeof(CheckResult))]
[JsonSerializable(typeof(RuleFile))]
[JsonSerializable(typeof(KvAssignment))]
[JsonSerializable(typeof(DiffChange))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class KvxJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "kvx";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(KvxJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 写出 envelope。业务结果与错误可同时非空（get 缺键 / diff 有差异）。
    /// </summary>
    internal static string Envelope(string command, object? result, KvxException? error = null)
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

    /// <summary>从带转义器的选项中取源生成元数据（无反射，AOT 安全）。</summary>
    private static JsonTypeInfo TypeInfo(Type type) => Options.GetTypeInfo(type);
}
