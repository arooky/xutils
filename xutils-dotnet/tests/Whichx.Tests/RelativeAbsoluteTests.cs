using System.Security.Cryptography;
using System.Text.Json;
using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// 相对 PATH 命中必须输出捕获 cwd 下可按原意访问的绝对路径（设计文档 §2.2）。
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

    [UnixOnlyFact]
    public void LinkParent_ActualHitUsedByDirectLookupAndAllMetadata()
    {
        using var temp = new TempPath();
        string real = temp.Dir("real");
        temp.Dir("real/child");
        Directory.CreateSymbolicLink(temp.Root + "/link", "real/child");
        string fake = TempPath.Exe(temp.Root, "tool");
        string actual = TempPath.Exe(real, "tool");
        byte[] contents = "#!/bin/sh\necho ran > marker\n"u8.ToArray();
        File.WriteAllBytes(actual, contents);

        CliResult human = RunInCwd(temp.Root, null, "link/..:.", null, "-a", "-0", "tool");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal(actual + "\0" + fake + "\0", human.StdOut);

        foreach (string entry in new[] { "link/..", "link/../.", temp.Root + "/link/.." })
        {
            CliResult r = RunInCwd(temp.Root, null, entry + ":.", null, "resolve", "tool", "--json",
                "--stat", "--hash", "--relative", "--trace", "--probe-version", "--why");
            Assert.Equal(ExitCodes.Ok, r.Exit);
            Assert.Empty(r.StdErr);
            using var json = JsonDocument.Parse(r.StdOut);
            JsonElement result = json.RootElement.GetProperty("result");
            Assert.Equal(actual, result.GetProperty("selected").GetString());
            Assert.Equal(1, result.GetProperty("selection").GetProperty("path_index").GetInt32());
            JsonElement candidates = result.GetProperty("candidates");
            Assert.Equal(2, candidates.GetArrayLength());
            JsonElement first = candidates[0];
            Assert.Equal(actual, first.GetProperty("path").GetString());
            Assert.Equal(real, first.GetProperty("directory").GetString());
            Assert.Equal("real/tool", first.GetProperty("relative").GetString());
            Assert.Equal(contents.Length, first.GetProperty("size_bytes").GetInt32());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(contents)[..8]),
                first.GetProperty("content_hash").GetString());
            Assert.Equal("script", first.GetProperty("trace").GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.Null, first.GetProperty("file_version").ValueKind);
            Assert.Equal(fake, candidates[1].GetProperty("path").GetString());
        }
        Assert.False(File.Exists(temp.Root + "/marker"));
    }

    [UnixOnlyFact]
    public void InvalidParent_DoesNotHitCurrentDirectory_PathAndSnapshotKeepOriginalIndexes()
    {
        using var temp = new TempPath();
        TempPath.Exe(temp.Root, "tool");
        File.WriteAllText(temp.Root + "/file", "regular");
        string fallback = TempPath.Exe(temp.Dir("fallback"), "tool");
        const string invalid = "missing/..:file/..";
        CliResult miss = RunInCwd(temp.Root, null, invalid, null, "tool");
        Assert.Equal(ExitCodes.ResultNo, miss.Exit);
        Assert.Empty(miss.StdOut);

        string snapshot = temp.Root + "/env.json";
        File.WriteAllText(snapshot, """{"path":"missing/..:file/..:fallback"}""");
        CliResult r = RunInCwd(temp.Root, null, ".", null, "resolve", "--env", snapshot,
            "--why", "--json", "tool");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        using var json = JsonDocument.Parse(r.StdOut);
        JsonElement result = json.RootElement.GetProperty("result");
        Assert.Equal(fallback, result.GetProperty("selected").GetString());
        Assert.Equal(3, result.GetProperty("selection").GetProperty("path_index").GetInt32());
        Assert.Equal(1, result.GetProperty("candidates").GetArrayLength());

        CliResult paths = RunInCwd(temp.Root, null, ".", null, "path", "--env", snapshot, "--json");
        Assert.Equal(ExitCodes.ResultNo, paths.Exit);
        using var report = JsonDocument.Parse(paths.StdOut);
        JsonElement entries = report.RootElement.GetProperty("result").GetProperty("entries");
        Assert.Equal("missing/..", entries[0].GetProperty("directory").GetString());
        Assert.False(entries[0].GetProperty("exists").GetBoolean());
        Assert.False(entries[1].GetProperty("exists").GetBoolean());
        Assert.True(entries[2].GetProperty("exists").GetBoolean());
    }

    [UnixOnlyFact]
    public void MultipleParents_KeepRemainingLinksAndLiteralBackslashInPipeline()
    {
        using var temp = new TempPath();
        temp.Dir("base/sub/child");
        Directory.CreateSymbolicLink(temp.Root + "/link", "base/sub/child");
        string target = temp.Dir(@"base/bin\tools");
        Directory.CreateSymbolicLink(temp.Root + "/base/bin", @"bin\tools");
        TempPath.Exe(target, "real");
        File.CreateSymbolicLink(target + "/tool", "real");

        CliResult r = RunInCwd(temp.Root, "tool\r\n", "link/../../bin", null,
            "resolve", "-", "--json", "--trace");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        using var json = JsonDocument.Parse(r.StdOut);
        JsonElement result = json.RootElement; // JSONL 逐行返回结果对象。
        Assert.Equal(temp.Root + "/base/bin/tool", result.GetProperty("selected").GetString());
        JsonElement trace = result.GetProperty("candidates")[0].GetProperty("trace");
        Assert.Equal("symlink", trace.GetProperty("type").GetString());
        Assert.Equal(temp.Root + "/base/bin/real", trace.GetProperty("target").GetString());

        CliResult literal = RunInCwd(temp.Root, null, @"link/../../bin\tools", null, "tool");
        Assert.Equal(ExitCodes.Ok, literal.Exit);
        Assert.Equal(target + "/tool\n", literal.StdOut);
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
