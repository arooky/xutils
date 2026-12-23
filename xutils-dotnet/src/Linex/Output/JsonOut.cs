using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Linex;

/// <summary>JSON envelope 的错误对象（conventions §3.2：code + message）。</summary>
internal sealed record ErrorDto(string Code, string Message);

/// <summary>
/// JSON envelope（conventions §3.2）：tool / version / command / ok / result / error。
/// linex 为平坦设计，command 恒为工具名本身。
/// </summary>
internal sealed record EnvelopeDto(
    string Tool,
    string Version,
    string Command,
    bool Ok,
    LineReport? Result,
    ErrorDto? Error);

/// <summary>
/// System.Text.Json 源生成上下文（conventions §9.1：AOT 下禁用反射式序列化）。
/// snake_case 命名策略在编译期固化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(EnvelopeDto))]
[JsonSerializable(typeof(LineReport))]
[JsonSerializable(typeof(FileStat))]
[JsonSerializable(typeof(LongLineHit))]
[JsonSerializable(typeof(HistogramCounts))]
[JsonSerializable(typeof(TextMetrics))]
[JsonSerializable(typeof(SkipError))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class LinexJsonContext : JsonSerializerContext;

/// <summary>JSON 轨输出（conventions §3.2；平坦设计仅需 envelope 形态）。</summary>
internal static class JsonOut
{
    internal const string ToolName = "linex";
    internal const string ToolVersion = global::XUtils.Build.ToolVersion.Value;

    /// <summary>基于源生成上下文的序列化选项；仅追加宽松转义器（中文等非 ASCII 字符不转义）。</summary>
    private static readonly JsonSerializerOptions Options = new(LinexJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>统计完成：ok 跟随 result.Errors 是否为空。</summary>
    private static EnvelopeDto CreateEnvelope(LineReport result)
    {
        ErrorDto? error = result.Ok
            ? null
            : new ErrorDto("partial_failure", $"{result.Errors.Count} path(s) skipped");
        return new EnvelopeDto(ToolName, ToolVersion, ToolName, Ok: result.Ok, result, error);
    }

    internal static string Envelope(LineReport result) => Serialize(CreateEnvelope(result));

    // 不构造整份 UTF-16 报告。输出仍经过已装配的标准流，保留终端编码和断管处理。
    internal static void WriteEnvelope(LineReport result, TextWriter output)
    {
        using var stream = new JsonTextStream(output);
        JsonSerializer.Serialize(stream, CreateEnvelope(result), EnvelopeType);
        stream.Finish();
        output.WriteLine();
    }

    /// <summary>I/O / 用法失败：ok=false、result=null。</summary>
    internal static string FailEnvelope(LinexException error)
        => Serialize(new EnvelopeDto(
            ToolName, ToolVersion, ToolName, Ok: false, Result: null, new ErrorDto(error.Code, error.Message)));

    private static JsonTypeInfo<EnvelopeDto> EnvelopeType => (JsonTypeInfo<EnvelopeDto>)Options.GetTypeInfo(typeof(EnvelopeDto));

    private static string Serialize(EnvelopeDto envelope) => JsonSerializer.Serialize(envelope, EnvelopeType);

    private sealed class JsonTextStream(TextWriter output) : Stream
    {
        private readonly Decoder decoder = new UTF8Encoding(false, true).GetDecoder();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> bytes)
        {
            Span<char> chars = stackalloc char[4096];
            while (!bytes.IsEmpty)
            {
                decoder.Convert(bytes, chars, flush: false, out int used, out int written, out _);
                output.Write(chars[..written]);
                bytes = bytes[used..];
            }
        }

        internal void Finish() => decoder.GetChars([], Span<char>.Empty, flush: true);
        public override void Flush() => output.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
