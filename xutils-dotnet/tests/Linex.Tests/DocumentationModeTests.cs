using Linex;
using System.Text.Json;
namespace Linex.Tests;
public partial class CliTests
{
    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    public void FlatCompletion_MatchesCompatibleLegacyCommand(string shell)
    {
        CliResult old = Run("completion", shell);
        CliResult current = Run("--completion", shell);
        Assert.Equal(0, current.Exit);
        Assert.Equal(old.StdOut, current.StdOut);
        Assert.Empty(current.StdErr);
    }
    [Fact]
    public void FlatManual_MatchesCompatibleLegacyCommand()
    {
        CliResult current = Run("--man");
        Assert.Equal(0, current.Exit);
        Assert.Equal(Run("man").StdOut, current.StdOut);
        Assert.Empty(current.StdErr);
    }
    public static TheoryData<string[]> InvalidFlatDocs => new()
    {
        new[]{"--man=false"},new[]{"--man","--man"},new[]{"--completion","fish"},
        new[]{"--completion"},new[]{"--completion","bash","--man"},new[]{"--json","--man"},
        new[]{"--text-metrics","--man"},new[]{"--man","input.txt"},new[]{"--man","--","input.txt"},
        new[]{"--completion","bash","--completion","bash"},new[]{"--man","man"},
    };
    [Theory, MemberData(nameof(InvalidFlatDocs))]
    public void FlatDocs_RejectMixingWithoutScanningOrReadingInput(string[] args)
    {
        CliResult result = Run(args);
        Assert.Equal(2,result.Exit);Assert.Empty(result.StdOut);Assert.NotEmpty(result.StdErr);
    }
    [Fact]
    public void PhysicalSeparator_PreservesRepeatedTokensAndDashPaths()
    {
        using var dir = new TempDir();
        dir.Write("--man","一行\n");dir.Write("man","两行\n三行\n");dir.Write("@response.txt","普通文字\n");
        CliResult a = RunInCwd(dir.Root,"--json","--extensions","man","--","--man","man","@response.txt");
        Assert.Equal(0,a.Exit);
        Assert.Contains("\"lines\":4",a.StdOut);Assert.Contains("@response.txt",a.StdOut);
        Assert.Equal(2,RunInCwd(dir.Root,"--json","--unknown","--","--man").Exit);
    }
    [Theory]
    [InlineData("linex", 4)]
    [InlineData("linex.exe", 3)]
    [InlineData("other.txt", 1)]
    public void FirstPath_IsNeverConsumedAsRootName(string first, int lines)
    {
        using var dir = new TempDir();
        dir.Write("linex", "首个\n\n最长标识\n");
        dir.Write("linex.exe", "可执行名\n第二行\n");
        dir.Write("other.txt", "普通\n");
        CliResult result = RunInCwd(dir.Root, first, "other.txt", "--json");
        Assert.Equal(0, result.Exit);
        JsonElement report = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(first == "other.txt" ? 1 : 2, report.GetProperty("files").GetInt32());
        Assert.Equal(lines, report.GetProperty("lines").GetInt32());
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public void SameNameDirectory_AndStdinRemainSeparateInputs()
    {
        using var dir = new TempDir();
        string tree = dir.Write("linex/one.txt", "目录\n\n");
        CliResult result = RunInCwd(dir.Root, "linex", "--json");
        Assert.Equal(0, result.Exit);
        Assert.Equal(2, Envelope(result.StdOut).GetProperty("result").GetProperty("lines").GetInt32());
        CliResult stdin = RunWithStdin("标准输入\n", tree, "-", "--json");
        Assert.Equal(0, stdin.Exit);
        Assert.Equal(2, Envelope(stdin.StdOut).GetProperty("result").GetProperty("files").GetInt32());
        Assert.Equal(3, Envelope(stdin.StdOut).GetProperty("result").GetProperty("lines").GetInt32());
    }

    [Fact]
    public void SameNamePath_DoesNotBypassDocumentationGate()
    {
        using var dir = new TempDir();
        dir.WriteBytes("linex", new byte[] { 255 });
        Assert.Equal(0, RunInCwd(dir.Root, "linex", "--help").Exit);
        CliResult result = RunInCwd(dir.Root, "linex", "--man");
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.StdOut);
        Assert.Contains("单独使用", result.StdErr);
        Assert.Equal(0, RunInCwd(dir.Root, "man").Exit);
        Assert.Equal(0, RunInCwd(dir.Root, "completion", "bash").Exit);
    }

