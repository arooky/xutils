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
    AllowDuplicateProperties = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(ComparisonEnvelope))]
[JsonSerializable(typeof(OutputEnvelope))]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(RunRecordDto))]
[JsonSerializable(typeof(RunRecordFileDto))]
[JsonSerializable(typeof(RunRecordResultDto))]
[JsonSerializable(typeof(RunReport))]
[JsonSerializable(typeof(TailSegment))]
[JsonSerializable(typeof(ErrorDto))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class RunxJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "runx";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;
    internal const string ShowCommandName = "show";

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(RunxJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>运行完成：ok 由是否带 error 决定；非 0/超时/取消时仍携带 result。</summary>
    internal static string Envelope(RunReport result, RunxException? error = null, string? command = null)
        => Serialize(new EnvelopeDto(
            ToolName,
            ToolVersion,
            command ?? ToolName,
            Ok: error is null,
            result,
            error is null ? null : new ErrorDto(error.Code, error.Message)));

    /// <summary>
    /// 写入 run.json 的 envelope。与 <see cref="Envelope"/> 同一模型，并带 record_version。
    /// 调用方必须已去掉 env 与尾段。
    /// </summary>
    internal static string Record(RunReport result, RunxException? error)
        => SerializeRecord(new RunRecordDto(
            ToolName,
            ToolVersion,
            ToolName,
            RunRecord.FormatVersion,
            result.Digests!.Stdout,
            result.Digests.Stderr,
            Ok: error is null,
            result,
            error is null ? null : new ErrorDto(error.Code, error.Message)));

    /// <summary>未能启动或用法/输入失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(RunxException error, string? command = null)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, command ?? ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    internal static string Compare(Comparison result)
        => JsonSerializer.Serialize(new ComparisonEnvelope(ToolName, ToolVersion, "compare", result.Equal,
            result, result.Equal ? null : new ErrorDto("different", "执行记录有差异")),
            (JsonTypeInfo<ComparisonEnvelope>)Options.GetTypeInfo(typeof(ComparisonEnvelope)));

    internal static string Output(OutputSlice result)
        => JsonSerializer.Serialize(new OutputEnvelope(ToolName, ToolVersion, "output", true, result, null),
            (JsonTypeInfo<OutputEnvelope>)Options.GetTypeInfo(typeof(OutputEnvelope)));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));

    private static string SerializeRecord(RunRecordDto record)
        => JsonSerializer.Serialize(record, (JsonTypeInfo<RunRecordDto>)Options.GetTypeInfo(typeof(RunRecordDto)));
}
