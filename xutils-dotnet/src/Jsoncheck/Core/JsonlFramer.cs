using System.Buffers;

namespace Jsoncheck;

/// <summary>一条 JSONL 记录：物理行号，以及不含行终止符的原始内容。</summary>
internal readonly record struct JsonlFrame(long RecordLine, byte[] Content);

/// <summary>
/// 按原始字节以 LF 分帧。CRLF 的终止 CR 不计入内容；末尾没有 LF 的最后一条仍交出；
/// 末尾单独的 LF 不额外制造空记录。不解码、不校验 JSON。
/// </summary>
internal static class JsonlFramer
{
    internal const int DefaultBufferSize = 8192;

    /// <summary>
    /// 增量读取。<paramref name="firstRecordLine"/> 用于验证 64 位行号，正常调用从 1 开始。
    /// 单条记录会留在内存里；不承诺无限长的单条记录。
    /// </summary>
    internal static IEnumerable<JsonlFrame> Read(Stream stream, int bufferSize = DefaultBufferSize, long firstRecordLine = 1)
    {
        if (bufferSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferSize));
        }

        if (firstRecordLine < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(firstRecordLine));
        }

        var pending = new ArrayBufferWriter<byte>();
        var chunk = new byte[bufferSize];
        long line = firstRecordLine;
        while (true)
        {
            int n = stream.Read(chunk, 0, chunk.Length);
            if (n == 0)
            {
                break;
            }

            int start = 0;
            while (start < n)
            {
                int length = chunk.AsSpan(start, n - start).IndexOf((byte)'\n');
                if (length < 0)
                {
                    // 只有块末尚未遇到 LF 的片段需要暂存。
                    pending.Write(chunk.AsSpan(start, n - start));
                    break;
                }

                byte[] content = CopyRecord(pending.WrittenSpan, chunk.AsSpan(start, length));
                pending.ResetWrittenCount();
                start += length + 1;
                yield return new JsonlFrame(line, content);
                line = checked(line + 1);
            }
        }

        if (pending.WrittenCount > 0)
        {
            yield return new JsonlFrame(line, pending.WrittenSpan.ToArray());
        }
    }

    // 已找到 LF。若它在块首，配对的 CR 可能留在上一块。
    private static byte[] CopyRecord(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> tail)
    {
        if (!tail.IsEmpty)
        {
            if (tail[^1] == (byte)'\r') tail = tail[..^1];
        }
        else if (!prefix.IsEmpty && prefix[^1] == (byte)'\r')
        {
            prefix = prefix[..^1];
        }

        if (prefix.IsEmpty) return tail.ToArray();
        byte[] content = GC.AllocateUninitializedArray<byte>(checked(prefix.Length + tail.Length));
        prefix.CopyTo(content);
        tail.CopyTo(content.AsSpan(prefix.Length));
        return content;
    }
}
