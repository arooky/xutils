using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// 相对 PATH 命中必须输出捕获 cwd 下的词法绝对路径（设计文档 §2.2）。
/// 期望路径用手写拼接，不用 CommandResolver 生成。
/// </summary>
public class RelativeAbsoluteTests
{
    [WindowsOnlyFact]
    public void DotPath_PathextDeclaredCase_JsonSelectedIsAbsolute()
    {
        using var temp = new TempPath();
        string cwd = temp.Dir("work");
        File.WriteAllText(Path.Combine(cwd, "probe.exe"), "");
        CliResult r = RunInCwd(cwd, null, ".", ".EXE", "resolve", "probe", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        string absolute = cwd + "\\probe.EXE";
        Assert.Contains($"\"selected\":\"{J(absolute)}\"", r.StdOut);
        Assert.DoesNotContain("\"selected\":\".\\\\probe.EXE\"", r.StdOut);
        Assert.DoesNotContain("\"selected\":\".\\\\probe.exe\"", r.StdOut);
    }

    [Fact]
    public void DotPath_AllQuietZeroAndRelative_UseAbsoluteSelected()
    {
        using var temp = new TempPath();
        string cwd = temp.Dir("work");
        string other = temp.Dir("other");
        string fileName = ExeName("tool");
        TempPath.Exe(cwd, fileName);
        TempPath.Exe(other, fileName);
        string first = cwd + Path.DirectorySeparatorChar + fileName;
        string second = other + Path.DirectorySeparatorChar + fileName;
        string path = OperatingSystem.IsWindows() ? ".;" + other : ".:" + other;

        CliResult quiet = RunInCwd(cwd, null, path, TestPathExt, "resolve", "tool", "--all", "-q");
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal(first + "\n" + second + "\n", quiet.StdOut);

        CliResult zero = RunInCwd(cwd, null, path, TestPathExt, "resolve", "tool", "--all", "-q", "-0");
        Assert.Equal(ExitCodes.Ok, zero.Exit);
        Assert.Equal(first + "\0" + second + "\0", zero.StdOut);

        CliResult json = RunInCwd(cwd, null, ".", TestPathExt, "resolve", "tool", "--relative", "--json");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Contains($"\"selected\":\"{J(first)}\"", json.StdOut);
        Assert.Contains($"\"relative\":\"{fileName}\"", json.StdOut);
        Assert.Contains($"\"directory\":\"{J(cwd)}\"", json.StdOut);
    }

    [Fact]
    public void DifferentCwd_ChangesAbsolutePrefix_PathCommandKeepsDot()
    {
        using var temp = new TempPath();
        string hit = temp.Dir("hit");
        string miss = temp.Dir("miss");
        string fileName = ExeName("tool");
        TempPath.Exe(hit, fileName);

        CliResult found = RunInCwd(hit, null, ".", TestPathExt, "resolve", "tool", "-q");
        Assert.Equal(ExitCodes.Ok, found.Exit);
        Assert.Equal(hit + Path.DirectorySeparatorChar + fileName + "\n", found.StdOut);

        CliResult absent = RunInCwd(miss, null, ".", TestPathExt, "resolve", "tool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, absent.Exit);
        Assert.Equal("", absent.StdOut);

        CliResult diag = RunInCwd(hit, null, ".", TestPathExt, "path", "-v", "--no-color");
        Assert.Equal(ExitCodes.Ok, diag.Exit);
        Assert.Equal("[01] .\n", diag.StdOut);
        Assert.Contains("相对目录项", diag.StdErr);
        Assert.DoesNotContain(hit, diag.StdOut);
    }

    [WindowsOnlyFact]
    public void SnapshotDot_ExpandsAgainstCapturedCwd_AndDoesNotExecute()
    {
        using var temp = new TempPath();
        string cwd = temp.Dir("snap");
        string sentinel = Path.Combine(temp.Root, "sentinel");
        File.WriteAllText(
            Path.Combine(cwd, "tool.cmd"),
            $"@echo off\r\necho ran>\"{sentinel}\"\r\n");
        string snap = Path.Combine(temp.Root, "env.json");
        File.WriteAllText(snap, """{"path":".","pathext":".CMD"}""");

        CliResult r = RunInCwd(cwd, null, @"C:\unused", ".exe",
            "resolve", "tool", "--trace", "--probe-version", "--json", "--env", snap);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.False(File.Exists(sentinel));
        Assert.Contains($"\"selected\":\"{J(cwd + "\\tool.CMD")}\"", r.StdOut);
        Assert.Contains("\"file_version\":null", r.StdOut);
    }
}
