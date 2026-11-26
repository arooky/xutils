using System.Text;
using Runx;

namespace Runx.Tests;

/// <summary>--tail-bytes 的纯函数与捕获句柄读取。多字节截断用真实子进程确认切片发生在字节上。</summary>
public class TailTests
{
    [Fact]
    public void TeeDispose_ClosesCapture_WhenForwardFlushFails()
    {
        var capture = new MemoryStream();
        var tee = new TeeStream(capture, new FailingFlushWriter(), new object());

        Assert.Throws<IOException>(() => tee.Dispose());
        Assert.False(capture.CanWrite);
        tee.Dispose();
    }

    private sealed class FailingFlushWriter : StringWriter
    {
        public override void Flush() => throw new IOException("合成转发失败");
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("1048576", 1_048_576)]
    [InlineData("01", 1)]
    [InlineData("01048576", 1_048_576)]
    public void Parse_AcceptsDecimalRange(string token, int expected)
    {
        Assert.Equal(expected, TailBytes.Parse(token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("00")]
    [InlineData("1048577")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1e2")]
    [InlineData("0x10")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("abc")]
    [InlineData("999999999999999999999")]
    public void Parse_RejectsEmptyIllegalAndOutOfRange(string token)
    {
        RunxException ex = Assert.Throws<RunxException>(() => TailBytes.Parse(token));
        Assert.Equal("invalid_tail_bytes", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void Segment_Empty_IsNotTruncated()
    {
        TailSegment segment = TailSegment.From([], totalBytes: 0, limit: 8);
        Assert.Equal("", segment.Base64);
        Assert.Equal(0, segment.Bytes);
        Assert.False(segment.Truncated);
        Assert.Equal("", segment.Text);
        Assert.Equal("", segment.ToPreview());
    }

    [Fact]
    public void Segment_CutsMidCodeUnit_AndEscapesControls()
    {
        byte[] full = [0x61, 0xE4, 0xB8, 0xAD, 0x1B, 0x00];
        TailSegment segment = TailSegment.From(full.AsSpan(2), full.Length, limit: 4);
        byte[] tail = full[2..];
        Assert.Equal(Convert.ToBase64String(tail), segment.Base64);
        Assert.NotEqual(Convert.ToBase64String(full), segment.Base64);
        Assert.Equal(Encoding.UTF8.GetString(tail), segment.Text);
        Assert.True(segment.Truncated);
        string preview = segment.ToPreview();
        Assert.DoesNotContain("\u001b", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", preview, StringComparison.Ordinal);
        Assert.Contains("\\u001b", preview, StringComparison.Ordinal);
        Assert.Contains("\\u0000", preview, StringComparison.Ordinal);
        Assert.EndsWith(" [truncated]", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void Segment_Preview_EscapesSlashAndNewlinesWithoutClaimingCharBoundary()
    {
        TailSegment segment = TailSegment.From("a\\b\r\n\t"u8, totalBytes: 6, limit: 6);
        Assert.False(segment.Truncated);
        Assert.Equal("a\\\\b\\r\\n\\t", segment.ToPreview());
    }

    [Fact]
    public async Task ReadTail_UsesOpenHandle_AndDoesNotTruncateCapture()
    {
        string dir = Directory.CreateTempSubdirectory("runx-tail-handle-").FullName;
        string path = Path.Combine(dir, "capture");
        byte[] payload = "0123456789"u8.ToArray();
        try
        {
            await using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            await using var tee = new TeeStream(file, new StringWriter(), new object());
            tee.Write(payload);
            await tee.FlushAsync();
            tee.CompleteForward();
            byte[] tail = tee.ReadTail(4);
            Assert.Equal(payload[^4..], tail);
            file.Position = 0;
            byte[] all = new byte[payload.Length];
            file.ReadExactly(all);
            Assert.Equal(payload, all);
            Assert.Equal(payload.Length, file.Length);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_Tail_SplitsMultibyteCharacterOnByteBoundary()
    {
        byte[] zhong = [0xE4, 0xB8, 0xAD];
        string dir = Directory.CreateTempSubdirectory("runx-tail-utf8-").FullName;
        try
        {
            string source = Path.Combine(dir, "src");
            await File.WriteAllBytesAsync(source, zhong);
            RunReport report = await CommandRunner.ExecuteAsync(
                Fixtures.CopyFiles(source).Tokens(),
                dir,
                Path.Combine(dir, "stdout"),
                Path.Combine(dir, "stderr"),
                timeout: null,
                CancellationToken.None,
                tailBytes: 2);
            Assert.Equal(zhong, await File.ReadAllBytesAsync(Path.Combine(dir, "stdout")));
            TailSegment tail = report.StdoutTail!;
            Assert.Equal(Convert.ToBase64String(zhong[^2..]), tail.Base64);
            Assert.Equal(Encoding.UTF8.GetString(zhong[^2..]), tail.Text);
            Assert.Equal(2, tail.Bytes);
            Assert.True(tail.Truncated);
            Assert.DoesNotContain("\u001b", tail.ToPreview(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
