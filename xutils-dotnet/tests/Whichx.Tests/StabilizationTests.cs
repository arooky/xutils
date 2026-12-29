using System.Text.Json;
using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// v0.6 已发布能力的回归：只读边界、失败投影、条件字段、输出组合。
/// 不引入新 flag；平台特异语义用注入探针或条件跳过，不用本机 PATH 当夹具。
/// </summary>
public class StabilizationTests
{
    /// <summary>任何方法被调用都失败：证明 --why / quiet 人类轨没有额外文件 I/O。</summary>
    private sealed class BombInspector : IFileInspector
    {
        public bool FileExists(string path) => throw new InvalidOperationException("FileExists");
        public long FileLength(string path) => throw new InvalidOperationException("FileLength");
        public bool IsReparsePoint(string path) => throw new InvalidOperationException("IsReparsePoint");
        public string? GetLinkTarget(string path) => throw new InvalidOperationException("GetLinkTarget");
        public byte[] ReadHead(string path, int maxBytes) => throw new InvalidOperationException("ReadHead");
        public string? FileVersion(string path) => throw new InvalidOperationException("FileVersion");
        public (long Size, DateTimeOffset ModifiedUtc)? Stat(string path) => throw new InvalidOperationException("Stat");
        public string? ContentHash(string path) => throw new InvalidOperationException("ContentHash");
    }

    /// <summary>只记录 enrichment 实际触碰了哪些方法。</summary>
    private sealed class CountingInspector : IFileInspector
    {
        public int FileVersionCalls;
        public int StatCalls;
        public int HashCalls;
        public int ReadHeadCalls;

        public bool FileExists(string path) => false;
        public long FileLength(string path) => 0;
        public bool IsReparsePoint(string path) => false;
        public string? GetLinkTarget(string path) => null;
        public byte[] ReadHead(string path, int maxBytes)
        {
            ReadHeadCalls++;
            return [];
        }

        public string? FileVersion(string path)
        {
            FileVersionCalls++;
            return null;
        }

        public (long Size, DateTimeOffset ModifiedUtc)? Stat(string path)
        {
            StatCalls++;
            return null;
        }

        public string? ContentHash(string path)
        {
            HashCalls++;
            return null;
        }
    }

    private static ToolEnvironment WindowsEnv(IExecutableProbe probe, IFileInspector inspector)
        => new(
            IsWindows: true,
            PathIsSet: true,
            PathEntries: [@"C:\t"],
            ResolvedPathEntries: [@"C:\t"],
            PathExtensions: [".exe", ".cmd"],
            probe,
            inspector,
            Cwd: @"C:\t",
            FromSnapshot: false);

