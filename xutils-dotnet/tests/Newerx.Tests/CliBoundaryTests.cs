using System.Text.Json;
using Newerx;

namespace Newerx.Tests;

public partial class CliTests
{
    [Fact]
    public void FirstPathMatchingParserRootName_RemainsAnInput()
    {
        using var tmp=new TempDir();
        string name=Newerx.RootCommand.Build(out _).Name;
        string first=tmp.Write(name);string second=tmp.Write("other");
        DateTime time=new(2020,1,1,0,0,0,DateTimeKind.Utc);SetUtc(first,time);SetUtc(second,time);
        Assert.Equal(1,RunInCwd(tmp.Root,name,"other").Exit);
        Assert.Equal(1,Run(first,second).Exit);
        string response=tmp.Write("same-root.rsp",$"\"{name}\" other\n");
        Assert.Equal(1,RunInCwd(tmp.Root,"@"+response).Exit);
    }

    [Fact]
    public void EmbeddedNul_CannotTruncateToAnotherExistingPath()
    {
        using var tmp = new TempDir();
        string file = tmp.Write("existing");
        CliResult result = Run("--json", file + "\0suffix", file);
        Assert.Equal(3, result.Exit);
        Assert.Equal("invalid_path", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(result.StdOut).GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData("--json=wat")]
    [InlineData("--verbose=wat")]
    [InlineData("-v=wat")]
    [InlineData("-vq=wat")]
    [InlineData("-vv=wat")]
    [InlineData("-qwat")]
    [InlineData("-vwat")]
    public void AttachedOptionText_NeverBecomesAPath(string option)
    {
        using var tmp = new TempDir();
        tmp.Write("wat"); tmp.Write("right.txt");
        CliResult result = RunInCwd(tmp.Root, option, "right.txt");
        Assert.Equal(2, result.Exit);
        Assert.DoesNotContain("first_mtime", result.StdOut);
    }

    [Theory]
    [InlineData("--tolerance", "-1s")]
    [InlineData("--tolerance=-1s", null)]
    public void NegativeDuration_RemainsInputInvalid(string option, string? value)
    {
        string[] options = value is null ? [option] : [option, value];
        CliResult result = Run(["--json", .. options, "missing-first", "missing-second"]);
        Assert.Equal(3, result.Exit);
        Assert.Equal("invalid_duration", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("-qfalse")]
    [InlineData("-vqfalse")]
    [InlineData("-vq=false")]
    [InlineData("-vv")]
    public void ExistingValidBooleanAndShortBundles_StillCompare(string option)
    {
        using var tmp = new TempDir();
        string path = tmp.Write("same");
        Assert.Equal(1, Run(option, path, path).Exit);
    }

    [Fact]
    public void LiteralSeparator_PreservesOptionLookingPathsAndDuplicateText()
    {
        using var tmp = new TempDir();
        tmp.Write("--json=wat"); tmp.Write("--man");
        CliResult result = RunInCwd(tmp.Root, "--json", "--", "--json=wat", "--man");
        Assert.True(result.Exit is 0 or 1);
        JsonElement value = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal("--json=wat", value.GetProperty("first").GetString());
        Assert.Equal("--man", value.GetProperty("second").GetString());
        Assert.Equal(1, RunInCwd(tmp.Root, "--", "--man", "--man").Exit);
    }

    [Fact]
    public void ResponseFile_UsesMatureGrammarOnce_WithNestedOptionBoundary()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first"); string second = tmp.Write("second");
        string response = tmp.Write("args.rsp", $"--json\n--tolerance -1s\n\"{first}\"\n\"{second}\"\n");
        var root = Newerx.RootCommand.Build(out _);
        var cache = new ResponseFileCache();
        string[] original = ["@" + response];
        var parsed = root.Parse(original, cache.Configuration);
        Assert.Empty(ParserInputPolicy.Errors(root, parsed, original, cache));
        Assert.Equal(1, cache.FileReadCount);
        Assert.Equal(3, Run(original).Exit);

        File.WriteAllText(response, "--json=wat right\n");
        CliResult bad = Run(original);
        Assert.Equal(2, bad.Exit);
        Assert.DoesNotContain("first_mtime", bad.StdOut);

        string nested = tmp.Write("nested.rsp", "@" + response + "\n");
        Assert.Equal(2, Run("@" + nested).Exit);
    }

    [Fact]
    public void ResponseCycles_AreUsageErrors_AndSharedNestedFileIsReadOnce()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.rsp", "@" + Path.Combine(tmp.Root,"b.rsp") + "\n");
        string b = tmp.Write("b.rsp", "@" + a + "\n");
        CliResult cycle = Run("@" + a);
        Assert.Equal(2, cycle.Exit);
        Assert.Contains("循环引用", cycle.StdErr);

        File.WriteAllText(b,"# 原语法整行注释\n--no-color\n");
        File.WriteAllText(a,"@" + b + "\n@" + b + "\n");
        var root = Newerx.RootCommand.Build(out _);
        var cache = new ResponseFileCache();
        var parsed = root.Parse(["@"+a], cache.Configuration);
        Assert.Empty(ParserInputPolicy.Errors(root,parsed,["@"+a],cache));
        Assert.Equal(2,cache.FileReadCount);
    }

