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

            for (int i = 0; i < n; i++)
            {
                byte b = chunk[i];
                if (b != (byte)'\n')
                {
                    Span<byte> slot = pending.GetSpan(1);
                    slot[0] = b;
                    pending.Advance(1);
                    continue;
                }

                yield return new JsonlFrame(line, CopyWithoutTerminatorCr(pending.WrittenSpan));
                pending.Clear();
                line = checked(line + 1);
            }
        }

        if (pending.WrittenCount > 0)
        {
            yield return new JsonlFrame(line, pending.WrittenSpan.ToArray());
        }
    }

    /// <summary>LF 已经分开；若内容以 CR 结尾，那是 CRLF 的终止 CR，不计入记录。</summary>
    private static byte[] CopyWithoutTerminatorCr(ReadOnlySpan<byte> content)
    {
        if (content.Length > 0 && content[^1] == (byte)'\r')
        {
            content = content[..^1];
        }

        return content.ToArray();
    }
}
