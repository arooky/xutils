using System.Text;
using Jsoncheck;

namespace Jsoncheck.Tests;

public class JsonlFramerTests
{
    [Fact]
    public void EmptyStream_YieldsNothing()
    {
        JsonlFrame[] frames = Read("");
        Assert.Empty(frames);
    }

    [Theory]
    [InlineData("{\"a\":1}\n", 1)]
    [InlineData("{\"a\":1}\n{\"b\":2}\n", 2)]
    [InlineData("{\"a\":1}\n{\"b\":2}", 2)]
    [InlineData("\n", 1)]
    [InlineData("\n\n", 2)]
    [InlineData("{\"a\":1}\n\n{\"b\":2}\n", 3)]
    public void LfSplitting_DoesNotInventTrailingEmptyRecord(string text, int count)
    {
        JsonlFrame[] frames = Read(text, bufferSize: 1);
        Assert.Equal(count, frames.Length);
        Assert.Equal(1, frames[0].RecordLine);
        Assert.Equal(count, frames[^1].RecordLine);
    }

    [Fact]
    public void Crlf_StripsTerminatorCr_ButBareCrStays()
    {
        JsonlFrame[] crlf = Read("{\"a\":1}\r\n{\"b\":2}\r\n", bufferSize: 3);
        Assert.Equal(2, crlf.Length);
        Assert.Equal("{\"a\":1}", Encoding.UTF8.GetString(crlf[0].Content));
        Assert.Equal("{\"b\":2}", Encoding.UTF8.GetString(crlf[1].Content));
        Assert.Equal(7, crlf[0].Content.Length);

        JsonlFrame[] bare = Read("{\"a\":1}\r", bufferSize: 1);
        Assert.Single(bare);
        Assert.Equal("{\"a\":1}\r", Encoding.UTF8.GetString(bare[0].Content));
    }

    [Fact]
    public void MultibyteCharacter_AndRecordBoundary_SurviveSmallReads()
    {
        byte[] data = Encoding.UTF8.GetBytes("{\"中\":1}\n2\n");
        JsonlFrame[] frames = JsonlFramer.Read(new MemoryStream(data), bufferSize: 2).ToArray();
        Assert.Equal(2, frames.Length);
        Assert.Equal("{\"中\":1}", Encoding.UTF8.GetString(frames[0].Content));
        Assert.Equal("2", Encoding.UTF8.GetString(frames[1].Content));

        CheckResult check = JsonChecker.Check(frames[0].Content, "a.jsonl", allowLeadingBom: false);
        Assert.True(check.Valid);
        Assert.Equal("object", check.RootKind);
    }

    [Fact]
    public void RecordLine_Uses64BitCounter()
    {
        JsonlFrame[] frames = JsonlFramer.Read(
            new MemoryStream("1\n2"u8.ToArray()),
            bufferSize: 1,
            firstRecordLine: int.MaxValue).ToArray();
        Assert.Equal((long)int.MaxValue, frames[0].RecordLine);
        Assert.Equal((long)int.MaxValue + 1, frames[1].RecordLine);

        CheckResult wide = CheckResult.Ok("a.jsonl", "number", null, null, 1, 1) with
        {
            RecordLine = (long)int.MaxValue + 1,
        };
        string json = JsonOut.Envelope(wide);
        Assert.Contains("\"record_line\":2147483648", json, StringComparison.Ordinal);
    }

    [Fact]
    public void InterruptedRead_DoesNotYieldPartialRecord()
    {
        byte[] data = "{\"a\":1}\n{\"b\":"u8.ToArray();
        var stream = new PrefixThenFailStream(data, "{\"a\":1}\n{\""u8.Length);
        var frames = new List<JsonlFrame>();
        IOException ex = Assert.Throws<IOException>(() =>
        {
            foreach (JsonlFrame frame in JsonlFramer.Read(stream, bufferSize: 64))
            {
                frames.Add(frame);
            }
        });
        Assert.Equal("interrupted", ex.Message);
        Assert.Single(frames);
        Assert.Equal("{\"a\":1}", Encoding.UTF8.GetString(frames[0].Content));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8192)]
    public void SplitRecords_KeepOwnedBytesAndStripOnlyTheTerminatingCr(int size)
    {
        byte[] large = Enumerable.Repeat((byte)'x', 1_048_576 + 1).ToArray();
        byte[] first = Enumerable.Repeat((byte)'a', size - 1).ToArray();
        byte[] data = [.. first, 13, 10, 10, 13, 13, 10, .. large, 13, 10, .. "中文"u8, 0, 0xff, 13];
        using var stream = new MemoryStream(data);
        var frames = JsonlFramer.Read(stream, size).ToArray();
        Array.Clear(data);
        Assert.Equal(5, frames.Length);
        Assert.Equal(first, frames[0].Content);
        Assert.Empty(frames[1].Content);
        Assert.Equal(new byte[] { 13 }, frames[2].Content);
        Assert.True(large.AsSpan().SequenceEqual(frames[3].Content));
        Assert.Equal(new byte[] { 0xe4, 0xb8, 0xad, 0xe6, 0x96, 0x87, 0, 0xff, 13 }, frames[4].Content);
        Assert.Equal(5, frames[4].RecordLine);
    }

    [Fact]
    public void EarlyStop_DoesNotReadAheadOrCloseBorrowedStream()
    {
        using var stream = new PrefixThenFailStream("one\ntwo"u8.ToArray(), 7);
        var first = JsonlFramer.Read(stream).First();
        Assert.True(stream.CanRead);
        Assert.Equal("one"u8.ToArray(), first.Content);
    }

    private static JsonlFrame[] Read(string text, int bufferSize = 8)
        => JsonlFramer.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)), bufferSize).ToArray();

    private sealed class PrefixThenFailStream : MemoryStream
    {
        private int _reads;
        private readonly int _firstCount;

        public PrefixThenFailStream(byte[] data, int firstCount) : base(data) => _firstCount = firstCount;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_reads++ > 0)
            {
                throw new IOException("interrupted");
            }

            return base.Read(buffer, offset, Math.Min(count, _firstCount));
        }

        public override int Read(Span<byte> buffer)
        {
            var tmp = new byte[buffer.Length];
            int n = Read(tmp, 0, tmp.Length);
            tmp.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
    }
}
