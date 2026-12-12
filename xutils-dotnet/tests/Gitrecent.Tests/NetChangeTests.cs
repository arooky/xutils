using System.Text;
using System.Text.Json;

namespace Gitrecent.Tests;

public partial class CliTests
{
    [Fact]
    public void NetChanges_RealTreesTypesAndRenameFiltering()
    {
        using var repo = new TempRepo();
        repo.Commit("原 名.txt", "rename only", "旧名");
        repo.Commit("delete", "deleted", "删除前");
        repo.Commit("edit", "one", "修改前");
        repo.Commit("type", "regular", "普通文件");
        repo.Commit("restored", "before", "还原前");
        repo.Git("branch", "base");
        repo.Commit("restored", "after", "过渡版本");
        repo.Commit("restored", "before", "已还原");
        repo.Commit("add", "added", "新增");
        repo.Commit("edit", "two", "修改");
        repo.Git("mv", "原 名.txt", "new name.cs");
        repo.Git("rm", "delete");
        string blob = repo.GitStdin(Encoding.UTF8.GetBytes("add"), "hash-object", "-w", "--stdin").Trim();
        repo.Git("update-index", "--add", "--cacheinfo", $"120000,{blob},type");
        repo.Git("commit", "-m", "类型、删除与改名");
        repo.Git("branch", "topic");
        repo.Write("restored", "工作树变化");
        string[] args = ["--net", "--range", "base..topic"];
        CliResult details = RunInCwd(repo.Root, [.. args, "--renames", "--json"]);
        Assert.Equal(0, details.Exit);
        Assert.Empty(details.StdErr);
        using var doc = JsonDocument.Parse(details.StdOut);
        var result = doc.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("renames").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("status").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("extensions").ValueKind);
        Assert.Equal(5, result.GetProperty("change_count").GetInt32());
        Assert.Equal(repo.GitCapture("rev-parse", "base").Trim(), result.GetProperty("range").GetProperty("from_sha").GetString());
        Assert.Equal(repo.GitCapture("rev-parse", "topic").Trim(), result.GetProperty("range").GetProperty("to_sha").GetString());
        var changes = result.GetProperty("changes").EnumerateArray().ToArray();
        Assert.Equal(["A:add", "D:delete", "M:edit", "R:new name.cs", "T:type"],
            changes.Select(c => c.GetProperty("status").GetString() + ":" + c.GetProperty("path").GetString()));
        Assert.Equal("原 名.txt", changes[3].GetProperty("old_path").GetString());
        Assert.Equal(100, changes[3].GetProperty("similarity").GetInt32());
        Assert.All(changes.Where(c => c.GetProperty("status").GetString() != "R"), c =>
        {
            Assert.Equal(JsonValueKind.Null, c.GetProperty("old_path").ValueKind);
            Assert.Equal(JsonValueKind.Null, c.GetProperty("similarity").ValueKind);
        });

