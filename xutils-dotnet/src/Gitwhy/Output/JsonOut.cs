using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using XUtils.Cli;

namespace Gitwhy;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// gitwhy 为平坦设计，command 恒为工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    WhyResult? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(WhyResult))]
[JsonSerializable(typeof(WhyReport))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(WhyCommit))]
[JsonSerializable(typeof(WhyCommit[]))]
[JsonSerializable(typeof(LineRangeReport))]
[JsonSerializable(typeof(LineComparison))]
[JsonSerializable(typeof(LineChange[]))]
[JsonSerializable(typeof(LineAttribution))]
[JsonSerializable(typeof(LineAttribution[]))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class GitwhyJsonContext : JsonSerializerContext;

/// <summary>
/// 按运行时形状写出 <see cref="WhyReport"/> 或 <see cref="LineRangeReport"/>，不加类型判别字段。
/// </summary>
internal sealed class WhyResultJsonConverter : JsonConverter<WhyResult>
{
    public override WhyResult? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException();

    public override void Write(Utf8JsonWriter writer, WhyResult value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case WhyReport report:
                JsonSerializer.Serialize(writer, report, GitwhyJsonContext.Default.WhyReport);
                break;
            case LineComparison comparison:
                JsonSerializer.Serialize(writer, comparison, GitwhyJsonContext.Default.LineComparison);
                break;
            case LineRangeReport range:
                JsonSerializer.Serialize(writer, range, GitwhyJsonContext.Default.LineRangeReport);
                break;
            default:
                throw new InvalidOperationException("unsupported gitwhy result");
        }
    }
}

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "gitwhy";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(GitwhyJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>查询完成：ok=true，result 与人类轨同一模型。</summary>
    internal static string Envelope(WhyResult result)
        => Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: true, result, Error: null));

    /// <summary>I/O / 用法失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(GitwhyException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    internal static string Quote(string path)
        => DisplayText.EscapeJsonControls(JsonSerializer.Serialize(path, (JsonTypeInfo<string>)Options.GetTypeInfo(typeof(string))));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
}
