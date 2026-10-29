using Gitwhy;

namespace Gitwhy.Tests;

/// <summary>ls-tree -z 解析：用树对象区分文件、目录和缺路径。</summary>
public class GitTreeParserTests
{
    [Fact]
    public void Parse_FileDirectoryAndNul()
    {
        string text = "100644 blob aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\tnotes.txt\0"
            + "040000 tree bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\tsub\0"
            + "120000 blob cccccccccccccccccccccccccccccccccccccccc\tlink.txt\0";
        IReadOnlyList<TreeEntry> entries = GitTreeParser.Parse(text);
        Assert.Equal(3, entries.Count);
        Assert.True(GitTreeParser.IsBlameableFile(entries[0].Mode, entries[0].Type));
        Assert.Equal("notes.txt", entries[0].Path);
        Assert.False(GitTreeParser.IsBlameableFile(entries[1].Mode, entries[1].Type));
        Assert.False(GitTreeParser.IsBlameableFile(entries[2].Mode, entries[2].Type));
        Assert.False(GitTreeParser.IsBlameableFile("100755", "tree"));
        Assert.True(GitTreeParser.IsBlameableFile("100755", "blob"));
    }

    [Fact]
    public void Parse_Empty_IsMissing()
        => Assert.Empty(GitTreeParser.Parse(""));

    [Fact]
    public void Parse_KeepsSpacesInPath()
    {
        IReadOnlyList<TreeEntry> entries = GitTreeParser.Parse(
            "100644 blob aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\tmy file.txt\0");
        Assert.Equal("my file.txt", entries[0].Path);
    }
}
