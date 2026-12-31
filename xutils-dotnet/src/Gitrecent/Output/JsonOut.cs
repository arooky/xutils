using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using XUtils.Cli;

namespace Gitrecent;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// gitrecent 为平坦设计，command 恒为工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    RecentSummary? Result,
    ErrorDto? Error);

internal sealed record NetEnvelopeDto(string Tool, string Version, string Command, bool Ok, NetSummary Result, ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(NetEnvelopeDto))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(RecentSummary))]
[JsonSerializable(typeof(CommitItem))]
[JsonSerializable(typeof(AuthorItem))]
[JsonSerializable(typeof(FileItem))]
[JsonSerializable(typeof(GroupItem))]
[JsonSerializable(typeof(HeatmapDay))]
[JsonSerializable(typeof(RangeInfo))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class GitrecentJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "gitrecent";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(GitrecentJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>摘要完成：ok=true，result 为 RecentSummary。</summary>
    internal static string Envelope(RecentSummary result)
        => Serialize(new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: true, result, Error: null));

    private static readonly GitrecentJsonContext NetContext = new(new JsonSerializerOptions(Options));

    internal static string Envelope(NetSummary result)
        => JsonSerializer.Serialize(new NetEnvelopeDto(ToolName, ToolVersion, ToolName, true, result, null),
            NetContext.NetEnvelopeDto);

    internal static string Quote(string path)
        => DisplayText.EscapeJsonControls(JsonSerializer.Serialize(path, NetContext.String));

    /// <summary>I/O / 用法失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(GitrecentException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
}
