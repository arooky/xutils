using System.Text;
using Gitrecent;

namespace Gitrecent.Tests;

public partial class CliTests
{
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
        source.Commit("file", "data", "记录");
        string[] endings = OperatingSystem.IsWindows() ? ["　"] : ["　", " ", "\t", "\r", "\n", "\r\n", "\n "];
        foreach (string ending in endings)
        {
            string destination = Path.Combine(outer.Root, "子仓库" + ending);
            outer.Git("clone", "--", source.Root, destination);
            CliResult result = RunInCwd(destination, "--json");
            Assert.Equal(0, result.Exit);
            var value = Envelope(result.StdOut).GetProperty("result");
            Assert.EndsWith("子仓库" + ending, value.GetProperty("repo").GetString());
            Assert.Equal(source.ReadHeadSha(), value.GetProperty("commits")[0].GetProperty("sha").GetString());
            Assert.Equal("file\0", RunInCwd(destination, "--files-only", "--existing", "-0").StdOut);
        }
    }

    [Fact]
    public void Examples_FileList_IsStableAndUsesWorkingDirectory()
    {
        using var repo = new TempRepo();
        Assert.Equal(new CliResult(0, "", ""), RunInCwd(repo.Root, "--files-only", "-0"));
        repo.Commit("src/中文 文件.txt", "original", "初始");
        repo.Commit("a.cs", "one", "添加");
        repo.Commit("src/中文 文件.txt", "changed", "变更");
        repo.Commit("-", "file", "减号");
        const string paths = "src/中文 文件.txt\n./-\na.cs\n";
        Assert.Equal(new CliResult(0, paths, ""), RunInCwd(repo.Root, "--files-only"));
        Assert.Equal(new CliResult(0, paths.Replace('\n', '\0'), ""), RunInCwd(repo.Root, "--files-only", "-0"));
        Assert.Equal(new CliResult(0, paths.Replace('\n', '\0'), ""), RunInCwd(repo.Root, "--files-only", "--existing", "-0"));
        string src = Path.Combine(repo.Root, "src");
        Assert.Equal(new CliResult(0, "../a.cs\0", ""), RunInCwd(src, "--files-only", "--zero", "--", "a.cs"));
        Assert.Equal(new CliResult(0, "", ""), RunInCwd(repo.Root, "--files-only", "--range", "HEAD..HEAD"));
        Assert.Equal(new CliResult(0, "", ""), RunInCwd(repo.Root, "--files-only", "--range", "HEAD~3..HEAD", "--limit", "1", "--extensions", "txt"));
        Assert.Equal(new CliResult(0, "src/中文 文件.txt\n", ""), RunInCwd(repo.Root, "--files-only", "--range", "HEAD~3..HEAD", "--extensions", "txt"));
    }

    [Fact]
    public void Existing_SkipsDeletedAndReplacedFilesAndKeepsRecreatedFiles()
    {
        using var repo = new TempRepo();
        repo.Commit("old", "original", "最早");
        repo.Commit("deleted", "gone", "待删除");
        repo.Commit("dir", "file", "将改为目录");
        repo.Git("mv", "old", "new");
        repo.Git("rm", "deleted");
        repo.Git("commit", "-m", "改名及删除");
        File.Delete(Path.Combine(repo.Root, "dir"));
        Directory.CreateDirectory(Path.Combine(repo.Root, "dir"));
        repo.Write("untracked", "ignored");
        var history = RunInCwd(repo.Root, "--files-only");
        Assert.Equal(0, history.Exit);
        Assert.Contains("old\n", history.StdOut);
        Assert.Contains("deleted\n", history.StdOut);
        Assert.Contains("new\n", history.StdOut);
        Assert.DoesNotContain("untracked", history.StdOut);
        Assert.Equal(new CliResult(0, "new\0", ""), RunInCwd(repo.Root, "--files-only", "--existing", "-0"));
        repo.Write("deleted", "重建");
        Assert.Equal(new CliResult(0, "deleted\nnew\n", ""), RunInCwd(repo.Root, "--files-only", "--existing"));
    }

    [Fact]
    public void FilesOnly_RunsOneLog()
    {
        using var repo = new TempRepo();
        repo.Commit("old", "old", "最早");
        repo.Commit("new", "new", "变更");
        string trace = Path.Combine(repo.Root, "trace.jsonl");
        string? previous = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace);
            Assert.Equal(new CliResult(0, "new\0", ""), RunInCwd(repo.Root, "--files-only", "--existing", "-0", "--range", "HEAD~1..HEAD"));
            Assert.Equal(1, CountLogStarts(trace));
        }
        finally { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", previous); }
    }

    [Theory]
    [InlineData("--zero")]
    [InlineData("-0")]
    [InlineData("--existing")]
    [InlineData("--files-only", "-q")]
    [InlineData("--files-only", "-v")]
    [InlineData("--files-only", "--heatmap")]
    [InlineData("--files-only", "--group", "directory")]
    [InlineData("--files-only", "--man")]
    [InlineData("--existing", "--completion", "pwsh")]
    public void FileList_ConflictsReturnUsageBeforeRepo(params string[] args)
    {
        CliResult result = Run([.. args, "missing-should-not-be-checked"]);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.StdOut);
    }

    [Fact]
    public void FileList_JsonConflictReturnsEnvelope()
    {
        CliResult result = Run("--files-only", "--json", "missing-should-not-be-checked");
        Assert.Equal(2, result.Exit);
        Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    [InlineData(null)]
    public void FileList_OptionsPresentInOfflineArtifacts(string? shell)
    {
        string text = (shell is null ? Run("--man") : Run("--completion", shell)).StdOut.Replace("\\-", "-");
        foreach (string option in new[] { "--files-only", "--net", "--staged", "--unstaged", "--untracked", "--existing", "-0", "--zero" })
            Assert.Contains(option, text);
    }
}

