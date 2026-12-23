using System.Text.Json;

namespace Jsoncheck;

/// <summary>系统解析器已经检查转义语法，但会延迟解码。只补查代理配对，避免为整个值租用解码数组。</summary>
internal static class UnicodeScalars
{
    private static bool MayContainSurrogate(ReadOnlySpan<byte> bytes)
        => bytes.IndexOf("\\uD"u8) >= 0 || bytes.IndexOf("\\ud"u8) >= 0;

    internal static void Validate(ReadOnlySpan<byte> payload)
    {
        if (!MayContainSurrogate(payload)) return;
        var reader = new Utf8JsonReader(payload, JsonChecker.ReaderOptions);
        while (reader.Read()) CheckToken(ref reader, payload, 0, 0);
    }

    internal static void CheckToken(ref Utf8JsonReader reader, ReadOnlySpan<byte> buffer, long line, long column)
    {
        if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName)
            || !reader.ValueIsEscaped || !MayContainSurrogate(reader.ValueSpan)) return;
        bool invalid = false;
        int complete = Scan(reader.ValueSpan, ref invalid);
        if (!invalid && complete == reader.ValueSpan.Length) return;
        Advance(buffer[..(int)reader.TokenStartIndex], ref line, ref column);
        throw new InvalidPair(line, column);
    }

    internal sealed class InvalidPair(long line, long column)
        : JsonException("字符串含未配对的 Unicode 代理转义。", null, line, column);

    // 仅处理 Utf8JsonReader 已扫描的字符串内部。返回能安全移走的前缀长度，
    // 未结束的转义或可能与下块配对的高代理项从反斜杠起保留。字面 \\ 不引入转义。
    internal static int Scan(ReadOnlySpan<byte> bytes, ref bool invalid)
    {
        int i = 0;
        while (i < bytes.Length)
        {
            int next = bytes[i..].IndexOfAny((byte)'\\', (byte)'"');
            if (next < 0) return bytes.Length;
            i += next;
            var tail = bytes[i..];
            if (tail[0] == '"' || tail.Length < 2) break;
            if (tail[1] != 'u') { i += 2; continue; }
            if (tail.Length < 6) break;
            if (tail[2] is (byte)'d' or (byte)'D')
            {
                if (tail[3] is (byte)'8' or (byte)'9' or (byte)'A' or (byte)'a' or (byte)'B' or (byte)'b')
                {
                    if (tail.Length < 12) break;
                    if (tail[6..].StartsWith("\\u"u8) && tail[8] is (byte)'D' or (byte)'d' && Low(tail[9]))
                    {
                        i += 12;
                        continue;
                    }
                    invalid = true;
                }
                else if (Low(tail[3])) invalid = true;
            }
            i += 6;
        }
        return i;

        static bool Low(byte digit) => digit is >= (byte)'C' and <= (byte)'F' or >= (byte)'c' and <= (byte)'f';
    }

    internal static void Advance(ReadOnlySpan<byte> bytes, ref long line, ref long column)
    {
        int last = bytes.LastIndexOf((byte)'\n');
        if (last < 0) column += bytes.Length;
        else
        {
            line += bytes.Count((byte)'\n');
            column = bytes.Length - last - 1;
        }
    }
}
