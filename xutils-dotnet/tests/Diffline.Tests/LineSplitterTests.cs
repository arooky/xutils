using Diffline;

namespace Diffline.Tests;

internal static class TestLines
{
    internal static string[] Split(string text, bool trim = false, bool collapse = false)
    {
        using var reader = new StringReader(text);
        return [.. new LineSplitter(trim, collapse, new ComparisonStorage(), default).Read(reader).Select(row => row.ToString())];
    }

    internal static string[] TrimEnds(string[] lines)
        => Split(string.Concat(lines.Select(line => line + "\n")), trim: true);

    internal static string[] CollapseSpace(string[] lines)
        => Split(string.Concat(lines.Select(line => line + "\n")), collapse: true);

    internal static string[] DecodeUtf8(byte[] bytes, string source)
    {
        using var input = new MemoryStream(bytes);
        return [.. new LineSplitter(false, false, new ComparisonStorage(), default).Read(input, source).Select(row => row.ToString())];
    }
}

/// <summary>用内存输入覆盖实际分块解码与分行路径。</summary>
public class LineSplitterTests
{
    [Fact]
    public void EmptyInput_IsZeroLines()
        => Assert.Empty(TestLines.Split(""));

    [Fact]
    public void SingleLineWithoutNewline_CountsOne()
        => Assert.Equal(["hello"], TestLines.Split("hello"));

    [Fact]
    public void TrailingNewline_DoesNotAddExtraEmptyLine()
        => Assert.Equal(["hello"], TestLines.Split("hello\n"));

    [Fact]
    public void BlankLine_IsPreserved()
        => Assert.Equal(["a", "", "b"], TestLines.Split("a\n\nb\n"));

    [Fact]
    public void Crlf_SameLinesAsLf()
        => Assert.Equal(TestLines.Split("a\nb\n"), TestLines.Split("a\r\nb\r\n"));

    [Fact]
    public void BareCr_IsNewline()
        => Assert.Equal(["a", "b"], TestLines.Split("a\rb"));

    [Fact]
    public void OnlyNewline_IsOneEmptyLine()
        => Assert.Equal([""], TestLines.Split("\n"));

    [Fact]
    public void TrimEnds_StripsLeadingAndTrailingWhitespace()
        => Assert.Equal(["foo", "bar"], TestLines.TrimEnds(["  foo\t", "bar  "]));

    [Fact]
    public void TrimEnds_DoesNotFoldInternalWhitespace()
        => Assert.Equal(["foo  bar"], TestLines.TrimEnds(["  foo  bar  "]));

    [Fact]
    public void TrimEnds_BlankLineBecomesEmpty()
        => Assert.Equal(["", "x"], TestLines.TrimEnds(["   ", " x "]));

    [Fact]
    public void TrimEnds_EmptyInput_IsEmpty()
        => Assert.Empty(TestLines.TrimEnds([]));

    [Fact]
    public void CollapseSpace_FoldsRunsOfSpaceAndTab()
        => Assert.Equal(["foo bar", "a b c"], TestLines.CollapseSpace(["foo  bar", "a\t\tb\t c"]));

    [Fact]
    public void CollapseSpace_DoesNotTrim()
        => Assert.Equal([" foo bar "], TestLines.CollapseSpace(["  foo   bar  "]));

    [Fact]
    public void CollapseSpace_LeavesOtherWhitespace()
        => Assert.Equal(["foo\u00A0\u00A0bar"], TestLines.CollapseSpace(["foo\u00A0\u00A0bar"]));

    [Fact]
    public void CollapseSpace_EmptyInput_IsEmpty()
        => Assert.Empty(TestLines.CollapseSpace([]));

    [Fact]
    public void DecodeUtf8_StripsBom()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n'];
        Assert.Equal(["a"], TestLines.DecodeUtf8(bom, "in"));
    }

    [Fact]
    public void DecodeUtf8_InvalidBytes_Throws()
    {
        byte[] bad = [0xFF, 0xFE, (byte)'x'];
        DifflineException ex = Assert.Throws<DifflineException>(() => TestLines.DecodeUtf8(bad, "bad.txt"));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void DecodeUtf8_BomOnly_IsEmptyText()
        => Assert.Empty(TestLines.DecodeUtf8([0xEF, 0xBB, 0xBF], "bom"));

    [Theory]
    [InlineData(new byte[] { 0xE4, 0xB8 })]
    [InlineData(new byte[] { 0xC3 })]
    [InlineData(new byte[] { 0xED, 0xA0, 0x80 })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0xE4 })]
    public void DecodeUtf8_TruncatedOrIllegal_IsInvalidEncoding(byte[] utf8)
    {
        DifflineException ex = Assert.Throws<DifflineException>(() => TestLines.DecodeUtf8(utf8, "cut.txt"));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        Assert.Equal("invalid UTF-8 encoding: 'cut.txt'", ex.Message);
    }

    [Fact]
    public void NormalizeOrder_IsSplitThenUnicodeTrimThenAsciiCollapse()
    {
        string[] split = TestLines.Split("  Foo\t\tBar \n\u00A0Baz  qux\t\n");
        Assert.Equal(["  Foo\t\tBar ", "\u00A0Baz  qux\t"], split);

        string[] trimmed = TestLines.TrimEnds(split);
        Assert.Equal(["Foo\t\tBar", "Baz  qux"], trimmed);

        string[] collapsed = TestLines.CollapseSpace(trimmed);
        Assert.Equal(["Foo Bar", "Baz qux"], collapsed);

        string[] collapsedFirst = TestLines.CollapseSpace(split);
        Assert.Equal([" Foo Bar ", "\u00A0Baz qux "], collapsedFirst);
    }

    [Fact]
    public void BareCrAndCrlf_DoNotInventTrailingEmptyLine()
    {
        Assert.Equal(["a", "b"], TestLines.Split("a\rb\r"));
        Assert.Equal(["a", "b"], TestLines.Split("a\r\nb\r\n"));
        Assert.Equal([""], TestLines.Split("\r"));
        Assert.Equal([""], TestLines.Split("\r\n"));
        Assert.Equal(["a", ""], TestLines.Split("a\n\n"));
        Assert.Equal(["a", "b"], TestLines.Split("a\nb"));
    }
}
