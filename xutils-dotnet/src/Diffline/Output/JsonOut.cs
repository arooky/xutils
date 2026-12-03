using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Diffline;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// diffline 为平坦设计，command 恒为工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    DiffReport? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(DiffReport))]
[JsonSerializable(typeof(DiffHunk))]
[JsonSerializable(typeof(HunkKind))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class DifflineJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "diffline";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(DifflineJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>比较完成：ok 跟随 identical；有差异时 result 与 error 同时非空。</summary>
    internal static string Envelope(DiffReport result)
    {
        ErrorDto? error = result.Identical
            ? null
            : new ErrorDto("different", "files differ");
        return Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: result.Identical, result, error));
    }

    /// <summary>I/O / 用法失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(DifflineException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
}
