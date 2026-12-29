using System.Text.Json;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

public class DirectQueryTests
{
    [Theory]
    [InlineData(new[] { "git" }, true)]
    [InlineData(new[] { "--", "path" }, true)]
    [InlineData(new[] { "--env", "path", "git" }, true)]
    [InlineData(new[] { "--env=path", "git" }, true)]
    [InlineData(new[] { "--json", "resolve", "git" }, false)]
    [InlineData(new[] { "--help" }, false)]
    [InlineData(new[] { "path", "--missing" }, false)]
    public void Routing_HonorsFirstNameAndOptionValues(string[] args, bool direct)
        => Assert.Equal(direct, Program.IsDirectQuery(args));

    [Fact]
    public void DefaultAndAll_PrintOnlyPaths_ExplicitResolveKeepsReport()
    {
        using var temp = new TempPath(); string a=temp.Dir("a"), b=temp.Dir("中文 b");
        string first=TempPath.Exe(a,ExeName("git")), second=TempPath.Exe(b,ExeName("git"));
        string path=JoinPath(a,b);
        Assert.Equal(first+"\n",Run(null,path,TestPathExt,"git").StdOut);
        Assert.Equal(first+"\n"+second+"\n",Run(null,path,TestPathExt,"-a","git").StdOut);
        Assert.Equal(first+"\0"+second+"\0",Run(null,path,TestPathExt,"-a","git","-0").StdOut);
        Assert.Contains("Selected:",Run(null,path,TestPathExt,"resolve","git").StdOut);
        Assert.Contains("stat:",Run(null,path,TestPathExt,"git","--stat").StdOut);
        Assert.Equal(first+"\n",Run(null,path,TestPathExt,"git","--stat","-q").StdOut);
        Assert.Contains("PATH",Run(null,path,TestPathExt,"git","-v").StdErr);
        Assert.Equal(Run(null,path,TestPathExt,"resolve","git","--json").StdOut,
            Run(null,path,TestPathExt,"git","--json").StdOut);
    }

    [Fact]
    public void Upgrade_WhyExplainsTheChosenListWithoutChangingTheFirstMatch()
    {
        using var temp = new TempPath();
        string oldBin = temp.Dir("old"), newBin = temp.Dir("new");
        string first = TempPath.Exe(oldBin, ExeName("git"));
        string second = TempPath.Exe(newBin, ExeName("git"));
        string path = JoinPath(oldBin, newBin);
        string snapshot = Path.Combine(temp.Root, "reversed.json");
        File.WriteAllText(snapshot, JsonSerializer.Serialize(new { path = JoinPath(newBin, oldBin), pathext = TestPathExt }));
        CliResult normal = Run(null, path, TestPathExt, "-a", "--why", "git");
        Assert.Equal(0, normal.Exit);
        Assert.Empty(normal.StdErr);
        Assert.Contains($"Selected:\n  {first}\n     why: PATH[01]", normal.StdOut);
        Assert.Contains("shadowed by 1 (later PATH directory)", normal.StdOut);
        Assert.Contains("Get-Command -Name", normal.StdOut);
        Assert.Contains("type -t --", normal.StdOut);
        CliResult reversed = Run(null, path, TestPathExt, "-a", "--why", "--trace", "git", "--env", snapshot);
        Assert.Equal(0, reversed.Exit);
        Assert.Empty(reversed.StdErr);
        Assert.Contains($"Selected:\n  {second}\n     why: PATH[01]", reversed.StdOut);
        Assert.Contains("trace:", reversed.StdOut);
        Assert.Contains("note: env snapshot PATH query", reversed.StdOut);
        Assert.DoesNotContain("this-process PATH", reversed.StdOut);
        Assert.Equal(first + "\n" + second + "\n", Run(null, path, TestPathExt, "-q", "-a", "--why", "--trace", "git").StdOut);
    }

    [Fact]
    public void ReservedNames_AreQueryableAfterTerminator()
    {
        using var temp=new TempPath(); string bin=temp.Dir("bin");
        foreach(string name in new[]{"resolve","path","completion","man","--why"})
        {
            string file=TempPath.Exe(bin,ExeName(name));
            CliResult row=Run(null,bin,TestPathExt,"--",name);
            Assert.Equal(0,row.Exit); Assert.Equal(file+"\n",row.StdOut); Assert.Empty(row.StdErr);
        }
    }

    [Fact]
    public void MultipleNames_ContinueAfterFailuresAndShareJsonlModel()
    {
        using var temp=new TempPath();string bin=temp.Dir("bin");
        string git=TempPath.Exe(bin,ExeName("git"));
        CliResult human=Run(null,bin,TestPathExt,"git","not-found","a/b","git");
        Assert.Equal(3,human.Exit);Assert.Equal((git+"\n")+(git+"\n"),human.StdOut);
        Assert.Contains("not-found",human.StdErr);Assert.Contains("a/b",human.StdErr);
        CliResult json=Run(null,bin,TestPathExt,"git","not-found","a/b","--json");
        Assert.Equal(3,json.Exit);Assert.Empty(json.StdErr);
        string[] lines=json.StdOut.Split('\n',StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3,lines.Length);
        using JsonDocument found=JsonDocument.Parse(lines[0]);Assert.Equal(git,found.RootElement.GetProperty("selected").GetString());
        Assert.False(found.RootElement.TryGetProperty("tool",out _));
        Assert.Equal(Run("git\nnot-found\na/b\n",bin,TestPathExt,"-","--json").StdOut,json.StdOut);
    }

