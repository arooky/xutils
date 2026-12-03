using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Timex;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// timex 为平坦设计（无子命令），command 恒为工具名本身。
/// result 为强类型 <see cref="TimexResult"/>，无需 JsonElement 中转。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    TimexResult? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(TimexResult))]
[JsonSerializable(typeof(RunTiming))]
[JsonSerializable(typeof(TimingStatistics))]
[JsonSerializable(typeof(ResourceSnapshot))]
[JsonSerializable(typeof(EnvironmentDto))]
[JsonSerializable(typeof(SamplingSummary))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class TimexJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "timex";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(TimexJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>成功轨：ok=true、error=null，result 为完整计时结果。</summary>
    internal static string Envelope(TimexResult result)
        => Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: true, result, Error: null));

    /// <summary>失败轨：ok=false、result=null，error 携带机器码与人类消息。</summary>
    internal static string FailEnvelope(string code, string message)
        => Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(code, message)));

    /// <summary>统一走带转义器的源生成元数据（无反射，AOT 安全）。</summary>
    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
}
