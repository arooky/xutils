using System.Text.Json;

namespace Jsoncheck;

/// <summary>普通 JSON 和逐行语法检查共用。输入只解码一次，只有未读完的词法单元会进入工作窗口。</summary>
internal sealed class JsonValidation(string source, string? expectedType, long? recordLine = null,
    ErrorExcerpt? excerpt = null, byte[]? workspace = null)
{
    internal const int Block = 64 * 1024;
    private Utf8Validation _utf8;
    private JsonReaderState _state = new(JsonChecker.ReaderOptions);
    private JsonTokenWindow _window;
    private byte[]? _pending = workspace;
    private int _retained;
    private int _observed;
    private HashSet<string>? _names;
    private bool _rootKey;
    private string? _kind;
    private long? _elements;
    private int _depth;
    private long _bytes;
    private long _line, _column;
    private JsonException? _error;
    private JsoncheckException? _inputError;
    private bool _first = true;

    internal void Append(ReadOnlySpan<byte> added, bool final)
    {
        _bytes = checked(_bytes + added.Length);
        if (_inputError is not null) return;
        try
        {
            _utf8.Check(added, final, source);
            if (_error is not null)
            {
                excerpt?.Observe(added, _error.LineNumber, _error.BytePositionInLine);
                return;
            }
            if (_retained == 0 && (!_first || added.Length >= 3 || final || !"\uFEFF"u8.StartsWith(added)))
            {
                // 完整短行和大多数读取块直接交给 reader，不复制已消费的字节。
                int used = Parse(added, final);
                if (used == added.Length) return;
                added = added[used..];
            }

            _pending ??= new byte[Block];
            do
            {
                int n = Math.Min(added.Length, _pending.Length - _retained);
                added[..n].CopyTo(_pending.AsSpan(_retained));
                added = added[n..];
                _retained += n;
                if (_retained < _pending.Length && !final) return;

                var bytes = _pending.AsSpan(0, _retained);
                int used = Parse(bytes, final && added.IsEmpty);
                if (_error is not null)
                {
                    excerpt?.Observe(added, _error.LineNumber, _error.BytePositionInLine);
                    return;
                }
                if (used == 0)
                {
                    // 缩短前先保留原始诊断内容。重交的词法前缀不再计入摘录。
                    Observe(bytes);
                    used = _window.Compact(bytes, _rootKey, ref _state, ref _line, ref _column);
                    _observed = bytes.Length - used;
                    if (used == 0)
                    {
                        // 根对象的键名要按完整解码值去重，不能缩短。
                        if (_pending.Length == Array.MaxLength) throw JsoncheckException.InputTooLarge();
                        Array.Resize(ref _pending, (int)Math.Min(Array.MaxLength, 2L * _pending.Length));
                        continue;
                    }
                }
                _retained -= used;
                bytes[used..].CopyTo(_pending);
                if (_retained < Block / 2 && _pending.Length > Block) Array.Resize(ref _pending, Block);
            } while (!added.IsEmpty);
        }
        catch (JsoncheckException error) when (recordLine.HasValue)
        {
            // JSONL 继续计完整记录的字节数，遇到终止符后才报告并恢复。
            _inputError = error;
            _names = null;
            _pending = null;
        }
    }

    private void Observe(ReadOnlySpan<byte> bytes)
    {
        if (excerpt is null) return;
        int skip = Math.Min(_observed, bytes.Length);
        _observed -= skip;
        excerpt.Observe(bytes[skip..], _error?.LineNumber, _error?.BytePositionInLine);
    }

    private int Parse(ReadOnlySpan<byte> input, bool final)
    {
        int start = 0;
        if (_first && JsonChecker.HasBom(input))
        {
            if (recordLine.HasValue)
            {
                _error = new JsonException("UTF-8 BOM is not allowed in a JSONL record", null, 0, 0);
                excerpt?.Observe(input[3..], 0, 0);
                return input.Length;
            }
            start = 3;
            _bytes -= start;
        }
        _first = false;
        var buffer = input[start..];
        var reader = new Utf8JsonReader(buffer, final, _state);
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    if (reader.CurrentDepth == 1 && _names is not null) _rootKey = true;
                    continue;
                }
                _window.CheckToken(ref reader, buffer, _line, _column);
                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.CurrentDepth == 1)
                    {
                        _names!.Add(reader.GetString()!);
                        _rootKey = false;
                    }
                    continue;
                }
                _depth = Math.Max(_depth, reader.CurrentDepth + 1);
                if (reader.CurrentDepth == 1)
                {
                    if (_elements.HasValue) _elements++;
                    if (_names is not null && reader.TokenType is not (JsonTokenType.StartArray or JsonTokenType.StartObject))
                        _rootKey = true;
                }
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
                if (_kind == "object")
                {
                    _names = new(StringComparer.Ordinal);
                    _rootKey = true;
                }
                if (_kind == "array") _elements = 0;
            }
            _state = reader.CurrentState;
            int consumed = (int)reader.BytesConsumed;
            _window.Advance(buffer[..consumed], ref _line, ref _column);
            Observe(buffer[..consumed]);
            return start + consumed;
        }
        catch (JsonException error)
        {
            _error = _window.Locate(error, _state, buffer, final, _line);
            _names = null;
            _pending = null;
            Observe(buffer);
            return input.Length;
        }
    }

    internal CheckResult Finish()
    {
        if (_inputError is not null)
            return CheckResult.RecordError(source, _bytes, recordLine!.Value, _inputError);
        if (_error is not null)
            return CheckResult.Invalid(source, _bytes, JsonChecker.ToOneBased(_error.LineNumber),
                JsonChecker.ToOneBased(_error.BytePositionInLine), _error.Message, expectedType);
        if (expectedType is not null && expectedType != _kind)
            return CheckResult.TypeMismatch(source, _kind!, _names?.Count, _elements, _depth,
                _bytes, expectedType, null, null);
        return CheckResult.Ok(source, _kind!, _names?.Count, _elements, _depth, _bytes, expectedType: expectedType);
    }
}
