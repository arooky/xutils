using System.Buffers;
using System.Text;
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
    internal static void WriteEnvelope(TextWriter output, DiffReport result, CancellationToken token)
    {
        ErrorDto? error = result.Identical
            ? null
            : new ErrorDto("different", "files differ");
        var envelope = new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: result.Identical, result, error);
        var buffer = new StagedJson(token);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Options.Encoder }))
            JsonSerializer.Serialize(writer, envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));
        buffer.WriteTo(output);
    }

    /// <summary>I/O / 用法失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(DifflineException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static string Serialize(EnvelopeDto envelope)
        => JsonSerializer.Serialize(envelope, (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto)));

    // 源生成序列化器直接写入分段 UTF-8 暂存区。先完成整个对象再提交，避免半截成功结果后跟取消错误。
    private sealed class StagedJson(CancellationToken token) : IBufferWriter<byte>
    {
        private readonly List<ReadOnlyMemory<byte>> blocks = [];
        private byte[] current = [];

        public void Advance(int count)
        {
            token.ThrowIfCancellationRequested();
            if (count > 0) blocks.Add(current.AsMemory(0, count));
            current = [];
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            token.ThrowIfCancellationRequested();
            if (current.Length < Math.Max(1, sizeHint)) current = new byte[Math.Max(4096, sizeHint)];
            return current;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        internal void WriteTo(TextWriter output)
        {
            var decoder = Encoding.UTF8.GetDecoder();
            Span<char> chars = stackalloc char[2048];
            token.ThrowIfCancellationRequested();
            // 写出一旦开始就完成该对象；标准流故障仍交由统一入口处理。
            foreach (var block in blocks)
            {
                ReadOnlySpan<byte> remaining = block.Span;
                while (!remaining.IsEmpty)
                {
                    decoder.Convert(remaining, chars, false, out int used, out int written, out _);
                    output.Write(chars[..written]);
                    remaining = remaining[used..];
                }
            }
            output.WriteLine();
        }
    }
}