    [Fact]
    public void ResponseFiles_KeepBomQuotesCommentsAndCwdRelativeNesting()
    {
        using var dir = new TempDir();
        dir.Write("中文 空格😀.txt", "内容\n");
        dir.Write("other.txt", "第二个\n\n");
        dir.WriteBytes("nested.rsp", new byte[] { 239, 187, 191 }.Concat(System.Text.Encoding.UTF8.GetBytes("\"中文 空格😀.txt\"\n")).ToArray());
        dir.Write("sub/outer.rsp", " # 整行注释\n--json\n@nested.rsp\nother.txt\n");
        CliResult result = RunInCwd(dir.Root, "@sub/outer.rsp");
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.StdErr);
        JsonElement report = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(2, report.GetProperty("files").GetInt32());
        Assert.Equal(3, report.GetProperty("lines").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResponseFileCycles_AreUsageErrors(bool nested)
    {
        using var dir = new TempDir();
        dir.Write("a.rsp", nested ? "@b.rsp\n" : "@a.rsp\n");
        dir.Write("b.rsp", "@a.rsp\n");
        CliResult result = RunInCwd(dir.Root, "@a.rsp", "--json");
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.Contains("循环引用", result.StdOut);
        Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        dir.Write("a.rsp", "--json\ntext.txt\n");
        dir.Write("text.txt", "恢复\n");
        Assert.Equal(0, RunInCwd(dir.Root, "@a.rsp").Exit);
    }

    [Fact]
    public void ResponseFileRepeatedReferences_ReadEachFileOncePerParse()
    {
        using var dir = new TempDir();
        string inner = dir.Write("inner.rsp", "--json\n");
        string outer = dir.Write("outer.rsp", "@\"" + inner + "\"\n@\"" + inner + "\"\n");
        var cache = new ResponseFileCache();
        var root = new System.CommandLine.RootCommand();
        root.Options.Add(new System.CommandLine.Option<bool>("--json"));
        Assert.Empty(root.Parse(new[] { root.Name, "@" + outer, "@" + outer }, cache.Configuration).Errors);
        Assert.Equal(2, cache.FileReadCount);
    }

    [Fact]
    public void HumanPartialFailure_KeepsResultsAndIdentifiesSkippedFile()
    {
        using var dir = new TempDir();
        dir.Write("正常中文.txt","一行\n");dir.WriteBytes("坏编码中文.txt",new byte[]{255});
        CliResult human = Run("--text-metrics",dir.Root);
        Assert.Equal(1,human.Exit);Assert.Contains("lines      1",human.StdOut);
        Assert.Contains("坏编码中文.txt",human.StdErr);Assert.Contains("部分文件未统计",human.StdErr);
        CliResult json = Run("--json","--text-metrics",dir.Root);
        Assert.Equal(1,json.Exit);Assert.Empty(json.StdErr);Assert.Equal(1,Envelope(json.StdOut).GetProperty("result").GetProperty("files").GetInt32());
    }
    [Theory]
    [InlineData("--longer-than","非负整数")]
    [InlineData("-e","扩展名列表")]
    [InlineData("--completion","shell名称")]
    public void MissingValue_HasConcreteRecovery(string option,string recovery)
    {
        CliResult result=Run(option);Assert.Equal(2,result.Exit);Assert.Empty(result.StdOut);Assert.Contains(recovery,result.StdErr);
    }

}