        using var filtered = JsonDocument.Parse(RunInCwd(repo.Root, [.. args, "--renames", "--status", "AMR", "--json"]).StdOut);
        Assert.Equal(3, filtered.RootElement.GetProperty("result").GetProperty("change_count").GetInt32());
        Assert.Equal("AMR", filtered.RootElement.GetProperty("result").GetProperty("status").GetString());
        CliResult List(params string[] extra) => RunInCwd(repo.Root, [.. args, "--renames", "--status", "R", "--files-only", "-0", .. extra]);
        Assert.Equal(new CliResult(0, "new name.cs\0", ""), List());
        Assert.Equal(new CliResult(0, "new name.cs\0", ""), List("--existing", "--extensions", "CS"));
        Assert.Equal(new CliResult(0, "", ""), List("--extensions", "txt"));
        Assert.Equal(new CliResult(0, "add\0new name.cs\0", ""), RunInCwd(repo.Root, [.. args, "--status", "A", "--files-only", "-0"]));
        Assert.Equal(new CliResult(0, "A\t\"new name.cs\"\n", ""), RunInCwd(repo.Root, [.. args, "--renames", "-q", "--", "new name.cs"]));
        Assert.Equal(new CliResult(0, "R100%\t\"new name.cs\"\t\"原 名.txt\"\n", ""),
            RunInCwd(repo.Root, "--net", "--range", "topic..base", "--renames", "--status", "R", "-q"));
        Assert.Equal(new CliResult(0, "净变化 0 项\n", ""), RunInCwd(repo.Root, "--net", "--range", "base..base"));
        Assert.StartsWith("净变化 5 项\n" + repo.GitCapture("rev-parse", "base").Trim() + " → ",
            RunInCwd(repo.Root, [.. args, "--renames", "-v"]).StdOut);
    }

    [Theory]
    [InlineData(2, "usage", "--status", "M")]
    [InlineData(2, "usage", "--renames")]
    [InlineData(2, "usage", "--net", "--range", "a..b", "--status", "R")]
    [InlineData(2, "usage", "--net", "--range", "a..b", "--heatmap")]
    [InlineData(2, "usage", "--net", "--range", "a..b", "--group", "directory")]
    [InlineData(2, "usage", "--net", "--range", "a..b", "-0")]
    [InlineData(3, "invalid_status", "--net", "--range", "a..b", "--status", "A,M")]
    [InlineData(3, "invalid_status", "--net", "--range", "a..b", "--status", "AA")]
    [InlineData(3, "invalid_status", "--net", "--range", "a..b", "--status", "d")]
    [InlineData(3, "invalid_status", "--net", "--range", "a..b", "--status", "X")]
    public void NetChanges_InvalidArgumentsBeforeGit(int exit, string error, params string[] args)
    {
        var run = Run(["--json", .. args]);
        Assert.Equal(exit, run.Exit);
        using var doc = JsonDocument.Parse(run.StdOut);
        Assert.Equal(error, doc.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void NetChanges_NewlineAndTabInNames()
    {
        using var repo = new TempRepo();
        repo.Commit("f", "initial", "初始");
        string blob = repo.GitStdin(Encoding.UTF8.GetBytes("data"), "hash-object", "-w", "--stdin").Trim();
        TryIndex(repo, blob, "a\tb\nc");
        repo.Git("commit", "-m", "特殊路径");
        string[] args = ["--net", "--range", "HEAD~1..HEAD", "--status", "A"];
        Assert.Equal(new CliResult(0, "a\tb\nc\0", ""), RunInCwd(repo.Root, [.. args, "--files-only", "-0"]));
        Assert.Equal(3, RunInCwd(repo.Root, [.. args, "--files-only"]).Exit);
        Assert.Equal(new CliResult(0, "A\t\"a\\tb\\nc\"\n", ""), RunInCwd(repo.Root, [.. args, "-q"]));
    }
}

public class NetChangesTests
{
    [Fact]
    public void EverySplitAndFilterPreservesRenameScore()
    {
        const string data = "T\0t\0R075\0old\0new.cs\0M\0x.cs\0";
        for (int i = 0; i <= data.Length; ++i)
        {
            var parser = new NetChanges(true, "R", [".cs"]);
            parser.Append(data.AsSpan(0, i));
            parser.Append(data.AsSpan(i));
            Assert.Equal(new NetChange("R", "new.cs", "old", 75), Assert.Single(parser.Complete()));
        }
    }

    [Theory]
    [InlineData("A")]
    [InlineData("T\0")]
    [InlineData("M\0../x\0")]
    [InlineData("D\0\0")]
    [InlineData("C100\0old\0new\0")]
    [InlineData("R101\0old\0new\0")]
    [InlineData("R1\0old\0new\0")]
    [InlineData("R+90\0old\0new\0")]
    [InlineData("R100\0old\0")]
    [InlineData("R100\0old\0new")]
    [InlineData("R100\0old\0old\0")]
    public void BadRecordsRejectedBeforeFiltering(string data)
    {
        var parser = new NetChanges(true, "A", [".md"]);
        var failure = Assert.Throws<GitrecentException>(() =>
        {
            parser.Append(data);
            return parser.Complete();
        });
        Assert.Equal("git_failed", failure.Code);
    }
}