public class IncrementalTests
{
    [Fact]
    public void SplitUtf8HeaderQuotedPathAndEofAreLossless()
    {
        const string log = "abc\0用户😀\0e\0时间\0主题\r\n\"a\\n😀\"\n中文 空格";
        byte[] data = Encoding.UTF8.GetBytes(log);
        for (int size = 1; size < data.Length; size++)
        {
            var parser = new GitLogParser.Incremental();
            var output = new GitOutput(parser);
            for (int i = 0; i < data.Length; i += size)
                output.Append(data.AsSpan(i, Math.Min(data.Length - i, size)), false);
            output.Append([], true);
            Assert.False(output.InvalidEncoding);
            Assert.Null(output.ParseError);
            ParsedCommit commit = Assert.Single(parser.Complete());
            Assert.Equal("用户😀", commit.AuthorName);
            Assert.Equal("主题", commit.Subject);
            Assert.Equal(["a\n😀", "中文 空格"], commit.Files);
        }
    }

    [Fact]
    public void DiagnosticTruncationNeverHidesBrokenUtf8()
    {
        var output = new GitOutput();
        byte[] block = new byte[8192];
        for (int i = 0; i < 12; i++) output.Append(block, false);
        Assert.True(output.Truncated);
        Assert.EndsWith("…（已截断）", output.Text);
        Assert.False(output.InvalidEncoding);
        output.Append([0xf0, 0x90], false);
        output.Append([], true);
        Assert.True(output.InvalidEncoding);
    }

    [Fact]
    public void ProtocolRejectsExcessiveLineAndTooManyCommits()
    {
        var parser = new GitLogParser.Incremental(maxLine: 4);
        parser.Append("1234");
        Assert.Equal("git_failed", Assert.Throws<GitrecentException>(() => parser.Append("5")).Code);
        var wrongCount = new GitLogParser.Incremental(1);
        wrongCount.Append("s\0a\0e\0d\0t\n");
        Assert.Equal("git_failed", Assert.Throws<GitrecentException>(() => wrongCount.Append("b\0a\0e\0d\0t\n")).Code);
    }
}
