using System.Text;

namespace Gitrecent;

internal interface IGitStream
{
    void Append(ReadOnlySpan<char> chunk);
}

/// <summary>每个流有独立的严格解码状态；错误延至排空两流后报告，避免子进程被满管道阻塞。</summary>
internal sealed class GitOutput(IGitStream? parser = null)
{
    internal const int DiagnosticLimit = 65536;
    private static readonly UTF8Encoding Strict = new(false, true);
    private readonly Decoder decoder = Strict.GetDecoder();
    private readonly char[] chars = new char[Strict.GetMaxCharCount(8192)];
    private readonly StringBuilder prefix = new();
    internal bool InvalidEncoding { get; private set; }
    internal bool Truncated { get; private set; }
    internal GitrecentException? ParseError { get; private set; }
    internal string Text => Truncated ? prefix.ToString() + "…（已截断）" : prefix.ToString();

    internal void Append(ReadOnlySpan<byte> bytes, bool flush)
    {
        if (InvalidEncoding) return;
        try
        {
            int count = decoder.GetChars(bytes, chars, flush);
            int keep = Truncated ? 0 : Math.Min(count, DiagnosticLimit - prefix.Length);
            prefix.Append(chars, 0, keep);
            if (keep < count && !Truncated)
            {
                Truncated = true;
                if (char.IsHighSurrogate(prefix[^1])) prefix.Length--;
            }
            if (parser is not null && ParseError is null)
                parser.Append(chars.AsSpan(0, count));
        }
        catch (DecoderFallbackException) { InvalidEncoding = true; }
        catch (GitrecentException error) { ParseError = error; }
    }
}
