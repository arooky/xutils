using System.Text;

namespace Jsoncheck;

/// <summary>仅把真实Unicode控制台或测试TextReader增量编码给既有JSONL分帧器；不拥有输入、不读到EOF才输出。</summary>
internal sealed class Utf8TextReaderStream(TextReader input) : Stream
{
    private readonly Encoder encoder = new UTF8Encoding(false, true).GetEncoder();
    private readonly char[] characters = new char[256];
    private readonly byte[] bytes = new byte[1024];
    private int position;
    private int length;
    private bool ended;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> target)
    {
        if (target.IsEmpty) return 0;
        while (position == length && !ended)
        {
            int read = input.Read(characters, 0, characters.Length);
            ended = read == 0;
            // 标准Encoder保留跨块高代理项；下一块到达前不产生替代字符。
            length = encoder.GetBytes(characters, 0, read, bytes, 0, flush: ended);
            position = 0;
        }
        int copied = Math.Min(target.Length, length - position);
        bytes.AsSpan(position, copied).CopyTo(target);
        position += copied;
        return copied;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
