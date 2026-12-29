namespace Gitrecent.Tests;

public partial class CliTests
{
    [Fact]
    public void StagedContent_RealSparseIndexAndSha256()
    {
        lock (Gate)
        {
            using var repo = new TempRepo(sha256: true);
            using var env = new GitEnvScope();
            repo.Commit("off/a", "原件\n", "稀疏目录");
            repo.Commit("on/b", "可见", "保留目录");
            repo.Git("sparse-checkout", "set", "--cone", "--sparse-index", "on");
            Assert.False(File.Exists(Path.Join(repo.Root, "off/a")));
            Assert.Contains("off/", repo.GitCapture("ls-files", "--sparse"));
            string index = Path.Join(repo.Root, ".git/index");
            byte[] before = File.ReadAllBytes(index);
            Assert.Equal("原件\n"u8.ToArray(), GitProcess.StagedContent(repo.Root, "off/a").ToArray());
            Assert.Equal(before, File.ReadAllBytes(index));
        }
    }

    [Theory]
    [InlineData("--files-only")]
    [InlineData("--staged")]
    [InlineData("--unstaged")]
    [InlineData("--untracked")]
    [InlineData("--net")]
    [InlineData("--status", "A")]
    [InlineData("--extensions", "cs")]
    [InlineData("--limit", "10")]
    [InlineData("--range", "a..b")]
    [InlineData("--group", "directory")]
    [InlineData("-v")]
    [InlineData("-q")]
    [InlineData("-0")]
    [InlineData("--existing")]
    [InlineData("--man")]
    [InlineData("--completion", "bash")]
    [InlineData("--staged-content", "other")]
    [InlineData("--repo", "second")]
    [InlineData("repo")]
    [InlineData("--", "path")]
    public void StagedContent_OnlyOneLiteralBeforeGit(params string[] args)
    {
        var result = Run(["--repo", "missing", "--staged-content", "a", .. args]);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.StdOut);
        Assert.Contains("--staged-content", result.StdErr);
    }

    [Fact]
    public void StagedContent_JsonRejectsAsUsage()
    {
        var result = Run("--staged-content", "a", "--json");
        Assert.Equal(2, result.Exit);
        Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(result.StdErr);
        Assert.Equal(2, Run("--repo", "missing").Exit);
    }

    [Theory]
    [InlineData("../a")]
    [InlineData("a//b")]
    [InlineData("/a")]
    [InlineData("a/./b")]
    [InlineData("a/")]
    [InlineData("C:/a")]
    [InlineData(".")]
    [InlineData("a/..")]
    public void StagedContent_RejectsAmbiguousPath(string name)
    {
        var result = Run("--repo", "missing", "--staged-content", name);
        Assert.Equal(3, result.Exit);
        Assert.Empty(result.StdOut);
    }
}

public class StagedProtocolTests
{
    [Fact]
    public void StagedContent_RejectsBrokenAndDuplicateRecords()
    {
        string id = new('a', 64);
        string record = $"100755 {id} 0\t名字\t\n\0  ctime: 0:0\n  mtime: 0:0\n  dev: 0\tino: 0\n  uid: 0\tgid: 0\n  size: 0\tflags: 40004000\n";
        Assert.Equal(id, StagedEntry.ObjectId(record, "名字\t\n"));
        var intent = record.Replace("40004000", "20004000");
        Assert.Equal(4, Assert.Throws<GitrecentException>(() => StagedEntry.ObjectId(intent, "名字\t\n")).ExitCode);
        Assert.Empty(StagedEntry.Blob(System.Text.Encoding.ASCII.GetBytes($"{id} blob 0\n\n"), id).ToArray());
        foreach (string malformed in new[] { record + record, record[..^1], record.Replace("flags:", "unknown:"),
            record.Replace("size: 0", "size: 0\tunknown: 0"), record.Replace("size: 0", "size: 4294967296"),
            record.Replace("ctime: 0:0", "ctime: missing"), record.Replace("ino:", "id:"),
            record.Replace("gid: 0", "gid: 0\0"), record.Replace("40004000", "0\0"),
            record.Replace(id, "HEAD"), record.Replace("40004000", "invalid"), record.Replace("0\t名字", "4\t名字") })
            Assert.Equal(1, Assert.Throws<GitrecentException>(() => StagedEntry.ObjectId(malformed, "名字\t\n")).ExitCode);
        foreach (string bad in new[] { $"{id} blob 1\n", $"{id} blob 3\nabc", $"{id} blob 1\nab\n", $"other blob 0\n\n" })
            Assert.Equal(1, Assert.Throws<GitrecentException>(() => StagedEntry.Blob(System.Text.Encoding.UTF8.GetBytes(bad), id)).ExitCode);
    }
}
