using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Newerx;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// 机器轨 result（设计文档 §4.2）：mtime 以 UTC ISO-8601 字符串写出，避免反射匿名类型。
/// </summary>
internal sealed record NewerResultDto(
    string First,
    string Second,
    string FirstMtime,
    string SecondMtime,
    string Newer);

/// <summary>仅 --recursive 成功时的 result。证据路径是额外字段，缺省 DTO 不含这些键。</summary>
internal sealed record RecursiveNewerResultDto(
    string First,
    string Second,
    string FirstMtime,
    string SecondMtime,
    string Newer,
    string FirstEvidencePath,
    string SecondEvidencePath);

/// <summary>递归成功时的 envelope。键集合与 <see cref="EnvelopeDto"/> 相同，result 带证据路径。</summary>
internal sealed record RecursiveEnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    RecursiveNewerResultDto? Result,
    ErrorDto? Error);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// newerx 为平坦设计，command 恒为工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    NewerResultDto? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(RecursiveEnvelopeDto))]
[JsonSerializable(typeof(NewerResultDto))]
[JsonSerializable(typeof(RecursiveNewerResultDto))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class NewerxJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "newerx";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(NewerxJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>比较完成：ok 仅在第一参数严格更新时为 true；否则 result 与 error 同时非空。</summary>
    internal static string Envelope(NewerReport result)
    {
        bool ok = result.Newer == NewerSide.First;
        ErrorDto? error = result.Newer switch
        {
            NewerSide.First => null,
            NewerSide.Second => new ErrorDto("not_newer", "first is not newer"),
            _ => new ErrorDto("equal", "mtime is equal"),
        };
        if (result.FirstEvidencePath is not null && result.SecondEvidencePath is not null)
        {
            var recursive = new RecursiveNewerResultDto(
                result.First,
                result.Second,
                NewerReport.FormatMtime(result.FirstMtime),
                NewerReport.FormatMtime(result.SecondMtime),
                NewerReport.SideName(result.Newer),
                result.FirstEvidencePath,
                result.SecondEvidencePath);
            return Serialize(new RecursiveEnvelopeDto(ToolName, ToolVersion, ToolName, Ok: ok, recursive, error));
        }

        var dto = new NewerResultDto(
            result.First,
            result.Second,
            NewerReport.FormatMtime(result.FirstMtime),
            NewerReport.FormatMtime(result.SecondMtime),
            NewerReport.SideName(result.Newer));
        return Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: ok, dto, error));
    }

    /// <summary>I/O / 用法失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(NewerxException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));

    private static string Serialize(RecursiveEnvelopeDto envelope)
        => JsonSerializer.Serialize(
            envelope,
            (JsonTypeInfo<RecursiveEnvelopeDto>)Options.GetTypeInfo(typeof(RecursiveEnvelopeDto)));
}
