using System.Text;

namespace Gitrecent.Tests;

public partial class CliTests
{
    [Fact]
    public void NetFiles_CompareEndpointsAndPreserveExistingPathRules()
    {
        using var repo = new TempRepo();
        repo.Commit("src/旧 名.cs", "a", "初始");
        repo.Commit("restore.txt", "a", "待还原");
        repo.Commit("gone.md", "b", "待删除");
        repo.Git("branch", "base");
        repo.Commit("restore.txt", "b", "中间变化");
        repo.Commit("restore.txt", "a", "还原");
        repo.Git("mv", "src/旧 名.cs", "src/新 名.cs");
        repo.Git("rm", "gone.md");
        repo.Git("commit", "-m", "改名和删除");
        repo.Git("branch", "topic");
        repo.Write("restore.txt", "未提交");
        string[] args = ["--files-only", "--net", "--range", "base..topic"];
        const string expected = "gone.md\nsrc/新 名.cs\nsrc/旧 名.cs\n";
        Assert.Equal(new CliResult(0, expected, ""), RunInCwd(repo.Root, args));
        Assert.Equal(new CliResult(0, expected, ""), RunInCwd(repo.Root, "--files-only", "--net", "--range", "topic..base"));
        Assert.Contains("restore.txt\n", RunInCwd(repo.Root, "--files-only", "--range", "base..topic").StdOut);
        Assert.Equal(new CliResult(0, "src/新 名.cs\0", ""), RunInCwd(repo.Root, [.. args, "-0", "--existing", "--extensions", "CS", "--", "src/"]));
        Assert.Equal(new CliResult(0, "", ""), RunInCwd(repo.Root, "--net", "--files-only", "--range", "base..base"));
        Assert.Equal(3, RunInCwd(repo.Root, "--net", "--files-only", "--range", "base..unknown").Exit);
        int oldCap = GitProcess.MaxRangeOutputBytes;
        try
        {
            GitProcess.MaxRangeOutputBytes = 45;
            repo.Commit(new string('a', 80), "新文件", "大记录");
            var failed = RunInCwd(repo.Root, "--net", "--files-only", "--range", "base..HEAD");
            Assert.Equal(3, failed.Exit);
            Assert.Empty(failed.StdOut);
        }
        finally { GitProcess.MaxRangeOutputBytes = oldCap; }
    }

    [Fact]
    public void NetFiles_NewlineIsLosslessOnlyWithZero()
    {
        using var repo = new TempRepo();
        repo.Commit("first", "ok", "初始");
        string blob = repo.GitStdin(Encoding.UTF8.GetBytes("data"), "hash-object", "-w", "--stdin").Trim();
        TryIndex(repo, blob, "a\nb.txt");
        repo.Git("commit", "-m", "加入换行");
        string[] args = ["--net", "--files-only", "--range", "HEAD~1..HEAD"];
        var invalid = RunInCwd(repo.Root, args);
        Assert.Equal(3, invalid.Exit);
        Assert.Empty(invalid.StdOut);
        Assert.Equal(new CliResult(0, "a\nb.txt\0", ""), RunInCwd(repo.Root, [.. args, "-0"]));
    }

    [Theory]
    [InlineData("--net")]
    [InlineData("--net", "--files-only")]
    [InlineData("--net", "--files-only", "--range", "a..b", "--limit", "1")]
    [InlineData("--net", "--files-only", "--range", "a..b", "--first-parent")]
    [InlineData("--net", "--files-only", "--range", "a..b", "--author", "Alice")]
    [InlineData("--net", "--files-only", "--range", "a..b", "--days", "2")]
    [InlineData("--net", "--man")]
    public void NetFiles_UsageBeforeRepo(params string[] args)
        => Assert.Equal(2, Run(args).Exit);
}

public class FileAggregationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void NetFiles_RejectIncompleteAndMalformedNulRecords()
    {
        var parser = new NetPaths(null);
        parser.Append("a\0b");
        Assert.Throws<GitrecentException>(() => parser.Complete());
        foreach (string path in new[] { "\0", "../a\0", "a//b\0", "a/\0", "/a\0" })
            Assert.Throws<GitrecentException>(() => new NetPaths(null).Append(path));
        var valid = new NetPaths(null);
        valid.Append("b\0a");
        valid.Append("\n\0b\0");
        Assert.Equal(["a\n", "b"], valid.Complete().Select(f => f.Path));
    }

    [Fact]
    public void FilesOnly_SameRankedPathsWithLessManagedAllocation()
    {
        var query = new LogQuery(1000, null, null, null, false, [], Extensions: [".cs"]);
        const string record = "abc\0用户\0邮箱\0时间\0主题\nA.cs\nA.cs\nb.md\n";
        string log = string.Concat(Enumerable.Repeat(record, 1000));
        FileItem[] Full() => GitLogParser.ToSummary(".", "", null, query, GitLogParser.Parse(log)).Files;
        FileItem[] Light()
        {
            var parser = new GitLogParser.Incremental(listQuery: query);
            parser.Append(log);
            return parser.CompleteFiles();
        }
        Assert.Equal(Full(), Light());
        long start = GC.GetAllocatedBytesForCurrentThread();
        var baseline = Full();
        long middle = GC.GetAllocatedBytesForCurrentThread();
        var actual = Light();
        long end = GC.GetAllocatedBytesForCurrentThread();
        output.WriteLine($"1000 条合成提交，完整摘要分配 {middle-start} 字节，清单分配 {end-middle} 字节。");
        Assert.Equal(baseline, actual);
        Assert.Equal(new FileItem("A.cs", 1000), Assert.Single(actual));
        Assert.True(end - middle < middle - start);
    }
}
