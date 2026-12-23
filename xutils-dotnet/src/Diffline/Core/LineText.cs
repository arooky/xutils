namespace Diffline;

/// <summary>每行只存一个引用。短行指向字符串，长行指向按相同规则切分的字符串数组。</summary>
internal readonly struct LineText
{
    private readonly object text;

    internal LineText(string value) => text = value;
    internal LineText(string[] segments) => text = segments;
    internal string? Short => text as string;

    internal bool Equals(LineText other, StringComparison comparison, CancellationToken token)
    {
        if (ReferenceEquals(text, other.text)) return true;
        if (text is string s) return string.Equals(s, other.Short, comparison);
        return SegmentsEqual((string[])text, other, comparison, token);
    }

    private static bool SegmentsEqual(string[] a, LineText other, StringComparison comparison, CancellationToken token)
    {
        if (other.text is not string[] b || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!string.Equals(a[i], b[i], comparison)) return false;
        }
        return true;
    }

    internal int GetHashCode(StringComparison comparison, CancellationToken token)
    {
        return text is string s ? s.GetHashCode(comparison) : HashSegments((string[])text, comparison, token);
    }

    private static int HashSegments(string[] segments, StringComparison comparison, CancellationToken token)
    {
        var hash = new HashCode();
        foreach (string part in segments)
        {
            token.ThrowIfCancellationRequested();
            hash.Add(part.GetHashCode(comparison));
        }
        return hash.ToHashCode();
    }

    public override string ToString() => Short ?? string.Concat((string[])text);
}

/// <summary>按规范化后的行首切段，不依赖源文件字节数、读取块边界或换行类型。</summary>
internal sealed class PendingLine
{
    private const int Width = LineSplitter.BlockChars;
    private readonly char[] tail = new char[Width + 1];
    private readonly List<string> parts = [];
    private int used;
    internal int Length { get; private set; }

    internal void Append(ReadOnlySpan<char> span)
    {
        Length += span.Length;
        while (!span.IsEmpty)
        {
            if (used == Width)
            {
                // OrdinalIgnoreCase 需要完整的 UTF-16 代理对，段末必要时多收一个代码单元。
                if (char.IsHighSurrogate(tail[used - 1]) && char.IsLowSurrogate(span[0]))
                {
                    tail[used++] = span[0];
                    span = span[1..];
                }
                string block = parts.Count > 0 && tail.AsSpan(0, used).SequenceEqual(parts[^1])
                    ? parts[^1] : new string(tail, 0, used);
                parts.Add(block);
                used = 0;
            }
            int take = Math.Min(span.Length, Width - used);
            span[..take].CopyTo(tail.AsSpan(used));
            used += take;
            span = span[take..];
        }
    }

    internal LineText Finish(int keep, CancellationToken token)
    {
        int count = 0;
        while (count < parts.Count && keep >= parts[count].Length)
        {
            token.ThrowIfCancellationRequested();
            keep -= parts[count++].Length;
        }
        if (keep > 0)
        {
            if (count < parts.Count) parts[count] = parts[count][..keep];
            else parts.Add(new string(tail, 0, keep));
            count++;
        }
        if (count < parts.Count) parts.RemoveRange(count, parts.Count - count);
        var result = count switch
        {
            0 => new LineText(string.Empty),
            1 => new LineText(parts[0]),
            _ => new LineText(parts.ToArray()),
        };
        parts.Clear();
        used = Length = 0;
        return result;
    }
}
