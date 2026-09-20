using System.Text;
using Linex;

namespace Linex.Tests;

/// <summary>核心纯函数：换行切分、空行、最长行 rune 数（与 I/O 分离）。</summary>
public class LineCounterTests
{
    [Fact]
    public void EmptyInput_IsZeroLines()
    {
        LineStats s = LineCounter.Count("");
        Assert.Equal(0, s.Lines);
        Assert.Equal(0, s.Empty);
        Assert.Equal(0, s.Nonempty);
        Assert.Equal(0, s.Longest);
    }

    [Fact]
    public void SingleLineWithoutNewline_CountsOne()
    {
        LineStats s = LineCounter.Count("hello");
        Assert.Equal(1, s.Lines);
        Assert.Equal(0, s.Empty);
        Assert.Equal(1, s.Nonempty);
        Assert.Equal(5, s.Longest);
    }

    [Fact]
    public void TrailingNewline_DoesNotAddExtraEmptyLine()
    {
        LineStats s = LineCounter.Count("hello\n");
        Assert.Equal(1, s.Lines);
        Assert.Equal(1, s.Nonempty);
        Assert.Equal(0, s.Empty);
    }

    [Fact]
    public void BlankLine_IsEmpty()
    {
        LineStats s = LineCounter.Count("a\n\nb\n");
        Assert.Equal(3, s.Lines);
        Assert.Equal(1, s.Empty);
        Assert.Equal(2, s.Nonempty);
    }

    [Fact]
    public void WhitespaceOnly_IsEmpty()
    {
        LineStats s = LineCounter.Count("  \n\t\n");
        Assert.Equal(2, s.Lines);
        Assert.Equal(2, s.Empty);
        Assert.Equal(0, s.Nonempty);
        Assert.Equal(2, s.Longest);
    }

    [Fact]
    public void Crlf_SameLineCountAsLf()
    {
        LineStats lf = LineCounter.Count("a\nb\n");
        LineStats crlf = LineCounter.Count("a\r\nb\r\n");
        Assert.Equal(lf, crlf);
    }

    [Fact]
    public void BareCr_IsNewline()
    {
        LineStats s = LineCounter.Count("a\rb");
        Assert.Equal(2, s.Lines);
        Assert.Equal(2, s.Nonempty);
    }

    [Fact]
    public void ChineseRunes_CountScalarsNotUtf16()
    {
        LineStats s = LineCounter.Count("你好");
        Assert.Equal(1, s.Lines);
        Assert.Equal(2, s.Longest);
    }

    [Fact]
    public void CountUtf8_StripsBom()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n'];
        LineStats s = LineCounter.CountUtf8(bom, "in");
        Assert.Equal(1, s.Lines);
        Assert.Equal(1, s.Nonempty);
        Assert.Equal(1, s.Longest);
    }

    [Fact]
    public void CountUtf8_InvalidBytes_Throws()
    {
        byte[] bad = [0xFF, 0xFE, (byte)'x'];
        LinexException ex = Assert.Throws<LinexException>(() => LineCounter.CountUtf8(bad, "bad.txt"));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void HasNulPrefix_DetectsBinary()
    {
        Assert.True(LineCounter.HasNulPrefix("a\0b"u8));
        Assert.False(LineCounter.HasNulPrefix("ab"u8));
    }

    [Fact]
    public void OnlyNewline_IsOneEmptyLine()
    {
        LineStats s = LineCounter.Count("\n");
        Assert.Equal(1, s.Lines);
        Assert.Equal(1, s.Empty);
        Assert.Equal(0, s.Nonempty);
        Assert.Equal(0, s.Longest);
    }

    [Fact]
    public void LongerThan_CollectsStrictlyGreater()
    {
        var hits = new List<LongLineHit>();
        LineStats s = LineCounter.Count("ab\nabcd\nabc\n", "t.txt", 3, hits);
        Assert.Equal(3, s.Lines);
        Assert.Equal(4, s.Longest);
        LongLineHit hit = Assert.Single(hits);
        Assert.Equal("t.txt", hit.Path);
        Assert.Equal(2, hit.Line);
        Assert.Equal(4, hit.Length);
    }

    [Fact]
    public void LongerThan_Crlf_LineNumbersMatchLf()
    {
        var lfHits = new List<LongLineHit>();
        var crlfHits = new List<LongLineHit>();
        LineCounter.Count("x\nlongline\n", "a", 3, lfHits);
        LineCounter.Count("x\r\nlongline\r\n", "a", 3, crlfHits);
        Assert.Equal(lfHits, crlfHits);
        Assert.Equal(2, lfHits[0].Line);
    }

    [Fact]
    public void Histogram_Boundaries_Inclusive()
    {
        LineStats emptyLine = LineCounter.Count("\n");
        Assert.Equal(1, emptyLine.Bucket0To40);
        Assert.Equal(0, emptyLine.Bucket41To80);

        LineStats at40 = LineCounter.Count(new string('a', 40));
        Assert.Equal(1, at40.Bucket0To40);
        Assert.Equal(0, at40.Bucket41To80);

        LineStats at41 = LineCounter.Count(new string('a', 41));
        Assert.Equal(0, at41.Bucket0To40);
        Assert.Equal(1, at41.Bucket41To80);

        LineStats at80 = LineCounter.Count(new string('a', 80));
        Assert.Equal(1, at80.Bucket41To80);
        Assert.Equal(0, at80.Bucket81To120);

        LineStats at81 = LineCounter.Count(new string('a', 81));
        Assert.Equal(0, at81.Bucket41To80);
        Assert.Equal(1, at81.Bucket81To120);

        LineStats at120 = LineCounter.Count(new string('a', 120));
        Assert.Equal(1, at120.Bucket81To120);
        Assert.Equal(0, at120.Bucket121Plus);

        LineStats at121 = LineCounter.Count(new string('a', 121));
        Assert.Equal(0, at121.Bucket81To120);
        Assert.Equal(1, at121.Bucket121Plus);
    }

    [Fact]
    public void EmptyInput_Histogram_AllZero()
    {
        LineStats s = LineCounter.Count("");
        Assert.Equal(0, s.Bucket0To40);
        Assert.Equal(0, s.Bucket41To80);
        Assert.Equal(0, s.Bucket81To120);
        Assert.Equal(0, s.Bucket121Plus);
    }
}
