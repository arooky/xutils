using Diffline;

namespace Diffline.Tests;

/// <summary>核心纯函数：换行切分与 UTF-8 解码（与 I/O 分离）。</summary>
public class LineSplitterTests
{
    [Fact]
    public void EmptyInput_IsZeroLines()
        => Assert.Empty(LineSplitter.Split(""));

    [Fact]
    public void SingleLineWithoutNewline_CountsOne()
        => Assert.Equal(["hello"], LineSplitter.Split("hello"));

    [Fact]
    public void TrailingNewline_DoesNotAddExtraEmptyLine()
        => Assert.Equal(["hello"], LineSplitter.Split("hello\n"));

    [Fact]
    public void BlankLine_IsPreserved()
        => Assert.Equal(["a", "", "b"], LineSplitter.Split("a\n\nb\n"));

    [Fact]
    public void Crlf_SameLinesAsLf()
        => Assert.Equal(LineSplitter.Split("a\nb\n"), LineSplitter.Split("a\r\nb\r\n"));

    [Fact]
    public void BareCr_IsNewline()
        => Assert.Equal(["a", "b"], LineSplitter.Split("a\rb"));

    [Fact]
    public void OnlyNewline_IsOneEmptyLine()
        => Assert.Equal([""], LineSplitter.Split("\n"));

    [Fact]
    public void TrimEnds_StripsLeadingAndTrailingWhitespace()
        => Assert.Equal(["foo", "bar"], LineSplitter.TrimEnds(["  foo\t", "bar  "]));

    [Fact]
    public void TrimEnds_DoesNotFoldInternalWhitespace()
        => Assert.Equal(["foo  bar"], LineSplitter.TrimEnds(["  foo  bar  "]));

    [Fact]
    public void TrimEnds_BlankLineBecomesEmpty()
        => Assert.Equal(["", "x"], LineSplitter.TrimEnds(["   ", " x "]));

    [Fact]
    public void TrimEnds_EmptyInput_IsEmpty()
        => Assert.Empty(LineSplitter.TrimEnds([]));

    [Fact]
    public void CollapseSpace_FoldsRunsOfSpaceAndTab()
        => Assert.Equal(["foo bar", "a b c"], LineSplitter.CollapseSpace(["foo  bar", "a\t\tb\t c"]));

    [Fact]
    public void CollapseSpace_DoesNotTrim()
        => Assert.Equal([" foo bar "], LineSplitter.CollapseSpace(["  foo   bar  "]));

    [Fact]
    public void CollapseSpace_LeavesOtherWhitespace()
        => Assert.Equal(["foo\u00A0\u00A0bar"], LineSplitter.CollapseSpace(["foo\u00A0\u00A0bar"]));

    [Fact]
    public void CollapseSpace_EmptyInput_IsEmpty()
        => Assert.Empty(LineSplitter.CollapseSpace([]));

    [Fact]
    public void DecodeUtf8_StripsBom()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n'];
        Assert.Equal("a\n", LineSplitter.DecodeUtf8(bom, "in"));
    }

    [Fact]
    public void DecodeUtf8_InvalidBytes_Throws()
    {
        byte[] bad = [0xFF, 0xFE, (byte)'x'];
        DifflineException ex = Assert.Throws<DifflineException>(() => LineSplitter.DecodeUtf8(bad, "bad.txt"));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }
}
