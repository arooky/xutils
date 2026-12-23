using System.Buffers;

namespace Jsoncheck;

/// <summary>需要完整模型时才保存整行。超出数组可表示长度时仍记实际行号和字节数。</summary>
internal readonly record struct JsonlFrame(long RecordLine, byte[] Content, long? Oversized = null);

internal static class JsonlFramer
{
    internal const int DefaultBufferSize = 8192;
    private static readonly byte[] Cr = [(byte)'\r'];
    private readonly record struct Part(ReadOnlyMemory<byte> Content, bool Final);

    /// <summary>片段只在下一次读取前有效。LF 分帧，只有紧贴 LF 的一个 CR 属于终止符。</summary>
    private static IEnumerable<Part> Parts(Stream stream, int bufferSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bufferSize, 1);
        var chunk = new byte[bufferSize];
        bool pendingCr = false, partial = false;
        while (true)
        {
            int n = stream.Read(chunk, 0, chunk.Length);
            if (n == 0) break;
            if (pendingCr && chunk[0] != '\n') yield return new(Cr, false);
            pendingCr = false;
            int start = 0;
            while (start < n)
            {
                int lf = chunk.AsSpan(start, n - start).IndexOf((byte)'\n');
                partial = lf < 0;
                int end = partial ? n : start + lf;
                int length = end - start;
                if (length > 0 && chunk[end - 1] == '\r')
                {
                    length--;
                    pendingCr = partial;
                }
                if (length != 0 || !partial) yield return new(chunk.AsMemory(start, length), !partial);
                start = end + 1;
            }
        }
        if (partial) yield return new(pendingCr ? Cr : ReadOnlyMemory<byte>.Empty, true);
    }

    internal static IEnumerable<(CheckResult Result, ErrorExcerpt? Excerpt)> Validate(Stream stream,
        string source, string? expectedType, bool verbose, int bufferSize = DefaultBufferSize)
    {
        long line = 1;
        byte[]? workspace = null;
        JsonValidation? validation = null;
        ErrorExcerpt? excerpt = null;
        foreach (Part part in Parts(stream, bufferSize))
        {
            if (validation is null)
            {
                excerpt = verbose ? new() : null;
                if (!part.Final) workspace ??= new byte[JsonValidation.Block];
                validation = new(source, expectedType, line, excerpt, workspace);
            }
            validation.Append(part.Content.Span, part.Final);
            if (!part.Final) continue;
            yield return (validation.Finish() with { RecordLine = line }, excerpt);
            validation = null;
            line = checked(line + 1);
        }
    }

    /// <summary>完整模型每次只保留当前行。交出的数组不随下一次读取改变。</summary>
    internal static IEnumerable<JsonlFrame> Read(Stream stream, int bufferSize = DefaultBufferSize,
        long firstRecordLine = 1, int? maxBytes = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(firstRecordLine, 1);
        int limit = maxBytes ?? Array.MaxLength;
        var pending = new ArrayBufferWriter<byte>();
        long line = firstRecordLine, length = 0;
        foreach (Part part in Parts(stream, bufferSize))
        {
            length = checked(length + part.Content.Length);
            if (length > limit)
            {
                if (pending.WrittenCount != 0) pending = new();
                if (!part.Final) continue;
                yield return new(line, [], length);
            }
            else if (part.Final)
            {
                byte[] content = GC.AllocateUninitializedArray<byte>((int)length);
                pending.WrittenSpan.CopyTo(content);
                part.Content.Span.CopyTo(content.AsSpan(pending.WrittenCount));
                if (pending.Capacity > JsonValidation.Block * 2) pending = new();
                else pending.ResetWrittenCount();
                yield return new(line, content);
            }
            else
            {
                pending.Write(part.Content.Span);
                continue;
            }
            length = 0;
            line = checked(line + 1);
        }
    }
}
