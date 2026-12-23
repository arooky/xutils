using System.Text;

namespace Diffline.Tests;

public sealed class StreamingTests
{
    private const int Block = LineSplitter.BlockChars;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(17)]
    [InlineData(Block)]
    public void StrictDecoder_OneBomAndMixedBreaksAcrossShortReads(int cap)
    {
        byte[] input = Encoding.UTF8.GetBytes("\uFEFF\uFEFF中😃\r\n\r\n尾\r\r末\n \t");
        using var stream = new FragmentedInput(input, cap);
        var splitter = new LineSplitter(true, true, new ComparisonStorage(), default);
        Assert.Equal(["\uFEFF中😃", "", "尾", "", "末", ""], splitter.Read(stream, "-"));
        Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Normalize_PropagatesRunsAndTrailingWhitespaceOverSeveralBlocks(bool trim, bool collapse)
    {
        string left = new('x', Block - 2);
        string gap = "\t" + new string(' ', Block * 2) + "\t";
        string lead = new('\u00A0', Block + 9);
        string input = $"{left}{gap}Y{gap}{lead}\r\n{lead}x{gap}Z\n{gap}";
        string normal = collapse ? " " : gap;
        Assert.Equal([
            left + normal + "Y" + (trim ? "" : normal + lead),
            (trim ? "" : lead) + "x" + normal + "Z",
            trim ? "" : normal
        ], TestLines.Split(input, trim, collapse));
    }

    [Fact]
    public void Split_ExactBlockBoundariesAndUnterminatedLargeLine()
    {
        string line = new('a', Block - 1);
        string text = new('界', Block * 12);
        Assert.Equal([line, "", text], TestLines.Split(line + "\r\n\n" + text));
        Assert.Equal([line, "b"], TestLines.Split(line + "\rb"));
        Assert.Equal([line], TestLines.Split(line + "\r\n"));
        Assert.Equal([text], TestLines.Split(text));
    }

    [Fact]
    public void Decoder_InvalidLastRuneHasNoPartialResult()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(new string('\n', Block) + "尾");
        using var stream = new FragmentedInput(bytes[..^1], 13);
        var splitter = new LineSplitter(false, false, new ComparisonStorage(), default);
        DifflineException error = Assert.Throws<DifflineException>(() => splitter.Read(stream, "-"));
        Assert.Equal("invalid_encoding", error.Code);
        Assert.Equal(3, error.ExitCode);
        Assert.Contains("'-'", error.Message);
    }

    [Fact]
    public void Storage_IsSharedAndChargedAfterNormalization()
    {
        long bytes = 32 + 4 * IntPtr.Size + 2;
        var storage = new ComparisonStorage(bytes * 2);
        var splitter = new LineSplitter(true, true, storage, default);
        using var left = new StringReader("   x     \n");
        using var right = new StringReader("z\nq\n");
        Assert.Equal(["x"], splitter.Read(left));
        DifflineException error = Assert.Throws<DifflineException>(() => splitter.Read(right));
        Assert.Equal("resource_limit", error.Code);
        Assert.Equal(1, error.ExitCode);
        Assert.Contains($"budget is {bytes * 2} bytes", error.Message);
        Assert.Contains("input and result", error.Message);
    }

    [Fact]
    public void Storage_AccountsForCapacityGrowthAndReusesOnlyExactAdjacentRows()
    {
        long bytes = 32 + 2 + 4 * IntPtr.Size;
        var splitter = new LineSplitter(false, false, new ComparisonStorage(bytes), default);
        using var repeated = new StringReader("x\nx\nx\nx\n");
        Assert.Equal(["x", "x", "x", "x"], splitter.Read(repeated));

        using var distinct = new StringReader("x\nX\n");
        var more = new LineSplitter(false, false, new ComparisonStorage(bytes), default);
        Assert.Throws<DifflineException>(() => more.Read(distinct));

        using var growing = new StringReader("x\nx\nx\nx\nx\n");
        var tiny = new LineSplitter(false, false, new ComparisonStorage(bytes + 8 * IntPtr.Size - 1), default);
        Assert.Throws<DifflineException>(() => tiny.Read(growing));
    }

    [Fact]
    public void PendingStorage_StopsBeforeReadingAnUnboundedLine()
    {
        using var reader = new StringReader(new string('x', 3 * Block));
        var splitter = new LineSplitter(false, false, new ComparisonStorage(2 * Block), default);
        var error = Assert.Throws<DifflineException>(() => splitter.Read(reader));
        Assert.Equal("resource_limit", error.Code);
        Assert.Equal('x', (char)reader.Peek());
    }

    [Fact]
    public void ResultStorage_IsBasedOnActualHunksAndSeparateFromAlgorithm()
    {
        var storage = new ComparisonStorage(512);
        Assert.Single(LineDiffer.Compare(["x"], ["y"], storage: storage).Hunks);
        Assert.Single(LineDiffer.Compare([], ["a", "b"], storage: storage).Hunks);
        string[] left = ["x", "a", "a", "x"], right = ["y", "a", "a", "y"];
        Assert.True(LineDiffer.Compare(left, left, storage: storage).Identical);
        var error = Assert.Throws<DifflineException>(() => LineDiffer.Compare(left, right, storage: storage));
        Assert.Equal("resource_limit", error.Code);
        Assert.Equal(1, error.ExitCode);
        Assert.Contains("1024 bytes", error.Message);
        Assert.Equal(2, LineDiffer.Compare(left, right, storage: new ComparisonStorage(1024)).Hunks.Length);
    }

    [Fact]
    public void Cancellation_StopsBeforeNextChunkOrReturningResults()
    {
        using var source = new CancellationTokenSource();
        using var reader = new CancellingReader(source);
        var splitter = new LineSplitter(true, true, new ComparisonStorage(), source.Token);
        Assert.Throws<OperationCanceledException>(() => splitter.Read(reader));
        Assert.Equal(4, reader.Reads);
    }

    private sealed class FragmentedInput(byte[] input, int cap) : MemoryStream(input)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(cap, count));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(cap, buffer.Length)]);
    }

    private sealed class CancellingReader(CancellationTokenSource source) : TextReader
    {
        internal int Reads { get; private set; }
        public override int Read(char[] buffer, int index, int count)
        {
            if (++Reads == 4) source.Cancel();
            Assert.True(Reads <= 4);
            buffer.AsSpan(index, count).Fill('x');
            return count;
        }
    }
}
