using System.Text.Json;
namespace Gitwhy.Tests;
public class CliDocumentationTests
{
    [Theory]
    [InlineData("--man")]
    [InlineData("--completion", "bash")]
    [InlineData("--completion", "pwsh")]
    [InlineData("--completion", "zsh")]
    public void Artifacts_DoNotRequirePath(params string[] args)
    {
        var r = CliTests.Run(args); Assert.Equal(0, r.Exit); Assert.NotEmpty(r.StdOut); Assert.Empty(r.StdErr);
    }
    [Theory]
    [InlineData("--man", "file.txt")]
    [InlineData("--man=false")]
    [InlineData("--completion", "bash", "--json")]
    [InlineData("--completion", "fish")]
    [InlineData("--stat=gitwhy")]
    public void InvalidArtifactAndTokenCombinations_AreUsage(params string[] args)
        => Assert.Equal(2, CliTests.Run(args).Exit);
    [Fact]
    public void HistoryNormalization_DoesNotConsumeAnotherOptionsValue()
        => Assert.Equal(new[]{"--revision", "--history", "file.txt"}, CommandRuntime.NormalizeHistoryArgs(["--revision", "--history", "file.txt"]));

    [Theory]
    [InlineData("--stat=gitwhy")]
    [InlineData("-q=gitwhy")]
    [InlineData("-vq=gitwhy")]
    [InlineData("--verbose=gitwhy")]
    public void AttachedValues_AreParserErrors(string token)
    {
        var result = CliTests.Run("--json", token);
        Assert.Equal(2, result.Exit); Assert.Empty(result.StdOut); Assert.Contains("gitwhy:", result.StdErr);
    }
    [Theory]
    [InlineData("--json --history -- gitwhy", "gitwhy")]
    [InlineData("--json --history 2 -- @literal", "@literal")]
    [InlineData("--json --history -- --man", "--man")]
    [InlineData("--json --stat=false gitwhy", "gitwhy")]
    public void ResponseFiles_PreserveHistoryAndLiteralPaths(string content, string path)
    {
        using var repo = new CliTests.TempRepo(); repo.Commit(path, "one\n", "test");
        repo.Write("query.rsp", content);
        var result = CliTests.RunInCwd(repo.Root, "@query.rsp");
        Assert.Equal(0, result.Exit); Assert.Empty(result.StdErr);
        using var json = JsonDocument.Parse(result.StdOut);
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
    }
    [Fact]
    public void HistoryValue_CanCrossResponseBoundary()
    {
        using var repo = new CliTests.TempRepo(); repo.Commit("gitwhy", "one\n", "test");
        repo.Write("value.rsp", "2 gitwhy --json");
        var result = CliTests.RunInCwd(repo.Root, "--history", "@value.rsp");
        Assert.Equal(0, result.Exit);
        using var json=JsonDocument.Parse(result.StdOut);
        Assert.Equal(2,json.RootElement.GetProperty("result").GetProperty("history").GetInt32());
    }
}
