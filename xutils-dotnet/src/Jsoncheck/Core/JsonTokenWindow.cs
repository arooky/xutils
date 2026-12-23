using System.Text.Json;

namespace Jsoncheck;

/// <summary>
/// 只在非末块、Utf8JsonReader 已扫描且无法前进时缩短未完成的值。
/// 省去的内容等价于前导空白。只在同一行发生语法错误时向 reader 补齐列宽。
/// </summary>
internal struct JsonTokenWindow
{
    private (long Line, long Column)? _stringStart;
    private bool _invalidPair;
    private long _deferred;

    internal void CheckToken(ref Utf8JsonReader reader, ReadOnlySpan<byte> bytes, long line, long column)
    {
        if (_stringStart is not { } start)
        {
            UnicodeScalars.CheckToken(ref reader, bytes, line, column);
            return;
        }
        // 缩短后 reader 看到的起始引号已经后移。孤立代理转义仍定位到原始引号。
        _stringStart = null;
        int complete = UnicodeScalars.Scan(reader.ValueSpan, ref _invalidPair);
        if (_invalidPair || complete != reader.ValueSpan.Length)
            throw new UnicodeScalars.InvalidPair(start.Line, start.Column);
    }

    internal void Advance(ReadOnlySpan<byte> bytes, ref long line, ref long column)
    {
        long previous = line;
        UnicodeScalars.Advance(bytes, ref line, ref column);
        if (previous != line) _deferred = 0;
    }

    internal JsonException Locate(JsonException error, JsonReaderState state, ReadOnlySpan<byte> input, bool final, long line)
    {
        if (_deferred == 0 || error is UnicodeScalars.InvalidPair || error.LineNumber != line) return error;
        // 仅在有列差的同一行发生语法错误时重放当前块，不重读输入或拼接框架异常文本。
        // 跨行后 BytePositionInLine 自动归零。代理转义错误始终按原始引号定位。
        Span<byte> spaces = stackalloc byte[4096];
        spaces.Fill((byte)' ');
        while (_deferred > 0)
        {
            int count = (int)Math.Min(_deferred, spaces.Length);
            var pad = new Utf8JsonReader(spaces[..count], false, state);
            pad.Read();
            state = pad.CurrentState;
            _deferred -= count;
        }
        var replay = new Utf8JsonReader(input, final, state);
        try { while (replay.Read()) { } }
        catch (JsonException located) { return located; }
        return error;
    }

    internal int Compact(Span<byte> tail, bool keepKey, ref JsonReaderState state, ref long line, ref long column)
    {
        // 逗号属于下一个尚未完成的值，不能丢掉。其后换行仍在原处。
        bool comma = tail[0] == ',';
        int start = comma ? 1 : 0;
        while (start < tail.Length && tail[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') start++;
        var token = tail[start..];
        int removed = 0;
        if (!token.IsEmpty && token[0] == '"')
        {
            bool invalid = false;
            int complete = UnicodeScalars.Scan(token[1..], ref invalid);
            int end = complete + 1;
            if (end < token.Length && token[end] == '"')
                removed = MoveKeyPastWhitespace(token, end + 1, comma);
            if (removed == 0 && !keepKey)
            {
                removed = complete;
                token[..removed].Fill((byte)' ');
                token[removed] = (byte)'"';
                _invalidPair |= invalid;
            }
            if (removed > 0 && _stringStart is null)
            {
                long originalLine = line, originalColumn = column;
                UnicodeScalars.Advance(tail[..start], ref originalLine, ref originalColumn);
                _stringStart = (originalLine, originalColumn);
            }
        }
        else if (!token.IsEmpty && (token[0] == '-' || char.IsAsciiDigit((char)token[0])))
        {
            removed = CompactNumber(token);
            token[..removed].Fill((byte)' ');
        }

        start += removed;
        if (removed == 0 && start <= (comma ? 2 : 0)) return 0;

        // 前置空白可以先交给 reader。若逗号后的最后一个字节是 LF，保留它，
        // 此前少计的逗号宽度在这个 LF 处归零。
        int skip = start;
        int from = 0;
        if (comma)
        {
            if (tail[start - 1] == '\n')
            {
                skip -= 2;
                from = 1;
            }
            else
            {
                skip--;
                tail[0] = (byte)' ';
            }
        }
        var padding = tail.Slice(from, skip);
        if (padding.Contains((byte)'\n'))
        {
            var reader = new Utf8JsonReader(padding, false, state);
            reader.Read();
            state = reader.CurrentState;
            Advance(padding, ref line, ref column);
        }
        else
        {
            _deferred += padding.Length;
            column += padding.Length;
        }
        if (comma) tail[skip] = (byte)',';
        return skip;
    }

    // reader 要等冒号到达才交付键。把已检查过的长空白移到键前，键名原样保留。
    // 若最后一行放不下键和逗号，保留最后一个 LF 及其后内容，保证冒号位置不动。
    private static int MoveKeyPastWhitespace(Span<byte> token, int length, bool comma)
    {
        if (length > token.Length / 2 || token[length..].IndexOfAnyExcept(" \t\r\n"u8) >= 0) return 0;
        int lf = token.LastIndexOf((byte)'\n');
        if (lf < 0 || token.Length - lf - 1 >= length + (comma ? 1 : 0))
        {
            token[..length].CopyTo(token[^length..]);
            token[..length].Fill((byte)' ');
            return token.Length - length;
        }
        int removed = lf - length;
        if (removed < token.Length / 4) return 0;
        int lines = token[length..lf].Count((byte)'\n');
        token[..length].CopyTo(token[removed..]);
        token[..removed].Fill((byte)' ');
        token[..lines].Fill((byte)'\n');
        return removed;
    }

    // 已扫描的连续数字只留首位。符号、前导零、小数点和指数的边界仍交给系统解析器。
    private static int CompactNumber(Span<byte> token)
    {
        Span<byte> compact = stackalloc byte[10]; // -0.0e+0，另留前导零反例
        int count = 0, i = 0;
        while (i < token.Length)
        {
            if (count == compact.Length) return 0;
            byte b = token[i++];
            compact[count++] = b;
            if (b is < (byte)'0' or > (byte)'9') continue;
            if (b == '0' && (i == 1 || i == 2 && token[0] == '-')) continue;
            int other = token[i..].IndexOfAnyExceptInRange((byte)'0', (byte)'9');
            if (other < 0) break;
            i += other;
        }
        compact[..count].CopyTo(token[^count..]);
        return token.Length - count;
    }
}
