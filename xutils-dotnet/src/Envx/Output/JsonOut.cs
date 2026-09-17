using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Envx;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>拆分条目 DTO（设计文档 §4.2）。</summary>
internal sealed record EnvEntryDto(int Index, string Raw, bool Missing, int? DuplicateOf);

/// <summary>
/// 机器轨 result（设计文档 §4.2）。未拆分字段为 null，避免两套模型。
/// </summary>
internal sealed record EnvResultDto(
    string Name,
    bool Exists,
    string? Value,
    bool Split,
    string? Separator,
    int? Count,
    int? Missing,
    int? Duplicates,
    EnvEntryDto[]? Entries);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// envx 为平坦设计，command 恒为工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    EnvResultDto? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(EnvResultDto))]
[JsonSerializable(typeof(EnvEntryDto))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class EnvxJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "envx";
    internal const string ToolVersion = "0.1.0";

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(EnvxJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>查询完成：ok 仅在变量已设置时为 true；未设置时 result 与 error 同时非空。</summary>
    internal static string Envelope(EnvReport result)
    {
        EnvEntryDto[]? entries = null;
        string? separator = null;
        int? count = null;
        int? missing = null;
        int? duplicates = null;
        if (result.Split && result.Exists)
        {
            separator = result.Separator;
            count = result.Count;
            missing = result.MissingCount;
            duplicates = result.DuplicateCount;
            entries = result.Entries is null
                ? []
                : [.. result.Entries.Select(e => new EnvEntryDto(e.Index, e.Raw, e.Missing, e.DuplicateOf))];
        }

        var dto = new EnvResultDto(
            result.Name,
            result.Exists,
            result.Value,
            result.Split,
            separator,
            count,
            missing,
            duplicates,
            entries);
        bool ok = result.Exists;
        ErrorDto? error = ok ? null : new ErrorDto("not_set", "environment variable is not set");
        return Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: ok, dto, error));
    }

    /// <summary>用法 / 输入失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(EnvxException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
}
