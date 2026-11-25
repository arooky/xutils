using System.CommandLine;
using System.Text.Json;
namespace Gitrecent.Tests;

public partial class CliTests
{
    [Theory]
    [InlineData("bash", "complete -o filenames")]
    [InlineData("zsh", "compdef _gitrecent gitrecent")]
    [InlineData("pwsh", "Register-ArgumentCompleter -Native")]
    public void Completion_Example_IsOfflineAndRecognized(string shell, string expected)
    {
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        CliResult result = RunInCwd(Path.GetTempPath(), "--completion", shell);
        Assert.Equal(0, result.Exit);
        Assert.Contains(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    public static TheoryData<string[]> InvalidDocs => new()
    {
        new[] { "--completion", "fish" }, new[] { "--completion" }, new[] { "--man=false" },
        new[] { "--man", "--man" }, new[] { "--completion", "bash", "--completion", "bash" },
        new[] { "--man", "--completion", "bash" }, new[] { "--json", "--man" },
        new[] { "--days", "7", "--man" }, new[] { "--limit", "10", "--completion", "zsh" },
        new[] { "--man", "missing-repo" }, new[] { "--man", "--", "README.md" },
    };

    [Theory, MemberData(nameof(InvalidDocs))]
    public void Docs_RejectBusinessCombinationsAndInvalidValues(string[] args)
    {
        CliResult result = Run(args);
        Assert.Equal(2, result.Exit);
        if (args.Contains("--json"))
        {
            Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
            Assert.Empty(result.StdErr);
        }
        else { Assert.Empty(result.StdOut); Assert.Contains("gitrecent --help", result.StdErr); }
    }

    [Theory]
    [InlineData("completion")]
    [InlineData("man")]
    public void PlainArtifactNames_AreStillRepoPaths(string name)
    {
        using var repo = new TempRepo();
        Directory.CreateDirectory(Path.Combine(repo.Root, name));
        repo.Commit("README.md", "synthetic", "记录");
        CliResult result = RunInCwd(repo.Root, name, "--json");
        Assert.Equal(0, result.Exit);
        Assert.Equal(1, Envelope(result.StdOut).GetProperty("result").GetProperty("commit_count").GetInt32());
    }

    [Fact]
    public void Separator_ManTokenRemainsPathspec()
    {
        using var repo = new TempRepo();
        repo.Commit("--man", "synthetic", "仅筛选此文件");
        CliResult result = Run("--json", repo.Root, "--", "--man");
        Assert.Equal(0, result.Exit);
        JsonElement value = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal("--man", value.GetProperty("paths")[0].GetString());
        Assert.Equal(1, value.GetProperty("commit_count").GetInt32());
    }
    [Theory]
    [InlineData("gitrecent")]
    [InlineData("gitrecent.exe")]
    [InlineData(null)]
    public void RootIdentifierLikeRepo_SelectsDifferentRepository(string? name)
    {
        name ??= Gitrecent.RootCommand.Build([], out _, out _).Name;
        using var outer = new TempRepo();
        using var inner = new TempRepo();
        outer.Commit("outer.txt", "outer", "外层提交");
        inner.Commit("中文 文件.txt", "inner", "内层提交");
        string child = Path.Combine(outer.Root, name);
        outer.Git("clone", "--", inner.Root, child);
        foreach (string path in new[] { name, "./" + name })
        {
            CliResult result = RunInCwd(outer.Root, path, "--json", "--", "中文 文件.txt");
            Assert.Equal(0, result.Exit);
            JsonElement value = Envelope(result.StdOut).GetProperty("result");
            Assert.Equal(inner.ReadHeadSha(), value.GetProperty("head").GetString());
            Assert.Equal("内层提交", value.GetProperty("commits")[0].GetProperty("subject").GetString());
            Assert.Equal("中文 文件.txt", value.GetProperty("files")[0].GetProperty("path").GetString());
            Assert.Empty(result.StdErr);
        }
        CliResult human = RunInCwd(outer.Root, name);
        Assert.Contains("内层提交", human.StdOut);
        Assert.DoesNotContain("外层提交", human.StdOut);
    }

    [Fact]
    public void ResponseFiles_KeepOfficialGrammarAndCwdRelativeNesting()
    {
        using var repo = new TempRepo();
        repo.Commit("中文 文件.txt", "内容", "响应文件提交");
        repo.Write("nested/outer.rsp", "\uFEFF# 整行注释\n--author \"Tester\"\n@inner.rsp\n");
        repo.Write("inner.rsp", "--json\n\".\"\n--\n\"中文 文件.txt\"\n");
        CliResult result = RunInCwd(repo.Root, "@nested/outer.rsp");
        Assert.Equal(0, result.Exit);
        JsonElement value = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(repo.ReadHeadSha(), value.GetProperty("head").GetString());
        Assert.Equal("中文 文件.txt", value.GetProperty("paths")[0].GetString());
        Assert.Equal(1, value.GetProperty("commit_count").GetInt32());
        Assert.Empty(result.StdErr);
        repo.Write("after-separator.rsp", "@inner.rsp\n--author Tester\n");
        CliResult afterSeparator = RunInCwd(repo.Root, "@after-separator.rsp");
        Assert.Equal(2, afterSeparator.Exit);
        Assert.Equal("usage", Envelope(afterSeparator.StdOut).GetProperty("error").GetProperty("code").GetString());

        repo.Commit("@absent.rsp", "literal", "字面路径");
        result = RunInCwd(repo.Root, "--json", "--", "@absent.rsp");
        Assert.Equal(0, result.Exit);
        Assert.Equal("字面路径", Envelope(result.StdOut).GetProperty("result").GetProperty("commits")[0].GetProperty("subject").GetString());
    }

    [Theory]
    [InlineData("self.rsp", "@self.rsp", null)]
    [InlineData("a.rsp", "@b.rsp", "@a.rsp")]
    [InlineData("missing.rsp", null, null)]
    [InlineData("directory", null, null)]
    public void ResponseFiles_InvalidOrCyclicReturnUsage(string name, string? content, string? other)
    {
        using var repo = new TempRepo();
        if (content is not null) repo.Write(name, content);
        if (other is not null) repo.Write("b.rsp", other);
        if (name == "directory") Directory.CreateDirectory(Path.Combine(repo.Root, name));
        CliResult result = RunInCwd(repo.Root, "--json", "@" + name);
        Assert.Equal(2, result.Exit);
        Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(result.StdErr);
        if (content is not null) Assert.Contains("循环", result.StdOut);
        Assert.DoesNotContain("Stack", result.StdOut);
    }

    [Fact]
    public void ResponseFiles_DeepExpansionAndRepeatedReferencesAreIterativeAndCached()
    {
        using var repo = new TempRepo();
        for (int i = 0; i < 1500; i++) repo.Write($"deep{i}.rsp", i == 1499 ? "--limit 1" : "@\"" + Path.Combine(repo.Root, $"deep{i + 1}.rsp") + "\"");
        repo.Commit("file.txt", "内容", "深层提交");
        CliResult result = RunInCwd(repo.Root, "--json", "@deep0.rsp");
        Assert.Equal(0, result.Exit);
        Assert.Equal(1, Envelope(result.StdOut).GetProperty("result").GetProperty("commit_count").GetInt32());
        var root = Gitrecent.RootCommand.Build([], out _, out _);
        var responses = new Gitrecent.ResponseFileCache();
        var parsed = root.Parse([root.Name, "@" + Path.Combine(repo.Root, "deep0.rsp"), "@" + Path.Combine(repo.Root, "deep0.rsp")], responses.Configuration);
        Assert.Equal(1500, responses.FileReadCount);
        Assert.DoesNotContain(parsed.Errors, error => error.Message.Contains("循环", StringComparison.Ordinal));
    }

    [WindowsDeviceTheory]
    [InlineData("NUL")]
    [InlineData("NUL.txt")]
    [InlineData("subdir/CON")]
    [InlineData(@"\\.\NUL")]
    [InlineData("LPT¹.log")]
    public void WindowsDeviceRepo_IsInvalidInput(string path)
    {
        CliResult result = Run("--json", path);
        Assert.Equal(3, result.Exit);
        Assert.Equal("invalid_path", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(result.StdErr);
    }

}

internal sealed class WindowsDeviceTheoryAttribute : TheoryAttribute
{
    public WindowsDeviceTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "仅Windows存在Win32保留设备路径";
    }
}
