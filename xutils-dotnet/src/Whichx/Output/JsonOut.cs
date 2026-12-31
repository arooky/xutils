using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Whichx;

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
[JsonSerializable(typeof(ResolveResult))]
[JsonSerializable(typeof(ExtendedResolveResult))]
[JsonSerializable(typeof(BatchErrorLine))]
[JsonSerializable(typeof(PathReportResult))]
public sealed partial class WhichxJsonContext : JsonSerializerContext;

/// <summary>快照解析专用源生成上下文（AOT 下禁用反射式序列化，conventions §9.1）。</summary>
[JsonSourceGenerationOptions(
    // 按绑定的 DTO 属性查重，未知字段及其嵌套内容仍跳过。
    AllowDuplicateProperties = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(EnvSnapshotDto))]
internal sealed partial class EnvSnapshotJsonContext : JsonSerializerContext;

/// <summary>
/// ExtendedCandidate 的手写序列化（AOT 安全，无反射）：path / directory / path_index 恒输出；
/// trace 仅在 --trace 请求时输出，file_version 仅在 --probe-version 请求时输出
/// （字段名与嵌套对象手写，保证未请求时整体省略、探测无结果时输出显式 null，
/// 设计文档 §4.2）。只写不读（whichx 不反序列化自身输出）。
/// </summary>
public sealed class ExtendedCandidateConverter : JsonConverter<ExtendedCandidate>
{
    public override ExtendedCandidate Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException("ExtendedCandidate 仅用于输出序列化");

    public override void Write(Utf8JsonWriter writer, ExtendedCandidate value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("path", value.Path);
        writer.WriteString("directory", value.Directory);
        writer.WriteNumber("path_index", value.PathIndex);
        if (value.WhyRequested && value.Shadow is ShadowDto shadow)
        {
            writer.WriteStartObject("shadow");
            writer.WriteString("kind", shadow.Kind);
            writer.WriteNumber("by", shadow.By);
            writer.WriteEndObject();
        }
        if (value.Trace is TraceDto trace)
        {
            writer.WriteStartObject("trace");
            writer.WriteString("type", trace.Type);
            if (trace.Target is null)
            {
                writer.WriteNull("target");
            }
            else
            {
                writer.WriteString("target", trace.Target);
            }
            writer.WriteStartArray("chain");
            foreach (string hop in trace.Chain)
            {
                writer.WriteStringValue(hop);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        if (value.VersionProbed)
        {
            if (value.FileVersion is null)
            {
                writer.WriteNull("file_version");
            }
            else
            {
                writer.WriteString("file_version", value.FileVersion);
            }
        }
        if (value.StatProbed)
        {
            if (value.SizeBytes is long size)
                writer.WriteNumber("size_bytes", size);
            else
                writer.WriteNull("size_bytes");
            if (value.ModifiedUtc is string modified)
                writer.WriteString("modified_utc", modified);
            else
                writer.WriteNull("modified_utc");
        }
        if (value.HashProbed)
        {
            if (value.ContentHash is string hash)
                writer.WriteString("content_hash", hash);
            else
                writer.WriteNull("content_hash");
        }
        if (value.RelativeRequested)
        {
            if (value.Relative is string rel)
                writer.WriteString("relative", rel);
            else
                writer.WriteNull("relative");
        }
        writer.WriteEndObject();
    }
}

/// <summary>
/// ExtendedResolveResult 手写序列化（AOT 安全）：command / selected / candidates 恒输出；
/// selection / lookup 仅 --why 请求时出现（设计文档 §2.8.5）。
/// </summary>
public sealed class ExtendedResolveResultConverter : JsonConverter<ExtendedResolveResult>
{
    public override ExtendedResolveResult Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException("ExtendedResolveResult 仅用于输出序列化");

    public override void Write(Utf8JsonWriter writer, ExtendedResolveResult value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("command", value.Command);
        if (value.Selected is null)
        {
            writer.WriteNull("selected");
        }
        else
        {
            writer.WriteString("selected", value.Selected);
        }
        writer.WritePropertyName("candidates");
        writer.WriteStartArray();
        var candidateConverter = new ExtendedCandidateConverter();
        foreach (ExtendedCandidate candidate in value.Candidates)
        {
            candidateConverter.Write(writer, candidate, options);
        }
        writer.WriteEndArray();
        if (value.Selection is SelectionDto selection)
        {
            writer.WriteStartObject("selection");
            writer.WriteNumber("path_index", selection.PathIndex);
            if (selection.Extension is null)
            {
                writer.WriteNull("extension");
            }
            else
            {
                writer.WriteString("extension", selection.Extension);
            }
            writer.WriteEndObject();
        }
        if (value.Lookup is LookupDto lookup)
        {
            writer.WriteStartObject("lookup");
            writer.WriteString("scope", lookup.Scope);
            writer.WriteStartArray("skipped");
            foreach (string token in lookup.Skipped)
            {
                writer.WriteStringValue(token);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }
}

/// <summary>JSON 轨输出（docs/conventions.md §3.2；envelope 与 JSONL 两种形态）。</summary>
public static class JsonOut
{
    public const string ToolName = "whichx";
    public const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(WhichxJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 单次调用：完整 envelope。ok 由 error 有无决定；
    /// not_found 时 result 与 error 同时非空（设计文档 §4.1 定稿决策：未命中仍保留 result）。
    /// </summary>
    public static string Envelope(string command, object? result, WhichxException? error = null)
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
