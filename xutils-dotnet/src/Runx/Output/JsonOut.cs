using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Runx;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// runx 为平坦设计，command 恒为工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    RunReport? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(RunReport))]
[JsonSerializable(typeof(TailSegment))]
[JsonSerializable(typeof(ErrorDto))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class RunxJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "runx";
    internal const string ToolVersion = "0.4.0";

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(RunxJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>运行完成：ok 由是否带 error 决定；非 0/超时/取消时仍携带 result。</summary>
    internal static string Envelope(RunReport result, RunxException? error = null)
        => Serialize(new EnvelopeDto(
            ToolName,
            ToolVersion,
            ToolName,
            Ok: error is null,
            result,
            error is null ? null : new ErrorDto(error.Code, error.Message)));

    /// <summary>未能启动或用法/输入失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(RunxException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
}
