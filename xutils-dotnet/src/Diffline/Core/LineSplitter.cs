using System.Text;

namespace Diffline;

/// <summary>分块严格解码、分行并规范化。只保留最终的行，至多一行需要跨块拼接。</summary>
internal sealed class LineSplitter(bool trim, bool collapse, ComparisonStorage storage, CancellationToken token)
{
    internal const int BlockChars = 16 * 1024;
    private static readonly UTF8Encoding Utf8Strict = new(false, true);

    internal IReadOnlyList<LineText> Read(Stream input, string source)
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

    internal IReadOnlyList<LineText> Read(TextReader reader)
    {
        var lines = new List<LineText>();
        var buffer = new char[BlockChars];
        PendingLine? pending = null;
        string?[]? recent = null;
        int keep = 0;
        bool first = true, afterCr = false, inRun = false, continued = false;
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
        // 即使规范化后为空，无换行末行仍算一行。
        if (continued) Append([], complete: true);
        return lines;

        void Append(Span<char> part, bool complete)
        {
            if (trim && (!continued || pending!.Length == 0)) part = part.TrimStart();
            if (collapse) part = part[..Collapse(part, ref inRun)];
            if (complete && !continued)
            {
                if (trim) part = part.TrimEnd();
                // 复用已保留行的引用。槽位碰撞只会少复用，必须逐字相同才能共用。
                string? match = lines.Count == 0 ? null : lines[^1].Short;
                int slot = -1;
                if (!part.SequenceEqual(match))
                {
                    match = null;
                    if (lines.Count >= 64 && !part.IsEmpty)
                    {
                        recent ??= new string?[256];
                        // 槽位决定实际保留的字符串数，不能让随机哈希种子改变预算边界。
                        slot = (part.Length * 31 + part[0] * 17 + part[part.Length / 2] * 7 + part[^1]) & 255;
                        if (part.SequenceEqual(recent[slot])) match = recent[slot];
                    }
                }
                storage.RetainLine(lines, match is null ? part.Length : 0);
                string value = match ?? part.ToString();
                lines.Add(new LineText(value));
                if (slot >= 0) recent![slot] = value;
            }
            else
            {
                int length = pending?.Length ?? 0;
                storage.CheckPending(length + part.Length);
                // 末尾空白可能跨块。只记录最后保留的位置，遇到下一段非空白时再更新。
                int used = trim ? part.TrimEnd().Length : part.Length;
                if (used != 0) keep = length + used;
                pending ??= new PendingLine();
                pending.Append(part);
                continued = !complete;
                if (!complete) return;
                storage.RetainLine(lines, keep);
                lines.Add(pending.Finish(keep, token));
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
