using System.Text.Json;
using static Gitwhy.Tests.CliTests;

namespace Gitwhy.Tests;

public class ShowFilesTests
{
    private static JsonElement Result(CliResult cli)
    {
        Assert.Equal("", cli.StdErr);
        Assert.Equal(0, cli.Exit);
        using var doc = JsonDocument.Parse(cli.StdOut);
        return doc.RootElement.GetProperty("result").Clone();
    }

    private static string[] Files(JsonElement result)
        => result.GetProperty("files").EnumerateArray().Select(p => p.GetString() ?? throw new InvalidDataException("路径不能为 null")).ToArray();

    [Theory]
    [InlineData("/a \n", false, "/a ")]
    [InlineData("/a\r\n", false, "/a\r")]
    [InlineData("/a\n\n", false, "/a\n")]
    [InlineData("/a\n \n", false, "/a\n ")]
    [InlineData("C:/中文　\r\n", true, "C:/中文　")]
    [InlineData("C:/中文　\n", true, "C:/中文　")]
    [InlineData("  unchanged ", true, "  unchanged ")]
    public void TopLevel_OnlyStripsProtocolTerminator(string output, bool windows, string expected)
        => Assert.Equal(expected, GitProcess.TopLevelPath(output, windows));

    [Fact]
    public void TopLevel_TrueGitPreservesSignificantWhitespace()
    {
        using var outer = new TempRepo();
        using var source = new TempRepo();
        source.Commit("file", "data\n", "记录");
        string[] endings = OperatingSystem.IsWindows() ? ["　"] : ["　", " ", "\t", "\r", "\n", "\r\n", "\n "];
        foreach (string ending in endings)
        {
            string destination = Path.Combine(outer.Root, "子仓库" + ending);
            outer.Git("clone", "--", source.Root, destination);
            JsonElement report = Result(RunInCwd(destination, "--line", "1", "file", "--show-files", "--json"));
            Assert.EndsWith("子仓库" + ending, report.GetProperty("repo").GetString());
            Assert.Equal(source.RevParse("HEAD"), report.GetProperty("sha").GetString());
            Assert.Equal(["file"], Files(report));
        }
    }

    [Theory]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public void Examples_TraceAttributedCommitRatherThanSnapshot(string format)
    {
        using var repo = new TempRepo(format);
        repo.Write("README.md", "original\nsecond\n");
        repo.Write("src/中文 文件😀.txt", "one\n");
        repo.Git("add", "--", "README.md", "src");
        repo.Git("commit", "-m", "第一次提交");
        string origin = repo.RevParse("HEAD");
        repo.Commit("README.md", "original\nupdated\n", "第二次提交");
        string snapshot = repo.RevParse("HEAD");
        repo.Git("commit", "--allow-empty", "-m", "空提交");
        var line = RunInCwd(repo.Root, "--line", "1", "README.md", "--show-files");
        Assert.Equal(0, line.Exit);
        Assert.Empty(line.StdErr);
        Assert.EndsWith("files      2\n  README.md\n  src/中文 文件😀.txt\n", line.StdOut);
        var latest = RunInCwd(repo.Root, "README.md", "--show-files");
        Assert.Equal(0, latest.Exit);
        Assert.EndsWith("files      1\n  README.md\n", latest.StdOut);
        var plain = Result(RunInCwd(repo.Root, "--json", "README.md"));
        Assert.False(plain.TryGetProperty("files", out _));
        var path = Result(RunInCwd(repo.Root, "--json", "--revision", "HEAD", "--show-files", "--stat", "README.md"));
        Assert.Equal(snapshot, path.GetProperty("sha").GetString());
        Assert.Equal(["README.md"], Files(path));
        repo.Write("README.md", "dirty\nsecond\n");
        Assert.Equal(4, RunInCwd(repo.Root, "--line", "1", "README.md", "--show-files").Exit);
        var pinned = Result(RunInCwd(repo.Root, "--revision", snapshot, "--line", "1", "--json", "-q", "--show-files", "README.md"));
        Assert.Equal(origin, pinned.GetProperty("sha").GetString());
        Assert.Equal(snapshot, pinned.GetProperty("revision").GetString());
        Assert.Equal(["README.md", "src/中文 文件😀.txt"], Files(pinned));
    }

