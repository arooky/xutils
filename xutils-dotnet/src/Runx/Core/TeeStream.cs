using System.Text;

namespace Runx;

/// <summary>
/// 捕获文件 + 可选实时转发到 TextWriter（--tee → Console.Error）。
/// 捕获保持原始字节；转发用 UTF-8 Decoder，每次写入后 Flush。
/// 子进程 stdout/stderr 两路共用同一把锁，避免单次 Write 交错。
/// </summary>
internal sealed class TeeStream : Stream
{
    internal const int CopyBufferSize = 4096;

    private readonly Stream _capture;
    private readonly TextWriter _live;
    private readonly object _liveLock;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly char[] _charBuffer = new char[Encoding.UTF8.GetMaxCharCount(CopyBufferSize)];
    private bool _completed;
    private bool _disposed;

    internal TeeStream(Stream capture, TextWriter live, object liveLock)
    {
        _capture = capture;
        _live = live;
        _liveLock = liveLock;
    }

    internal Stream Capture => _capture;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _capture.Length;
    public override long Position
    {
        get => _capture.Position;
        set => throw new NotSupportedException();
    }

    public override void Flush() => _capture.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken)
        => _capture.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count)
        => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin)
        => throw new NotSupportedException();

    public override void SetLength(long value)
        => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
        => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _capture.Write(buffer);
        Forward(buffer, flushDecoder: false);
    }

    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        await _capture.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        Forward(buffer.Span, flushDecoder: false);
    }

    /// <summary>
    /// 从内层捕获句柄读取末尾字节。不重新打开路径。
    /// 调用方须已完成写入、转发收尾与 flush。
    /// </summary>
    internal byte[] ReadTail(int maxBytes) => TailCapture.Read(_capture, maxBytes);

    /// <summary>拷贝结束后冲刷 Decoder 残留字节。</summary>
    internal void CompleteForward()
    {
        if (_completed)
        {
            return;
        }

        Forward(ReadOnlySpan<byte>.Empty, flushDecoder: true);
        _completed = true;
    }

    private void Forward(ReadOnlySpan<byte> bytes, bool flushDecoder)
    {
        lock (_liveLock)
        {
            int bytePos = 0;
            bool completed;
            do
            {
                bool flushNow = flushDecoder && bytePos >= bytes.Length;
                ReadOnlySpan<byte> remaining = bytePos >= bytes.Length
                    ? ReadOnlySpan<byte>.Empty
                    : bytes[bytePos..];
                _decoder.Convert(
                    remaining,
                    _charBuffer,
                    flushNow,
                    out int bytesUsed,
                    out int charsUsed,
                    out completed);
                bytePos += bytesUsed;
                if (charsUsed > 0)
                {
                    _live.Write(_charBuffer, 0, charsUsed);
                }

                if (bytesUsed == 0 && charsUsed == 0)
                {
                    break;
                }
            } while (!completed);

            _live.Flush();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (disposing)
            {
                try
                {
                    CompleteForward();
                }
                finally
                {
                    // 转发端关闭或 Flush 失败也必须释放本次捕获句柄。
                    _capture.Dispose();
                }
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }
}
