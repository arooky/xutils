using System.Text;

namespace Diffline;

/// <summary>分块严格解码、分行并规范化。只保留最终的行，至多一行需要跨块拼接。</summary>
internal sealed class LineSplitter(bool trim, bool collapse, ComparisonStorage storage, CancellationToken token)
{
    internal const int BlockChars = 16 * 1024;
    private static readonly UTF8Encoding Utf8Strict = new(false, true);

    internal IReadOnlyList<string> Read(Stream input, string source)
    {
        // 不自动识别 UTF-16/32。首个 UTF-8 BOM 在严格解码之后剥离，拆成多次读取也同样处理。
        using var reader = new StreamReader(input, Utf8Strict, detectEncodingFromByteOrderMarks: false,
            bufferSize: BlockChars, leaveOpen: true);
        try
        {
            return Read(reader);
        }
        catch (DecoderFallbackException)
        {
            throw DifflineException.InvalidEncoding(source);
        }
    }

    internal IReadOnlyList<string> Read(TextReader reader)
    {
        var lines = new List<string>();
        var buffer = new char[BlockChars];
        StringBuilder? pending = null;
        int keep = 0;
        bool first = true, afterCr = false, inRun = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = reader.Read(buffer, 0, buffer.Length);
            token.ThrowIfCancellationRequested();
            if (count == 0) break;
            Span<char> block = buffer.AsSpan(0, count);
            if ((first && block[0] == '\uFEFF') || (afterCr && block[0] == '\n'))
                block = block[1..];
            first = afterCr = false;
            while (!block.IsEmpty)
            {
                int end = block.IndexOfAny('\r', '\n');
                if (end < 0)
                {
                    Append(block, complete: false);
                    break;
                }
                Append(block[..end], complete: true);
                bool cr = block[end] == '\r';
                block = block[(end + 1)..];
                if (!cr) continue;
                if (block.IsEmpty) afterCr = true;
                else if (block[0] == '\n') block = block[1..];
            }
        }
        // pending 也能表示被规范化为空的无换行末行。
        if (pending is not null) Append([], complete: true);
        return lines;

        void Append(Span<char> part, bool complete)
        {
            if (trim && (pending is null || pending.Length == 0)) part = part.TrimStart();
            if (collapse) part = part[..Collapse(part, ref inRun)];
            if (complete && pending is null)
            {
                if (trim) part = part.TrimEnd();
                // 连续相同的短行可直接共用字符串。只按完全相同复用，忽略大小写仍由比较阶段处理。
                string? previous = lines.Count > 0 && part.SequenceEqual(lines[^1]) ? lines[^1] : null;
                storage.RetainLine(lines, previous is null ? part.Length : 0, 0);
                lines.Add(previous ?? part.ToString());
            }
            else
            {
                int length = pending?.Length ?? 0;
                long temporary = storage.CheckPending(length + part.Length);
                // 末尾空白可能跨块。只记录最后保留的位置，遇到下一段非空白时再更新。
                int used = trim ? part.TrimEnd().Length : part.Length;
                if (used != 0) keep = length + used;
                pending ??= new StringBuilder(part.Length);
                pending.Append(part);
                if (!complete) return;
                storage.RetainLine(lines, keep, temporary);
                lines.Add(string.Create(keep, (pending, token), static (target, state) =>
                {
                    foreach (ReadOnlyMemory<char> chunk in state.pending.GetChunks())
                    {
                        state.token.ThrowIfCancellationRequested();
                        int take = Math.Min(target.Length, chunk.Length);
                        chunk.Span[..take].CopyTo(target);
                        target = target[take..];
                        if (target.IsEmpty) break;
                    }
                }));
                pending = null;
                keep = 0;
            }
            inRun = false;
        }
    }

    private static int Collapse(Span<char> chars, ref bool inRun)
    {
        int n = 0;
        foreach (char c in chars)
        {
            bool space = c is ' ' or '\t';
            if (!space || !inRun) chars[n++] = space ? ' ' : c;
            inRun = space;
        }
        return n;
    }
}
