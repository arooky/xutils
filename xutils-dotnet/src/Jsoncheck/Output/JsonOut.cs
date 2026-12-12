using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Jsoncheck;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// 原校验入口的 command 保持工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    CheckResult? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(QualityEnvelope))]
[JsonSerializable(typeof(BaselineEnvelope))]
[JsonSerializable(typeof(DiffEnvelope))]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(CheckResult))]
[JsonSerializable(typeof(AssertionResult))]
[JsonSerializable(typeof(AssertionResult[]))]
[JsonSerializable(typeof(DuplicateHit))]
[JsonSerializable(typeof(DuplicateHit[]))]
[JsonSerializable(typeof(ErrorDto))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(JsonElement?))]
internal sealed partial class JsoncheckJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "jsoncheck";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(JsoncheckJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>检查完成：ok 跟随 result.Valid；语法失败时 result 与 error 同时非空（设计文档 §4.1）。</summary>
    internal static string Envelope(CheckResult result)
    {
        ErrorDto? error = result.Valid
            ? null
            : result.ErrorCode is string code
                ? new ErrorDto(code, result.Message ?? code)
                : result.Duplicates is { Length: > 0 }
                    ? new ErrorDto("duplicate_keys", result.Message ?? "duplicate object keys")
                    : new ErrorDto("invalid_json", result.Message ?? "invalid JSON");
        return Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: result.Valid, result, error));
    }

    /// <summary>I/O / 用法失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(JsoncheckException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static ErrorDto? ComparisonError(DiffResult? result, JsoncheckException? failure)
        => failure is not null ? new ErrorDto(failure.Code, failure.Message)
            : result is { Equal: false } ? new ErrorDto("structure_mismatch", "两份 JSON 的结构不同。") : null;

    internal static string Quality(QualityReport? report, string? code, string message)
    {
        var error = code is null ? null : new ErrorDto(code, message);
        return JsonSerializer.Serialize(new QualityEnvelope(ToolName, ToolVersion, "quality", error is null, report, error),
            (JsonTypeInfo<QualityEnvelope>)Options.GetTypeInfo(typeof(QualityEnvelope)));
    }

    internal static string Baseline(string? source, long? line, DiffResult? result, JsoncheckException? failure)
    {
        var error = ComparisonError(result, failure);
        return JsonSerializer.Serialize(new BaselineEnvelope(ToolName, ToolVersion, "baseline", error is null,
            source, line, result, error), (JsonTypeInfo<BaselineEnvelope>)Options.GetTypeInfo(typeof(BaselineEnvelope)));
    }

    internal static string Diff(DiffResult? result, JsoncheckException? failure = null)
    {
        var error = ComparisonError(result, failure);
        return JsonSerializer.Serialize(new DiffEnvelope(ToolName, ToolVersion, "diff", error is null, result, error),
            (JsonTypeInfo<DiffEnvelope>)Options.GetTypeInfo(typeof(DiffEnvelope)));
    }

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
}
