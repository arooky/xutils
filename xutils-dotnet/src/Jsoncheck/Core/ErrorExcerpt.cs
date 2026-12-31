using System.Text.Unicode;
using XUtils.Cli;

namespace Jsoncheck;

/// <summary>保留当前行末尾，首错确定后最多再取半个窗口。位置均按原始 UTF-8 字节计算。</summary>
internal sealed class ErrorExcerpt
{
    internal const int Capacity = 256;
    private readonly byte[] _bytes = new byte[Capacity];
    private int _length;
    private long _line, _seen;
    private bool _complete, _more;

    internal void Observe(ReadOnlySpan<byte> input, long? errorLine, long? errorColumn)
    {
        if (_complete) return;
        if (errorLine is null)
        {
            int last = input.LastIndexOf((byte)'\n');
            if (last >= 0)
            {
                _line += input.Count((byte)'\n');
                _length = 0;
                _seen = 0;
                input = input[(last + 1)..];
            }
        }
        else
        {
            while (_line < errorLine)
            {
                int lf = input.IndexOf((byte)'\n');
                if (lf < 0) return;
                _line++;
                _length = 0;
                _seen = 0;
                input = input[(lf + 1)..];
            }
            if (_line > errorLine) { _complete = true; return; }
            int end = input.IndexOf((byte)'\n');
            if (end >= 0)
            {
                _complete = true;
                input = input[..end];
            }
            long limit = Math.Max(Capacity, errorColumn!.Value + Capacity / 2);
            if (_seen + input.Length > limit)
            {
                input = input[..(int)Math.Max(0, limit - _seen)];
                _more = _complete = true;
            }
        }
        _seen += input.Length;
        if (input.Length > Capacity) input = input[^Capacity..];
        int keep = Math.Min(_length, Capacity - input.Length);
        _bytes.AsSpan(_length - keep, keep).CopyTo(_bytes);
        input.CopyTo(_bytes.AsSpan(keep));
        _length = keep + input.Length;
    }

    internal string Format(long line, long column)
    {
        long skipped = _seen - _length;
        ReadOnlySpan<byte> bytes = _bytes.AsSpan(0, _length);
        while (!bytes.IsEmpty && (bytes[0] & 0xc0) == 0x80)
        {
            skipped++;
            bytes = bytes[1..];
        }
        if (!_more && !bytes.IsEmpty && bytes[^1] == '\r') bytes = bytes[..^1];
        // 只可能在截取边缘切开一个标量。编码错误另走 invalid_encoding。
        for (int i = 0; !bytes.IsEmpty && i < 3 && !Utf8.IsValid(bytes); i++) bytes = bytes[..^1];
        if (_line != line - 1 || column <= skipped || column - skipped > Capacity + 1 || !Utf8.IsValid(bytes))
        {
            return $"  …{Environment.NewLine}  ^ 第 {line} 行第 {column} 字节（已省略原行）";
        }
        string prefix = skipped > 0 ? "..." : "";
        int offset = (int)(column - skipped - 1);
        string raw = JsonChecker.Utf8Strict.GetString(bytes);
        string display = DisplayText.Escape(raw);
        // 列号仍按原行字节计量。插入的转义字符只影响摘录中 ^ 的缩进。
        if (display != raw && offset <= bytes.Length && Utf8.IsValid(bytes[..offset]))
        {
            string before = JsonChecker.Utf8Strict.GetString(bytes[..offset]);
            offset = JsonChecker.Utf8Strict.GetByteCount(DisplayText.Escape(before));
        }
        string caret = new(' ', prefix.Length + offset);
        return $"  {prefix}{display}{(_more ? "..." : "")}{Environment.NewLine}  {caret}^";
    }
}