    [Fact]
    public void NulInputAndOutput_PreserveRecords_AndContinueAfterErrors()
    {
        using var temp=new TempPath();string bin=temp.Dir("bin");
        string git=TempPath.Exe(bin,ExeName("git"));
        CliResult row=Run("git\0\0not-found\0git",bin,TestPathExt,"-","--read0","-0");
        Assert.Equal(1,row.Exit);Assert.Equal(git+"\0"+git+"\0",row.StdOut);
        Assert.Contains("not-found",row.StdErr);
        if(!OperatingSystem.IsWindows())
        {
            string named=TempPath.Exe(bin,"a\nb");
            Assert.Equal(named+"\0",Run("a\nb\0",bin,TestPathExt,"-","--read0","-0").StdOut);
        }
    }

    public static TheoryData<string[]> InvalidInputs => new()
    {
        new[]{"git","--read0"}, new[]{"git","--bogus"}, new[]{"resolve","git","--bogus"}, new[]{"git","--missing"}, new[]{"-","git"}, new[]{"-","--read0","--json","-0"},
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public void InvalidInputCombinations_AreUsageErrors(string[] args)
    {
        CliResult row=Run("git\n",null,null,args);
        Assert.Equal(2,row.Exit);Assert.Empty(row.StdOut);Assert.NotEmpty(row.StdErr);
    }

    [Fact]
    public void UnknownName_IsResultNo_UnknownOptionIsUsage()
    {
        Assert.Equal(1,Run(null,null,null,"unknown-name").Exit);
        Assert.Equal(2,Run(null,null,null,"--unknown-option").Exit);
    }
    public static TheoryData<string[]> DirectHelpInputs => new()
    {
        new[]{"git","--help"}, new[]{"--all","-h"},
    };

    [Theory]
    [MemberData(nameof(DirectHelpInputs))]
    public void DirectHelp_UsesDefaultQueryUsage(string[] args)
    {
        CliResult result=Run(null,null,null,args);
        Assert.Equal(0,result.Exit); Assert.Empty(result.StdErr);
        Assert.Contains("whichx [选项] <名称>...",result.StdOut);
        Assert.Contains("whichx git",result.StdOut);
        Assert.Contains("whichx -a --why git", result.StdOut);
        Assert.Contains("whichx -a --why --trace git", result.StdOut);
        Assert.Contains("Get-Command -Name", result.StdOut);
        Assert.Contains("type -t --", result.StdOut);
        Assert.DoesNotContain("Usage:\n  whichx resolve",result.StdOut);
    }

    [Fact]
    public void ExplicitResolveHelp_KeepsDiagnosticUsageAndReadableTrace()
    {
        CliResult result=Run(null,null,null,"resolve","--help");
        Assert.Equal(0,result.Exit);
        Assert.Contains(" resolve <command>",result.StdOut);
        Assert.Contains("显示候选文件类型与符号链接、shim、脚本的转发链",result.StdOut);
        Assert.DoesNotContain("做显示",result.StdOut);
    }

    public static TheoryData<string[]> MissingEnvValues => new()
    {
        new[]{"--env"}, new[]{"git","--env"}, new[]{"--env","--json"},
        new[]{"resolve","git","--env"}, new[]{"path","--env"},
    };

    [Theory]
    [MemberData(nameof(MissingEnvValues))]
    public void MissingEnvFile_ExplainsCorrectUsageWithoutInternalRoute(string[] args)
    {
        CliResult result=Run(null,null,null,args);
        Assert.Equal(2,result.Exit);Assert.Empty(result.StdOut);
        Assert.Contains("--env 缺少快照文件",result.StdErr);
        Assert.Contains("用法：whichx",result.StdErr);
        Assert.DoesNotContain("Required argument",result.StdErr);
        Assert.DoesNotContain("command: 'resolve'",result.StdErr);
        Assert.Single(result.StdErr.Split('\n',StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("completion")]
    [InlineData("man")]
    public void DocumentationHelp_OnlyShowsApplicableOptions(string command)
    {
        CliResult result=Run(null,null,null,command,"--help");
        Assert.Equal(0,result.Exit);Assert.Contains("whichx "+command,result.StdOut);
        Assert.DoesNotContain("--json",result.StdOut);Assert.DoesNotContain("--zero",result.StdOut);
        Assert.DoesNotContain("envelope",result.StdOut);Assert.DoesNotContain("机器轨",result.StdOut);
    }

    [Theory]
    [InlineData("-snapshot.json")]
    [InlineData("--snapshot.json")]
    [InlineData("--json")]
    public void EnvFileWithLeadingDash_RemainsAValue(string fileName)
    {
        using var temp=new TempPath();string bin=temp.Dir("bin");
        string selected=TempPath.Exe(bin,ExeName("git"));
        File.WriteAllText(Path.Combine(temp.Root,fileName),
            JsonSerializer.Serialize(new Dictionary<string,string>{{"path",bin},{"pathext",TestPathExt}}));
        CliResult result=RunInCwd(temp.Root,null,null,TestPathExt,"git","--env",fileName);
        Assert.Equal(0,result.Exit);Assert.Equal(selected+"\n",result.StdOut);Assert.Empty(result.StdErr);
    }

}