    [Fact]
    public void ResponseQuotedPathsAndUtf16Bom_KeepExistingGrammar()
    {
        using var tmp = new TempDir();
        string file=tmp.Write("空格 中文.txt");
        string response=tmp.Write("quoted.rsp", "");
        File.WriteAllText(response,$"# 整行注释\n--json\n\"{file}\" \"{file}\"\n",System.Text.Encoding.Unicode);
        CliResult result=Run("@"+response);
        Assert.Equal(1,result.Exit);
        Assert.Equal(file,Envelope(result.StdOut).GetProperty("result").GetProperty("first").GetString());
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    public void CompletionExample_EmitsStandaloneArtifact(string shell)
    {
        CliResult result = Run("--completion", shell);
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.Contains("newerx", result.StdOut);
        Assert.DoesNotContain("读取标准输入", result.StdOut);
    }

    [Fact]
    public void ManExample_AndOrdinaryArtifactNames_AreDistinct()
    {
        Assert.Equal(0, Run("--man").Exit);
        using var tmp = new TempDir(); tmp.Write("man"); tmp.Write("completion"); tmp.Write("-");
        Assert.True(RunInCwd(tmp.Root, "man", "completion").Exit is 0 or 1);
        Assert.Equal(1, RunInCwd(tmp.Root, "-", "-").Exit);
        Assert.Equal(2, Run("--man", "--json").Exit);
        Assert.Equal(2, Run("--man=false").Exit);
        Assert.Equal(2, Run("--completion", "bash", "first", "second").Exit);
        Assert.Equal(2, Run("--man", "--tolerance", "1s").Exit);
    }

    [RequiresCapability("symlink")]
    public void Recursive_RootRenamedAfterEnumeration_DoesNotFollowReplacement()
    {
        using var tmp = new TempDir();
        string root = Path.Combine(tmp.Root, "root"), moved = root + "-moved", outside = Path.Combine(tmp.Root, "outside");
        Directory.CreateDirectory(root); Directory.CreateDirectory(outside);
        string inside = Path.Combine(root, "item"); File.WriteAllText(inside, "synthetic");
        string leaked = Path.Combine(outside, "item"); File.WriteAllText(leaked, "synthetic");
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(inside, old.AddSeconds(1)); SetUtc(root, old); SetUtc(leaked, old.AddYears(50));
        lock (TreeMtime.ScanGate)
        {
            TreeMtime.BeforeReadEntry = _ =>
            {
                TreeMtime.BeforeReadEntry = null;
                Directory.Move(root, moved);
                Directory.CreateSymbolicLink(root, outside);
            };
            try
            {
                EffectiveMtime result = TreeMtime.ReadEffective(root);
                Assert.Equal(old.AddSeconds(1), result.MtimeUtc);
                Assert.Equal(inside, result.EvidencePath);
            }
            finally { TreeMtime.BeforeReadEntry = null; }
        }
    }
}
