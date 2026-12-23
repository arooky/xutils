using System.Text;
using System.Text.Unicode;

namespace Jsoncheck;

/// <summary>只检查新到的字节。块尾不是完整标量时切换到严格的有状态解码器。</summary>
internal struct Utf8Validation
{
    private Decoder? _decoder;

    internal void Check(ReadOnlySpan<byte> bytes, bool final, string source)
    {
        if (_decoder is null && Utf8.IsValid(bytes)) return;
        _decoder ??= JsonChecker.Utf8Strict.GetDecoder();
        try
        {
            Span<char> scratch = stackalloc char[4096];
            bool done;
            do
            {
                _decoder.Convert(bytes, scratch, final, out int used, out _, out done);
                bytes = bytes[used..];
            } while (!done);
        }
        catch (DecoderFallbackException) { throw JsoncheckException.InvalidEncoding(source); }
    }
}
