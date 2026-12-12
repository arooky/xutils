using System.Text;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>普通整文档校验的增量状态。未完成的词法单元由调用方保留，严格解码只接收新字节。</summary>
internal sealed class JsonValidation(string source, string? expectedType)
{
    private readonly Decoder _decoder = JsonChecker.Utf8Strict.GetDecoder();
    private JsonReaderState _state = new(JsonChecker.ReaderOptions);
    private HashSet<string>? _names;
    private string? _kind;
    private long? _elements;
    private int _depth;
    private long _bytes;
    private long _line, _column;
    private JsonException? _error;

    internal int Consume(ReadOnlySpan<byte> buffer, int retained, bool final)
    {
        ReadOnlySpan<byte> added = buffer[retained..];
        _bytes = checked(_bytes + added.Length);
        try
        {
            Span<char> scratch = stackalloc char[4096];
            bool done;
            do
            {
                _decoder.Convert(added, scratch, final, out int used, out _, out done);
                added = added[used..];
            } while (!done);
        }
        catch (DecoderFallbackException) { throw JsoncheckException.InvalidEncoding(source); }

        // 语法失败后继续验证 UTF-8 和统计长度，避免延后的坏字节被错误归为语法问题。
        if (_error is not null) return buffer.Length;
        var reader = new Utf8JsonReader(buffer, final, _state);
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) continue;
                UnicodeScalars.CheckToken(ref reader, buffer, _line, _column);
                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.CurrentDepth == 1) _names!.Add(reader.GetString()!);
                    continue;
                }
                _depth = Math.Max(_depth, reader.CurrentDepth + 1);
                if (reader.CurrentDepth == 1 && _elements.HasValue) _elements++;
                if (reader.CurrentDepth != 0) continue;
                _kind = reader.TokenType switch
                {
                    JsonTokenType.StartObject => "object",
                    JsonTokenType.StartArray => "array",
                    JsonTokenType.String => "string",
                    JsonTokenType.Number => "number",
                    JsonTokenType.True or JsonTokenType.False => "boolean",
                    _ => "null",
                };
                if (_kind == "object") _names = new(StringComparer.Ordinal);
                if (_kind == "array") _elements = 0;
            }
            _state = reader.CurrentState;
            int consumed = (int)reader.BytesConsumed;
            UnicodeScalars.Advance(buffer[..consumed], ref _line, ref _column);
            return consumed;
        }
        catch (JsonException error)
        {
            _error = error;
            return buffer.Length;
        }
    }

    internal CheckResult Finish()
    {
        if (_error is not null)
            return CheckResult.Invalid(source, _bytes, JsonChecker.ToOneBased(_error.LineNumber),
                JsonChecker.ToOneBased(_error.BytePositionInLine), _error.Message, expectedType);
        if (expectedType is not null && expectedType != _kind)
            return CheckResult.TypeMismatch(source, _kind!, _names?.Count, _elements, _depth,
                _bytes, expectedType, null, null);
        return CheckResult.Ok(source, _kind!, _names?.Count, _elements, _depth, _bytes, expectedType: expectedType);
    }
}
