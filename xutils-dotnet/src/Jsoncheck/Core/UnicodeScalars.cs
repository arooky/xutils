using System.Buffers;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>系统解析器会延迟解码字符串。对可能包含代理转义的词法单元提前要求可解码。</summary>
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
        byte[] scratch = ArrayPool<byte>.Shared.Rent(reader.ValueSpan.Length);
        try { reader.CopyString(scratch); }
        catch (InvalidOperationException)
        {
            Advance(buffer[..(int)reader.TokenStartIndex], ref line, ref column);
            throw new JsonException("字符串含未配对的 Unicode 代理转义。", null, line, column);
        }
        finally { ArrayPool<byte>.Shared.Return(scratch, clearArray: true); }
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
