using Pathx;

namespace Pathx.Tests;

/// <summary>
/// change-extension 的词法边界（设计文档 §2.10，v0.8）。
/// 纯函数、零 I/O。扩展名切分沿用 SplitExtensions；不折叠前缀 "." / ".." / 重复分隔符。
/// </summary>
public class ChangeExtensionLexicalTests
{
    private static string Change(string input, string extension, PathStyle style, char sep)
        => PathLexical.ChangeExtension(input, extension, style, sep).Path;

    [Theory]
    [InlineData("a.tar.gz", "txt", "a.tar.txt")]
    [InlineData("a.tar.gz", "", "a.tar")]
    [InlineData(".gitignore", "txt", ".gitignore.txt")]
    [InlineData(".gitignore", "", ".gitignore")]
    [InlineData(".tar.gz", "txt", ".tar.txt")]
    [InlineData(".tar.gz", "", ".tar")]
    [InlineData("a.", "txt", "a..txt")]
    [InlineData("a.", "", "a.")]
    [InlineData("a.txt.", "md", "a.txt..md")]
    [InlineData("a.txt.", "", "a.txt.")]
    [InlineData("Makefile", "txt", "Makefile.txt")]
    [InlineData("Makefile", "", "Makefile")]
    [InlineData("a..b", "txt", "a..txt")]
    [InlineData("a..b", "", "a.")]
    [InlineData("文件.tar.gz", "txt", "文件.tar.txt")]
    [InlineData("文档", "txt", "文档.txt")]
    [InlineData(" a.txt", "md", " a.md")]
    [InlineData("Makefile ", "txt", "Makefile .txt")]
    [InlineData("a.txt ", "md", "a.md")]
    public void LastExtension_RelativeName(string input, string extension, string expected)
    {
        Assert.Equal(expected, Change(input, extension, PathStyle.Auto, '/'));
        Assert.Equal(input, PathLexical.ChangeExtension(input, extension, PathStyle.Auto, '/').Input);
    }

    [Theory]
    [InlineData(".", "txt", ".")]
    [InlineData("..", "txt", "..")]
    [InlineData("foo/.", "txt", "foo/.")]
    [InlineData("foo/..", "txt", "foo/..")]
    [InlineData("foo/./", "txt", "foo/.")]
    [InlineData("foo/../", "txt", "foo/..")]
    [InlineData("./../a.txt", "md", "./../a.md")]
    [InlineData("foo/../bar.txt", "md", "foo/../bar.md")]
    [InlineData("foo/./bar.txt", "md", "foo/./bar.md")]
    [InlineData("a//b.txt", "md", "a//b.md")]
    [InlineData("a/b.txt/", "md", "a/b.md")]
    [InlineData("foo//", "txt", "foo.txt")]
    public void PreservesDotSegments_AndRepeatedSeparators(string input, string extension, string expected)
        => Assert.Equal(expected, Change(input, extension, PathStyle.Auto, '/'));

    [Fact]
    public void PureRoots_DoNotGainExtension()
    {
        Assert.Equal("/", Change("/", "txt", PathStyle.Unix, '/'));
        Assert.Equal("//", Change("//", "txt", PathStyle.Unix, '/'));
        Assert.Equal(@"C:\", Change(@"C:\", "txt", PathStyle.Windows, '\\'));
        Assert.Equal(@"\\server\share", Change(@"\\server\share", "txt", PathStyle.Windows, '\\'));
        Assert.Equal(@"\\server\share", Change(@"\\server\share\", "txt", PathStyle.Windows, '\\'));
        Assert.Equal(@"\\?\", Change(@"\\?\", "txt", PathStyle.Windows, '\\'));
    }

    [Fact]
    public void UncAndDriveRelative_AndLongPrefix()
    {
        Assert.Equal(@"\\server\share\a.tar.txt",
            Change(@"\\server\share\a.tar.gz", "txt", PathStyle.Windows, '\\'));
        Assert.Equal(@"\\?\C:\a.md",
            Change(@"\\?\C:\a.txt", "md", PathStyle.Windows, '\\'));
        Assert.Equal(@"C:\foo.md",
            Change("C:foo.txt", "md", PathStyle.Windows, '\\'));
        Assert.Equal(@"C:\foo\..\bar.md",
            Change(@"C:foo\..\bar.txt", "md", PathStyle.Windows, '\\'));
    }

    [Fact]
    public void AsUnix_BackslashIsLiteral()
    {
        Assert.Equal(@"a\b.md", Change(@"a\b.txt", "md", PathStyle.Unix, '/'));
        Assert.Equal(@"a/b\c.md", Change(@"a/b\c.txt", "md", PathStyle.Unix, '/'));
        Assert.Equal("C:foo.md", Change("C:foo.txt", "md", PathStyle.Unix, '/'));
        Assert.Equal(@"\\server\share.txt", Change(@"\\server\share", "txt", PathStyle.Unix, '/'));
    }

    [Fact]
    public void MixedSeparators_FollowOutputStyle()
    {
        Assert.Equal(@"a\b\c.md", Change(@"a/b\c.txt", "md", PathStyle.Windows, '\\'));
        Assert.Equal("a/b/c.md", Change(@"a/b\c.txt", "md", PathStyle.Auto, '/'));
        Assert.Equal(@"a\\b.md", Change("a//b.txt", "md", PathStyle.Windows, '\\'));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a.txt")]
    public void EmptyPath_IsInvalidPath(string extension)
    {
        PathxException ex = Assert.Throws<PathxException>(
            () => PathLexical.ChangeExtension("", extension, PathStyle.Auto, '/'));
        Assert.Equal("invalid_path", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData("tar.gz")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData(".")]
    public void IllegalExtension_IsInvalidExtension(string extension)
    {
        PathxException ex = Assert.Throws<PathxException>(
            () => PathLexical.ChangeExtension("a.txt", extension, PathStyle.Auto, '/'));
        Assert.Equal("invalid_extension", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        Assert.Contains(extension, ex.Message);
    }

    [Fact]
    public void SpaceOnlyExtension_IsNotTrimmed()
    {
        Assert.Equal("a. ", Change("a.txt", " ", PathStyle.Auto, '/'));
    }
}
