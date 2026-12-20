using System.Text;
using System.Text.Json;

namespace Gitrecent.Tests;

public partial class CliTests
{
    [Fact]
    public void BeforeFirstCommit_OnePathInBothSources_NoWrites()
    {
        using var repo = new TempRepo();
        repo.Write("src/中 文.cs", "暂存\n");
        repo.Git("add", "--", "src/中 文.cs");
        repo.Write("src/中 文.cs", "当前内容\n");
        repo.Write(".git/info/exclude", "*.tmp\n");
        repo.Write("ignored.tmp", "忽略");
        repo.Write("-", "保留");
        repo.Write("新 文件.md", "未跟踪");
        string index = Path.Join(repo.Root, ".git", "index");
        var bytes = File.ReadAllBytes(index);
        var stamp = File.GetLastWriteTimeUtc(index);

        Assert.Equal(new CliResult(0, "已暂存 1 项\nA\t\"src/中 文.cs\"\n", ""), RunInCwd(repo.Root, "--staged"));
        var run = RunInCwd(repo.Root, "--unstaged", "--json");
        Assert.Equal(0, run.Exit);
        Assert.Empty(run.StdErr);
        var result = Envelope(run.StdOut).GetProperty("result");
        Assert.Equal("unstaged", result.GetProperty("source").GetString());
        Assert.False(result.TryGetProperty("range", out _));
        Assert.Equal(1, result.GetProperty("change_count").GetInt32());
        Assert.Equal("""[{"status":"M","path":"src/中 文.cs","old_path":null,"similarity":null}]""",
            result.GetProperty("changes").GetRawText());
        Assert.Equal(new CliResult(0, "./-\0新 文件.md\0", ""),
            RunInCwd(repo.Root, "--untracked", "--files-only", "--existing", "-0"));
        Assert.Equal(new CliResult(0, "?\t\"-\"\n", ""), RunInCwd(repo.Root, "--untracked", "-q", "--", "-"));
        Assert.Equal(new CliResult(0, "../src/中 文.cs\0", ""),
            RunInCwd(Path.Join(repo.Root, "src"), "--staged", "--files-only", "--existing", "-0", "--", "src"));
        Assert.Equal(0, Envelope(RunInCwd(repo.Root, "--json").StdOut).GetProperty("result").GetProperty("commit_count").GetInt32());
        Assert.Equal(bytes, File.ReadAllBytes(index));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(index));
        Assert.Equal("暂存\n", repo.GitCapture("show", ":src/中 文.cs"));
        Assert.Equal("当前内容\n", File.ReadAllText(Path.Join(repo.Root, "src/中 文.cs")));
    }

    [Fact]
    public void Staged_RenameAddModifyDelete_ExistingUsesDisk()
    {
        using var repo = new TempRepo();
        repo.Write("old.txt", "改名");
        repo.Write("delete", "删除");
        repo.Write("edit", "修改前");
        repo.Git("add", ".");
        repo.Git("commit", "-m", "初始");
        foreach (string arg in new[] { "--staged", "--unstaged", "--untracked" })
            Assert.Equal(new CliResult(0, "", ""), RunInCwd(repo.Root, arg, "--files-only", "-0"));

        repo.Git("mv", "old.txt", "新 名.cs");
        repo.Git("rm", "delete");
        repo.Write("edit", "修改后");
        repo.Write("add", "新增");
        repo.Git("add", "--", "add", "edit");
        File.Delete(Path.Join(repo.Root, "add"));
        Assert.Equal(new CliResult(0, "A\t\"add\"\nD\t\"delete\"\nM\t\"edit\"\nD\t\"old.txt\"\nA\t\"新 名.cs\"\n", ""),
            RunInCwd(repo.Root, "--staged", "--no-color", "-q"));
        Assert.Equal(new CliResult(0, "R100%\t\"old.txt\"\t\"新 名.cs\"\n", ""),
            RunInCwd(repo.Root, "--staged", "--renames", "--status", "R", "--extensions", "CS", "-q"));
        Assert.Equal(new CliResult(0, "edit\0新 名.cs\0", ""),
            RunInCwd(repo.Root, "--staged", "--renames", "--files-only", "--existing", "-0"));
        Assert.Equal(new CliResult(0, "add\0", ""),
            RunInCwd(repo.Root, "--unstaged", "--status", "D", "--files-only", "-0"));
        Assert.Equal(new CliResult(0, "", ""),
            RunInCwd(repo.Root, "--unstaged", "--files-only", "--existing", "-0"));
    }

    [Fact]
    public void UnmergedIndex_AbortsBeforeFiltersAndOutput()
    {
        using var repo = new TempRepo();
        repo.Commit("file.txt", "原文", "共同起点");
        repo.Git("switch", "-c", "side");
        repo.Commit("file.txt", "分支", "分支修改");
        repo.Git("switch", "master");
        repo.Commit("file.txt", "主线", "主线修改");
        Assert.Throws<InvalidOperationException>(() => repo.Git("merge", "side"));
        Assert.NotEmpty(repo.GitCapture("ls-files", "--unmerged"));
        repo.Write("a.cs", "普通变化");
        repo.Git("add", "a.cs");
        repo.Write("a.cs", "继续修改");
        foreach (string arg in new[] { "--staged", "--unstaged" })
        {
            var failed = RunInCwd(repo.Root, arg, "--extensions", "cs", "--status", "AM", "--files-only", "-0");
            Assert.Equal(1, failed.Exit);
            Assert.Empty(failed.StdOut);
            Assert.Contains("冲突", failed.StdErr);
            var json = RunInCwd(repo.Root, arg, "--json");
            Assert.Equal(1, json.Exit);
            Assert.Equal("git_failed", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
            Assert.Empty(json.StdErr);
            Assert.Equal(new CliResult(0, "a.cs\0", ""), RunInCwd(repo.Root, arg, "--files-only", "-0", "--", "a.cs"));
        }
    }

    [Fact]
    public void BeforeCommit_OrphanAndOverBudget()
    {
        using var repo = new TempRepo();
        repo.Commit("first", "已提交", "初始");
        repo.Git("switch", "--orphan", "other");
        repo.Write("staged", "新增");
        repo.Git("add", "staged");
        repo.Write("staged", "再次修改");
        repo.Write("untracked", "未跟踪");
        Assert.Equal(new CliResult(0, "A\t\"staged\"\n", ""), RunInCwd(repo.Root, "--staged", "-q"));
        int previous = GitProcess.MaxRangeOutputBytes;
        try
        {
            GitProcess.MaxRangeOutputBytes = 6;
            foreach (string arg in new[] { "--staged", "--unstaged", "--untracked" })
            {
                var run = RunInCwd(repo.Root, arg, "--files-only", "-0");
                Assert.Equal(3, run.Exit);
                Assert.Empty(run.StdOut);
                Assert.Contains("64MiB", run.StdErr);
            }
        }
        finally { GitProcess.MaxRangeOutputBytes = previous; }
    }

    [Fact]
    public void Staged_BrokenHeadIsNotAnEmptyTree()
    {
        using var repo = new TempRepo();
        repo.Commit("file", "正文", "初始");
        File.WriteAllText(Path.Join(repo.Root, ".git/refs/heads/master"), "broken\n", Encoding.ASCII);
        var run = RunInCwd(repo.Root, "--staged", "--files-only", "-0");
        Assert.Equal(1, run.Exit);
        Assert.Empty(run.StdOut);
    }

    [Theory]
    [InlineData("--staged", "--unstaged")]
    [InlineData("--staged=false")]
    [InlineData("--untracked", "--untracked")]
    [InlineData("--untracked", "--staged")]
    [InlineData("--unstaged", "--untracked")]
    [InlineData("--unstaged", "--net", "--range", "a..b")]
    [InlineData("--staged", "--range", "a..b")]
    [InlineData("--staged", "--limit", "10")]
    [InlineData("--unstaged", "--first-parent")]
    [InlineData("--untracked", "--heatmap")]
    [InlineData("--untracked", "--group", "directory")]
    [InlineData("--staged", "--since", "yesterday")]
    [InlineData("--unstaged", "--author", "tester")]
    [InlineData("--untracked", "--days", "1")]
    [InlineData("--untracked", "--renames")]
    [InlineData("--untracked", "--status", "A")]
    [InlineData("--staged", "--status", "R")]
    [InlineData("--staged", "--existing")]
    [InlineData("--staged", "--files-only")]
    [InlineData("--unstaged", "--man")]
    public void BeforeCommit_ConflictsBeforeRepositoryLookup(params string[] args)
    {
        var result = Run(["--json", .. args]);
        Assert.Equal(2, result.Exit);
        Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(result.StdErr);
    }
}

public class WorkingProtocolTests
{
    [Theory]
    [InlineData("a\0\0")]
    [InlineData("a\0b")]
    [InlineData("a\0../x\0")]
    [InlineData("a\0/x\0")]
    public void InvalidUntrackedPathEvenWhenFiltered(string data)
    {
        var parser = new NetChanges(false, null, [".md"], untracked: true);
        Assert.Equal("git_failed", Assert.Throws<GitrecentException>(() =>
        {
            parser.Append(data);
            return parser.Complete();
        }).Code);
    }
}
