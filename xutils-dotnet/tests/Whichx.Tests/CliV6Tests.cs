using Whichx;

using static Whichx.Tests.CliRunner;



namespace Whichx.Tests;



/// <summary>

/// v0.6 resolve --why 命令级测试（设计文档 §2.8）：

/// 遮蔽分类、选中原因、查找范围、--all 组合、quiet、JSON 兼容、非 resolve 拒绝。

/// </summary>

public class CliV6Tests

{

    [Fact]

    public void Resolve_Why_LaterPathDirectory_HumanAndJson()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("a");

        string d2 = temp.Dir("b");

        string p1 = TempPath.Exe(d1, ExeName("tool"));

        string p2 = TempPath.Exe(d2, ExeName("tool"));

        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "tool", "--why");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Contains("     why: PATH[01]", r.StdOut);

        Assert.Contains("     why: shadowed by 1 (later PATH directory)", r.StdOut);

        Assert.Contains("Lookup:", r.StdOut);

        Assert.Contains("scope: this-process PATH", r.StdOut);

        Assert.Contains("note: this-process PATH query; not caller-shell resolution", r.StdOut);

        Assert.DoesNotContain("shadowed by 1 (later PATH directory)", r.StdOut.Split("Candidates:")[0]);



        CliResult json = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "tool", "--why", "--json");

        Assert.Equal(ExitCodes.Ok, json.Exit);

        Assert.Contains("\"kind\":\"later_path_directory\"", json.StdOut);

        Assert.Contains("\"by\":1", json.StdOut);

        Assert.Contains("\"path_index\":1", json.StdOut);

        Assert.Contains("\"scope\":\"process_path\"", json.StdOut);

        Assert.Contains("\"skipped\":[", json.StdOut);

        Assert.Contains("\"cwd\"", json.StdOut);

        Assert.DoesNotContain($"\"path\":\"{J(p2)}\",\"directory\":\"{J(d2)}\",\"path_index\":2,\"trace\"", json.StdOut);

        Assert.Contains($"\"path\":\"{J(p1)}\"", json.StdOut);

        Assert.DoesNotContain("\"shadow\":{", json.StdOut.Split(J(p2))[0]);

    }



    [Fact]

    public void Resolve_Why_DuplicatePathEntry()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("bin");

        TempPath.Exe(d1, ExeName("tool"));

        CliResult r = Run(null, JoinPath(d1, d1), TestPathExt, "resolve", "tool", "--why", "--json");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Contains("\"kind\":\"duplicate_path_entry\"", r.StdOut);

    }



    [WindowsOnlyFact]

    public void Resolve_Why_LaterPathext()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("bin");

        TempPath.Exe(d1, "tool.exe");

        File.WriteAllText(Path.Combine(d1, "tool.cmd"), "");

        CliResult r = Run(null, JoinPath(d1), ".exe;.cmd", "resolve", "tool", "--why", "--json");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Contains("\"kind\":\"later_pathext\"", r.StdOut);

        Assert.Contains("\"extension\":\".exe\"", r.StdOut);

        CliResult human = Run(null, JoinPath(d1), ".exe;.cmd", "resolve", "tool", "--why");

        Assert.Contains("why: PATH[01], PATHEXT .exe", human.StdOut);

        Assert.Contains("shadowed by 1 (same directory, later PATHEXT)", human.StdOut);

    }



    [Fact]

    public void Resolve_AllWithoutWhy_AnnotationUnchanged()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("a");

        string d2 = temp.Dir("b");

        string p1 = TempPath.Exe(d1, ExeName("tool"));

        string p2 = TempPath.Exe(d2, ExeName("tool"));

        int width = Math.Max(p1.Length, p2.Length);

        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "tool", "--all");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Contains($"{p2.PadRight(width + 2)}shadowed by 1\n", r.StdOut);

        Assert.DoesNotContain("later PATH directory", r.StdOut);

        Assert.DoesNotContain("Lookup:", r.StdOut);

    }



    [Fact]

    public void Resolve_AllWhy_AnnotationIncludesKind()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("a");

        string d2 = temp.Dir("b");

        string p2 = TempPath.Exe(d2, ExeName("tool"));

        TempPath.Exe(d1, ExeName("tool"));

        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "tool", "--all", "--why");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Contains("shadowed by 1 (later PATH directory)", r.StdOut);

        Assert.Contains("Lookup:", r.StdOut);

        Assert.DoesNotContain($"     why: shadowed by 1", r.StdOut);

    }



    [Fact]

    public void Resolve_WhyQuiet_PrintsPathOnly()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("bin");

        string p1 = TempPath.Exe(d1, ExeName("tool"));

        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--why", "-q");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Equal($"{p1}\n", r.StdOut);

    }



    [Fact]

    public void Resolve_WithoutWhy_JsonOmitsWhyFields()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("bin");

        TempPath.Exe(d1, ExeName("tool"));

        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.DoesNotContain("\"shadow\"", r.StdOut);

        Assert.DoesNotContain("\"selection\"", r.StdOut);

        Assert.DoesNotContain("\"lookup\"", r.StdOut);

        Assert.Contains("\"version\":\"0.7.6\"", r.StdOut);

    }



    [Fact]

    public void Resolve_WhyNotFound_JsonHasLookupOmitsSelection()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("bin");

        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "nosuch", "--why", "--json");

        Assert.Equal(ExitCodes.ResultNo, r.Exit);

        Assert.Contains("\"lookup\":{", r.StdOut);

        Assert.DoesNotContain("\"selection\":", r.StdOut);

        Assert.Contains("\"candidates\":[]", r.StdOut);

    }



    [Fact]

    public void Resolve_WhyEnv_ScopeIsSnapshot()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("bin");

        TempPath.Exe(d1, ExeName("tool"));

        string snap = Path.Combine(temp.Root, "env.json");

        string pathJson = JoinPath(d1).Replace("\\", "\\\\");

        File.WriteAllText(snap, $"{{\"path\":\"{pathJson}\",\"pathext\":\"{TestPathExt}\"}}");

        CliResult r = Run(null, "C:\\nowhere", TestPathExt, "resolve", "tool", "--env", snap, "--why", "--json");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Contains("\"scope\":\"env_snapshot\"", r.StdOut);

    }



    [Fact]

    public void Resolve_WhyZero_StillNulTerminated()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("bin");

        TempPath.Exe(d1, ExeName("tool"));

        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--why", "-0");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.EndsWith("\0", r.StdOut);


        Assert.Contains("Lookup:", r.StdOut);

    }



    [Fact]

    public void Path_Why_UsageError()

    {

        CliResult r = Run(null, null, null, "path", "--why");

        Assert.Equal(ExitCodes.Usage, r.Exit);

        Assert.Equal("", r.StdOut);

    }



    [Fact]

    public void Resolve_Help_ContainsWhyExample()

    {

        CliResult r = Run(null, null, null, "resolve", "--help");

        Assert.Equal(ExitCodes.Ok, r.Exit);

        Assert.Contains("whichx resolve python --all --why", r.StdOut);

    }



    [Fact]

    public void Resolve_WhyBatch_HumanStaysCompact_JsonlCarriesFields()

    {

        using var temp = new TempPath();

        string d1 = temp.Dir("a");

        string d2 = temp.Dir("b");

        TempPath.Exe(d1, ExeName("tool"));

        TempPath.Exe(d2, ExeName("tool"));

        CliResult human = Run("tool\n", JoinPath(d1, d2), TestPathExt, "resolve", "-", "--why");

        Assert.Equal(ExitCodes.Ok, human.Exit);

        Assert.DoesNotContain("Lookup:", human.StdOut);

        Assert.Contains("tool -> ", human.StdOut);



        CliResult json = Run("tool\n", JoinPath(d1, d2), TestPathExt, "resolve", "-", "--why", "--json");

        Assert.Equal(ExitCodes.Ok, json.Exit);

        Assert.Contains("\"kind\":\"later_path_directory\"", json.StdOut);

        Assert.Contains("\"lookup\":{", json.StdOut);

        Assert.DoesNotContain("\"tool\":", json.StdOut);

    }

}

