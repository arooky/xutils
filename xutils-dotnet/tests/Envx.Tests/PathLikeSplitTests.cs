namespace Envx.Tests;

public class PathLikeSplitTests
{
    [Fact]
    public void Tokenize_Windows_SkipsEmptyAndStripsQuotes()
    {
        IReadOnlyList<string> tokens = PathLikeSplit.Tokenize(@"C:\a;;""C:\Program Files\b"";C:\c", isWindows: true);
        Assert.Equal(["C:\\a", "C:\\Program Files\\b", "C:\\c"], tokens);
    }

    [Fact]
    public void Tokenize_Unix_SplitsOnColon()
    {
        IReadOnlyList<string> tokens = PathLikeSplit.Tokenize("/usr/bin::/opt/bin:/usr/bin", isWindows: false);
        Assert.Equal(["/usr/bin", "/opt/bin", "/usr/bin"], tokens);
    }

    [Fact]
    public void Tokenize_Empty_ReturnsEmpty()
        => Assert.Empty(PathLikeSplit.Tokenize("", isWindows: true));

    [Fact]
    public void DuplicateOf_Windows_SlashAndCase()
    {
        string[] entries = [@"C:\Windows", @"C:/windows", @"D:\other"];
        IReadOnlyList<int?> dups = PathLikeSplit.DuplicateOf(entries, isWindows: true);
        Assert.Null(dups[0]);
        Assert.Equal(1, dups[1]);
        Assert.Null(dups[2]);
    }

    [Fact]
    public void DuplicateOf_Unix_IsCaseSensitive()
    {
        string[] entries = ["/usr/bin", "/USR/bin", "/usr/bin"];
        IReadOnlyList<int?> dups = PathLikeSplit.DuplicateOf(entries, isWindows: false);
        Assert.Null(dups[0]);
        Assert.Null(dups[1]);
        Assert.Equal(1, dups[2]);
    }

    [Fact]
    public void Normalize_Windows_KeepsDriveRelativeVsRoot()
    {
        string driveRel = PathLikeSplit.NormalizeForComparison("C:", isWindows: true);
        string driveRoot = PathLikeSplit.NormalizeForComparison(@"C:\", isWindows: true);
        Assert.NotEqual(driveRel, driveRoot);
    }

    [Fact]
    public void Separator_MatchesPlatform()
    {
        Assert.Equal(';', PathLikeSplit.Separator(isWindows: true));
        Assert.Equal(':', PathLikeSplit.Separator(isWindows: false));
    }
}