    [Fact]
    public void WhyOnly_DoesNotCallInspector_AndDisclaimsShellResolution()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\tool.exe")
            .WithExecutable(@"C:\t\tool.cmd");
        var ctx = new RunContext(Json: true, Quiet: false, Verbose: 0, Color: false, Zero: false);
        var flags = new EnrichmentFlags(false, false, false, false, false, true);
        CliResult r = Invoke(() => CommandRuntime.RunResolveSingle(
            ctx, WindowsEnv(probe, new BombInspector()), "tool", flags, all: false));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("\"kind\":\"later_pathext\"", r.StdOut);
        Assert.Contains("\"scope\":\"process_path\"", r.StdOut);
        Assert.Contains("\"shell_aliases\"", r.StdOut);
        Assert.DoesNotContain("file_version", r.StdOut);
        Assert.DoesNotContain("size_bytes", r.StdOut);
        Assert.DoesNotContain("content_hash", r.StdOut);
    }

    [Fact]
    public void QuietHuman_SkipsAllEnrichmentIo()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\tool.exe");
        var ctx = new RunContext(Json: false, Quiet: true, Verbose: 0, Color: false, Zero: false);
        var flags = new EnrichmentFlags(true, true, true, true, true, true);
        CliResult r = Invoke(() => CommandRuntime.RunResolveSingle(
            ctx, WindowsEnv(probe, new BombInspector()), "tool", flags, all: true));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(@"C:\t\tool.exe" + "\n", r.StdOut);
        Assert.DoesNotContain("Lookup:", r.StdOut);
    }

    [Fact]
    public void QuietJson_StillProjectsRequestedFields_AndNullOnInspectorFailure()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\tool.exe")
            .WithExecutable(@"C:\t\tool.cmd");
        var inspector = new CountingInspector();
        var ctx = new RunContext(Json: true, Quiet: true, Verbose: 0, Color: false, Zero: false);
        var flags = new EnrichmentFlags(true, true, true, true, true, true);
        CliResult r = Invoke(() => CommandRuntime.RunResolveSingle(
            ctx, WindowsEnv(probe, inspector), "tool", flags, all: false));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(2, inspector.ReadHeadCalls);
        Assert.Equal(2, inspector.FileVersionCalls);
        Assert.Equal(2, inspector.StatCalls);
        Assert.Equal(2, inspector.HashCalls);
        Assert.Contains("\"file_version\":null", r.StdOut);
        Assert.Contains("\"size_bytes\":null", r.StdOut);
        Assert.Contains("\"modified_utc\":null", r.StdOut);
        Assert.Contains("\"content_hash\":null", r.StdOut);
        using JsonDocument doc = JsonDocument.Parse(r.StdOut);
        JsonElement second = doc.RootElement.GetProperty("result").GetProperty("candidates")[1];
        string[] names = [.. second.EnumerateObject().Select(p => p.Name)];
        Assert.Equal(
            ["path", "directory", "path_index", "shadow", "trace", "file_version", "size_bytes", "modified_utc", "content_hash", "relative"],
            names);
        Assert.Equal("later_pathext", second.GetProperty("shadow").GetProperty("kind").GetString());
    }

    [Fact]
    public void NoEnrichment_ReturnsOriginalResult()
    {
        var result = new ResolveResult("tool", @"C:\t\tool.exe",
            [new ResolveCandidate(@"C:\t\tool.exe", @"C:\t", 1)]);
        FakeProbe probe = new FakeProbe(windowsSemantics: true);
        object payload = CommandRuntime.Enrich(result, WindowsEnv(probe, new BombInspector()), default);
        Assert.Same(result, payload);
    }

    [Fact]
    public void WhyHumanBlock_MatchesDocumentedSpacingAndDisclaimer()
    {
        ExtendedCandidate selected = new(
            @"C:\a\tool.exe", @"C:\a", 4,
            null, false, null, false, null, null, false, null, false, null, true, null);
        ExtendedCandidate other = new(
            @"D:\b\tool.exe", @"D:\b", 9,
            null, false, null, false, null, null, false, null, false, null, true,
            new ShadowDto(ShadowClassifier.KindLaterPathDirectory, 1));
        string block = new ExtendedResolveResult(
            "tool", @"C:\a\tool.exe", [selected, other],
            new SelectionDto(4, ".exe"),
            ShadowClassifier.Lookup(fromSnapshot: false, isWindows: true)).ToHumanBlock(false);
        Assert.Equal(
            """
            Command: tool

            Selected:
              C:\a\tool.exe
                 why: PATH[04], PATHEXT .exe

            Candidates:
              1. C:\a\tool.exe
              2. D:\b\tool.exe
                 why: shadowed by 1 (later PATH directory)

            PATH precedence:
              [04] C:\a
              [09] D:\b

            Lookup:
              scope: this-process PATH
              not searched: cwd, App Paths, aliases, functions, builtins, shell hash, empty PATH entries
              note: this-process PATH query; not caller-shell resolution
              shell: 在原终端核对，PowerShell 用 Get-Command -Name 名称 -All，Bash 用 type -t -- 名称。
            """.ReplaceLineEndings("\n"),
            block);
    }

    [Fact]
    public void InspectorFailure_OnMissingPath_ReturnsNull()
    {
        var inspector = new SystemFileInspector();
        string missing = Path.Combine(Path.GetTempPath(), "whichx-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Null(inspector.FileVersion(missing));
        Assert.Null(inspector.Stat(missing));
        Assert.Null(inspector.ContentHash(missing));
    }

    [Fact]
    public void EmptyPathString_ResolveMisses_PathWarns()
    {
        CliResult resolve = Run(null, "", TestPathExt, "resolve", "tool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, resolve.Exit);
        Assert.Equal("", resolve.StdOut);
        Assert.Contains("not found in PATH", resolve.StdErr);

        CliResult path = Run(null, "", TestPathExt, "path", "--json", "--no-color");
        Assert.Equal(ExitCodes.Ok, path.Exit);
        Assert.Contains("\"entries\":[]", path.StdOut);
        Assert.Contains("PATH 未设置或为空", path.StdErr);
    }

    [Fact]
    public void RelativeDotEntry_ResolvesLexicallyAgainstCwd()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin");
        TempPath.Exe(bin, ExeName("tool"));
        CliResult r = RunInCwd(bin, null, ".", TestPathExt, "resolve", "tool", "-q");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        // 期望按捕获的 cwd 直接拼接，不用 JoinLexical 生成相对路径当基准
        string expected = bin + Path.DirectorySeparatorChar + ExeName("tool");
        Assert.Equal(expected + "\n", r.StdOut);
        Assert.DoesNotContain("." + Path.DirectorySeparatorChar, r.StdOut);
    }

    [WindowsOnlyFact]
    public void QuotedRelativeEntry_AndSnapshotPlaceholder_Resolve()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("quoted bin");
        string p1 = TempPath.Exe(bin, "tool.exe");
        CliResult quoted = RunInCwd(temp.Root, null, "\"quoted bin\"", ".exe", "resolve", "tool", "-q");
        Assert.Equal(ExitCodes.Ok, quoted.Exit);
        Assert.Equal(temp.Root + "\\quoted bin\\tool.exe\n", quoted.StdOut);

        string snap = Path.Combine(temp.Root, "env.json");
        File.WriteAllText(snap, """{"path":"%WHICHX_TEST_ROOT%","pathext":".exe"}""");
        (CliResult fromSnap, string? before, string? after) = RunWithVariablesObserved(
            "WHICHX_TEST_ROOT",
            new Dictionary<string, string?> { ["WHICHX_TEST_ROOT"] = bin },
            null, null, @"C:\unused", ".cmd", "resolve", "tool", "-q", "--env", snap);
        Assert.Equal(ExitCodes.Ok, fromSnap.Exit);
        Assert.Equal(p1 + "\n", fromSnap.StdOut);
        Assert.Equal(before, after);
        Assert.NotEqual(bin, after);
    }

    [Fact]
    public void Snapshot_UnicodeDirectory_Resolves()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("工具 目录");
        string p1 = TempPath.Exe(bin, ExeName("检查器"));
        string snap = Path.Combine(temp.Root, "env.json");
        File.WriteAllText(snap, $$"""{ "path": "{{J(bin)}}" }""");
        CliResult r = Run(null, JoinPath(temp.Dir("other")), TestPathExt, "resolve", "检查器", "-q", "--env", snap);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(p1 + "\n", r.StdOut);
    }

    [Fact]
    public void TraceProbeStatHashWhy_DoNotExecuteSentinelScript()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin");
        string sentinel = Path.Combine(temp.Root, "sentinel");
        string? pathExt;
        if (OperatingSystem.IsWindows())
        {
            // .cmd 若被 shell 执行会写下哨兵；只读探测不得触发
            File.WriteAllText(
                Path.Combine(bin, "tool.cmd"),
                $"@echo off\r\necho ran>\"{sentinel}\"\r\n");
            pathExt = ".cmd";
        }
        else
        {
            string script = Path.Combine(bin, "tool");
            File.WriteAllText(script, $"#!/bin/sh\necho ran > '{sentinel}'\n");
            File.SetUnixFileMode(script,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            pathExt = null;
        }

        string[] probes =
        [
            "--trace",
            "--probe-version",
            "--stat",
            "--hash",
            "--why",
        ];
        foreach (string flag in probes)
        {
            CliResult once = Run(null, JoinPath(bin), pathExt, "resolve", "tool", flag, "--json");
            Assert.Equal(ExitCodes.Ok, once.Exit);
            Assert.False(File.Exists(sentinel), $"{flag} 执行了候选");
        }

        CliResult combined = Run(null, JoinPath(bin), pathExt,
            "resolve", "tool", "--trace", "--probe-version", "--stat", "--hash", "--why", "--json");
        Assert.Equal(ExitCodes.Ok, combined.Exit);
        Assert.False(File.Exists(sentinel), "组合 enrichment 执行了候选");
        Assert.Contains("\"file_version\":null", combined.StdOut);
    }

    [Fact]
    public void WhyCombinations_QuietAllBatchAndArtifacts()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        string p2 = TempPath.Exe(d2, ExeName("tool"));

        CliResult quietAll = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "tool", "--all", "--why", "-q");
        Assert.Equal($"{p1}\n{p2}\n", quietAll.StdOut);
        Assert.DoesNotContain("Lookup:", quietAll.StdOut);

        CliResult quietJson = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "tool", "--why", "-q", "--json");
        Assert.Equal(ExitCodes.Ok, quietJson.Exit);
        Assert.Contains("\"lookup\":{", quietJson.StdOut);
        Assert.Contains("\"kind\":\"later_path_directory\"", quietJson.StdOut);

        CliResult batchZero = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "-0");
        Assert.Equal($"tool -> {p1}\0", batchZero.StdOut);

        CliResult batchQuietWhy = Run("tool\n", JoinPath(d1, d2), TestPathExt, "resolve", "-", "--why", "-q");
        Assert.Equal($"{p1}\n", batchQuietWhy.StdOut);
        Assert.DoesNotContain("lookup", batchQuietWhy.StdOut);

        CliResult notFound = Run(null, JoinPath(d1), TestPathExt, "resolve", "nosuch", "--why", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, notFound.Exit);
        Assert.Equal("", notFound.StdOut);
        Assert.DoesNotContain("Lookup:", notFound.StdErr);
        Assert.Contains("not found in PATH", notFound.StdErr);

        CliResult zeroJson = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "-0", "--json");
        Assert.Equal(ExitCodes.Usage, zeroJson.Exit);
        Assert.Equal("", zeroJson.StdOut);
    }

    [Theory]
    [InlineData("completion", "bash", "--why")]
    [InlineData("completion", "zsh", "--stat")]
    [InlineData("completion", "pwsh", "--hash")]
    [InlineData("completion", "bash", "--relative")]
    [InlineData("completion", "bash", "--trace")]
    [InlineData("completion", "bash", "--probe-version")]
    [InlineData("man", "--why")]
    [InlineData("man", "--stat")]
    [InlineData("man", "--hash")]
    [InlineData("man", "--relative")]
    [InlineData("path", "--stat")]
    [InlineData("path", "--hash")]
    [InlineData("path", "--relative")]
    [InlineData("path", "--trace")]
    [InlineData("path", "--probe-version")]
    public void ArtifactAndPath_RejectResolveOnlyFlags(params string[] args)
    {
        CliResult r = Run(null, null, null, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }
}
