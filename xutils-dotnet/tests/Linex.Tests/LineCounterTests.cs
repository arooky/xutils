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

    [Fact]
    public void MixedNewlines_LfCrlfAndBareCr()
    {
        LineStats s = LineCounter.Count("a\nb\r\nc\rd");
        Assert.Equal(4, s.Lines);
        Assert.Equal(0, s.Empty);
        Assert.Equal(4, s.Nonempty);
        Assert.Equal(1, s.Longest);
        Assert.Equal(4, s.Bucket0To40);
    }

    [Fact]
    public void NoTrailingNewline_StillCountsLastLine()
    {
        LineStats s = LineCounter.Count("a\nb");
        Assert.Equal(2, s.Lines);
        Assert.Equal(0, s.Empty);
        Assert.Equal(2, s.Nonempty);
    }

    [Fact]
    public void BomOnly_IsZeroLines()
    {
        LineStats s = LineCounter.CountUtf8([0xEF, 0xBB, 0xBF], "bom");
        Assert.Equal(0, s.Lines);
        Assert.Equal(0, s.Longest);
    }

    [Fact]
    public void NonBmp_CountsOneRuneNotTwoUtf16Units()
    {
        // U+1F600 😀：1 个标量、2 个 UTF-16 单元、终端常占 2 列。
        const string emoji = "\U0001F600";
        Assert.Equal(2, emoji.Length);
        LineStats s = LineCounter.Count(emoji);
        Assert.Equal(1, s.Lines);
        Assert.Equal(1, s.Nonempty);
        Assert.Equal(1, s.Longest);
        Assert.Equal(1, s.Bucket0To40);
    }

    [Fact]
    public void CombiningCharacter_CountsScalarsNotGrapheme()
    {
        // e + U+0301 是 1 个字素、2 个标量，显示列通常为 1。
        const string decomposed = "e\u0301";
        Assert.Equal(2, decomposed.EnumerateRunes().Count());
        LineStats s = LineCounter.Count(decomposed);
        Assert.Equal(2, s.Longest);
        Assert.Equal(1, s.Nonempty);
    }

    [Fact]
    public void ZwjSequence_CountsEachScalar()
    {
        // 家庭表情：4 个非 BMP 标量 + 3 个 ZWJ = 7 rune，UTF-16 长度为 11，显示列不是 7。
        const string family = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";
        Assert.Equal(11, family.Length);
        Assert.Equal(7, family.EnumerateRunes().Count());
        LineStats s = LineCounter.Count(family);
        Assert.Equal(7, s.Longest);
        Assert.Equal(1, s.Nonempty);
    }

    [Theory]
    [InlineData("\u00A0")]
    [InlineData("\u3000")]
    [InlineData("\u2003")]
    [InlineData(" \t\u00A0\u3000")]
    public void UnicodeWhiteSpace_IsEmpty(string line)
    {
        LineStats s = LineCounter.Count(line);
        Assert.Equal(1, s.Lines);
        Assert.Equal(1, s.Empty);
        Assert.Equal(0, s.Nonempty);
        Assert.Equal(line.EnumerateRunes().Count(), s.Longest);
        Assert.Equal(1, s.Bucket0To40 + s.Bucket41To80 + s.Bucket81To120 + s.Bucket121Plus);
    }

    [Fact]
    public void ZeroWidthSpace_IsNotEmpty()
    {
        LineStats s = LineCounter.Count("\u200B");
        Assert.Equal(1, s.Lines);
        Assert.Equal(0, s.Empty);
        Assert.Equal(1, s.Nonempty);
        Assert.Equal(1, s.Longest);
    }

    [Fact]
    public void WhitespaceLine_BucketsByRuneLength()
    {
        string spaces = new string('\u3000', 41);
        LineStats s = LineCounter.Count(spaces);
        Assert.Equal(1, s.Empty);
        Assert.Equal(0, s.Nonempty);
        Assert.Equal(41, s.Longest);
        Assert.Equal(0, s.Bucket0To40);
        Assert.Equal(1, s.Bucket41To80);

        var hits = new List<LongLineHit>();
        LineCounter.Count(spaces, "w", 40, hits);
        Assert.Equal(41, Assert.Single(hits).Length);
        hits.Clear();
        LineCounter.Count(spaces, "w", 41, hits);
        Assert.Empty(hits);
    }

    [Fact]
    public void HasNulPrefix_OnlyFirst8KiB()
    {
        byte[] atBoundary = new byte[8192];
        Array.Fill(atBoundary, (byte)'a');
        atBoundary[8191] = 0;
        Assert.True(LineCounter.HasNulPrefix(atBoundary));

        byte[] after = new byte[8193];
        Array.Fill(after, (byte)'a');
        after[8192] = 0;
        Assert.False(LineCounter.HasNulPrefix(after));
    }

    [Fact]
    public void TruncatedUtf8_Throws()
    {
        byte[] bad = [0xE2, 0x82];
        LinexException ex = Assert.Throws<LinexException>(() => LineCounter.CountUtf8(bad, "cut"));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void TextMetrics_Disabled_DoesNotAttach()
    {
        Utf8Count counted = LineCounter.CountUtf8("ab\n"u8.ToArray(), "off", longerThan: null, hits: null, textMetrics: false);
        Assert.Null(counted.Metrics);
        Assert.Equal(1, counted.Stats.Lines);
        Assert.Equal(2, counted.Stats.Longest);
    }

    [Fact]
    public void TextMetrics_EmptyAndBomOnly()
    {
        AssertMetrics([], 0, 0, 0, 0, 0, 0, 0);
        AssertMetrics([0xEF, 0xBB, 0xBF], 0, 0, 0, 0, 3, 0, 0);
    }

    [Fact]
    public void TextMetrics_Newlines_CountScalarsNotExtraWords()
    {
        AssertMetrics("\n"u8.ToArray(), 1, 1, 0, 0, 1, 1, 0);
        AssertMetrics("\r"u8.ToArray(), 1, 1, 0, 0, 1, 1, 0);
        AssertMetrics("\r\n"u8.ToArray(), 1, 1, 0, 0, 2, 2, 0);
        AssertMetrics("\n\r"u8.ToArray(), 2, 2, 0, 0, 2, 2, 0);
        AssertMetrics("a\nb\r\nc\rd"u8.ToArray(), 4, 0, 4, 1, 8, 8, 4);
    }

    [Fact]
    public void TextMetrics_TrailingNewline_ChangesScalarsNotLineCount()
    {
        AssertMetrics("hello"u8.ToArray(), 1, 0, 1, 5, 5, 5, 1);
        AssertMetrics("hello\n"u8.ToArray(), 1, 0, 1, 5, 6, 6, 1);
        AssertMetrics("hello world"u8.ToArray(), 1, 0, 1, 11, 11, 11, 2);
    }

    [Fact]
    public void TextMetrics_BomIsBytesOnly_SecondBomIsScalar()
    {
        AssertMetrics([0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n'], 1, 0, 1, 1, 5, 2, 1);
        AssertMetrics([0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, (byte)'a'], 1, 0, 1, 2, 7, 2, 1);
    }

    [Fact]
    public void TextMetrics_SupplementaryCombiningZwj()
    {
        AssertMetrics([0xF0, 0x9F, 0x98, 0x80], 1, 0, 1, 1, 4, 1, 1);
        AssertMetrics([0x65, 0xCC, 0x81], 1, 0, 1, 2, 3, 2, 1);
        AssertMetrics(
            [0xF0, 0x9F, 0x91, 0xA8, 0xE2, 0x80, 0x8D, 0xF0, 0x9F, 0x91, 0xA9],
            1, 0, 1, 3, 11, 3, 1);
    }

    [Fact]
    public void TextMetrics_NbspSplits_ZwspDoesNot()
    {
        AssertMetrics([0x61, 0xC2, 0xA0, 0x62], 1, 0, 1, 3, 4, 3, 2);
        AssertMetrics([0xC2, 0xA0], 1, 1, 0, 1, 2, 1, 0);
        AssertMetrics([0x61, 0xE2, 0x80, 0x8B, 0x62], 1, 0, 1, 3, 5, 3, 1);
        AssertMetrics([0xE2, 0x80, 0x8B], 1, 0, 1, 1, 3, 1, 1);
    }

    [Fact]
    public void TextMetrics_ChineseIsWhitespaceDelimited()
    {
        AssertMetrics([0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, 0xE4, 0xB8, 0x96, 0xE7, 0x95, 0x8C], 1, 0, 1, 4, 12, 4, 1);
        AssertMetrics(
            [0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, 0x20, 0xE4, 0xB8, 0x96, 0xE7, 0x95, 0x8C],
            1, 0, 1, 5, 13, 5, 2);
    }

    [Fact]
    public void TextMetrics_NulInsideExplicitText_IsOneWord()
    {
        AssertMetrics([0x61, 0x00, 0x62, 0x0A], 1, 0, 1, 3, 4, 4, 1);
    }

    [Fact]
    public void TextMetrics_InvalidUtf8_ThrowsBeforeMetrics()
    {
        LinexException ex = Assert.Throws<LinexException>(() =>
            LineCounter.CountUtf8([0xFF], "bad", longerThan: null, hits: null, textMetrics: true));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    private static void AssertMetrics(
        byte[] raw,
        int lines,
        int empty,
        int nonempty,
        int longest,
        long bytes,
        long scalars,
        long words)
    {
        Utf8Count counted = LineCounter.CountUtf8(raw, "mem", longerThan: null, hits: null, textMetrics: true);
        Assert.Equal(lines, counted.Stats.Lines);
        Assert.Equal(empty, counted.Stats.Empty);
        Assert.Equal(nonempty, counted.Stats.Nonempty);
        Assert.Equal(longest, counted.Stats.Longest);
        Assert.Equal(lines, counted.Stats.Empty + counted.Stats.Nonempty);
        TextMetrics metrics = Assert.IsType<TextMetrics>(counted.Metrics);
        Assert.Equal(bytes, metrics.Bytes);
        Assert.Equal(scalars, metrics.Scalars);
        Assert.Equal(words, metrics.Words);
    }
}