    [Fact]
    public void MergeComparedToFirstParentOnly()
    {
        using var repo = new TempRepo();
        repo.Commit("base", "base", "初始");
        repo.Git("checkout", "-b", "topic");
        repo.Commit("feature", "feature", "分支");
        repo.Git("checkout", "master");
        repo.Commit("master-only", "master", "主线");
        repo.Git("merge", "--no-ff", "--no-commit", "topic");
        repo.Commit("merge-only", "merge", "合并");
        var report = Result(RunInCwd(repo.Root, "--json", "--show-files", "merge-only"));
        Assert.Equal(repo.RevParse("HEAD"), report.GetProperty("sha").GetString());
        Assert.Equal(["feature", "merge-only"], Files(report));
    }

    [Fact]
    public void RenameShowsBothPathsAndDeletion()
    {
        using var repo = new TempRepo();
        repo.Commit("original", "hello\n", "首次提交");
        repo.Commit("deleted", "remove\n", "另一个文件");
        repo.Git("mv", "original", "renamed");
        repo.Git("rm", "deleted");
        repo.Git("commit", "-m", "移动并删除");
        var report = Result(RunInCwd(repo.Root, "--json", "--follow", "--show-files", "renamed"));
        Assert.Equal(["deleted", "original", "renamed"], Files(report));
    }

    [Fact]
    public void SpecialNamesAreUnambiguous()
    {
        using var repo = new TempRepo();
        const string special = "strange\"\n\r\t\\x ";
        repo.CommitBlob(special, "hello\n", "特殊路径");
        var report = Result(RunInCwd(repo.Root, "--json", "--show-files", "."));
        Assert.Equal([special], Files(report));
        var human = RunInCwd(repo.Root, "--show-files", ".");
        Assert.Equal(0, human.Exit);
        Assert.Contains("  \"strange\\\"\\n\\r\\t\\\\x \"\n", human.StdOut);
    }

    [Fact]
    public void ByteLimitExactAndOverflow()
    {
        using var repo = new TempRepo();
        repo.Commit("文件", "content", "边界");
        var report = Result(RunInCwdLimited(repo.Root, 7, "--json", "--show-files", "文件"));
        Assert.Equal(["文件"], Files(report));
        var error = RunInCwdLimited(repo.Root, 6, "--json", "--show-files", "文件");
        Assert.Equal(3, error.Exit);
        Assert.Contains("\"code\":\"output_limit\"", error.StdOut);
        Assert.Contains("\"result\":null", error.StdOut);
        Assert.Empty(error.StdErr);
        var human = RunInCwdLimited(repo.Root, 6, "--show-files", "文件");
        Assert.Equal(3, human.Exit);
        Assert.Empty(human.StdOut);
    }

    [Theory]
    [InlineData("--history", "1", "file")]
    [InlineData("--lines", "1:1", "file")]
    [InlineData("-q", "file")]
    [InlineData("--man")]
    [InlineData("--completion", "pwsh")]
    public void RejectsAmbiguousModes(params string[] args)
    {
        var cli = Run(["--show-files", .. args]);
        Assert.Equal(2, cli.Exit);
        Assert.Empty(cli.StdOut);
        Assert.NotEmpty(cli.StdErr);
    }

    [Fact]
    public void ParserPreservesDataAndBoundsRawRecordCount()
    {
        Assert.Empty(GitFileParser.Parse(""));
        Assert.Equal([" a", "A", "a", "b"], GitFileParser.Parse("b\0a\0A\0a\0 a\0"));
        string limit = string.Concat(Enumerable.Repeat("a\0", 10_000));
        Assert.Equal(["a"], GitFileParser.Parse(limit));
        Assert.Equal("output_limit", Assert.Throws<GitwhyException>(() => GitFileParser.Parse(limit + "a\0")).Code);
        Assert.Equal("git_failed", Assert.Throws<GitwhyException>(() => GitFileParser.Parse("incomplete")).Code);
        Assert.Equal("git_failed", Assert.Throws<GitwhyException>(() => GitFileParser.Parse("a\0\0")).Code);
    }
}
