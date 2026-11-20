namespace Runx.Tests;

public class OutputRangeTests
{
    // 合成流故意短读，记录跨块复制实际使用的缓冲区。
    private sealed class ShortReader(long available) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            Assert.InRange(count, 1, 65536);
            int read = (int)Math.Min(available, Math.Min(count, 127));
            available -= read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void RawCopy_ReusesOneBufferAcrossShortReads()
    {
        const long bytes = 3_000_000;
        using var input = new ShortReader(bytes);
        byte[]? first = null;
        long copied = 0;
        OutputReader.CopyRange(input, (buffer, count) =>
        {
            first ??= buffer;
            Assert.Same(first, buffer);
            copied += count;
        }, bytes);
        Assert.Equal(bytes, copied);
    }

    [Fact]
    public void RawCopy_RejectsPrematureEnd()
    {
        using var input = new ShortReader(400);
        Assert.Throws<EndOfStreamException>(() => OutputReader.CopyRange(input, (_, _) => { }, 401));
    }
}
