using Runx;

namespace Runx.Tests;

/// <summary>
/// 跨平台被执行命令夹具：Windows 走 cmd /c，Unix 走 /bin/sh -c。
/// runx 不经 shell 转发，因此 shell 本身作为命令显式传入。
/// </summary>
internal static class Fixtures
{
    internal static (string File, string[] Args) Echo { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "echo hello"])
        : ("/bin/sh", ["-c", "echo hello"]);

    internal static (string File, string[] Args) ExitSeven { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "exit 7"])
        : ("/bin/sh", ["-c", "exit 7"]);

    internal static (string File, string[] Args) Sleep { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "ping -n 30 127.0.0.1 >nul"])
        : ("/bin/sh", ["-c", "sleep 30"]);

    internal const string Missing = "nonexistent_cmd_xyz_12345";

    internal static string[] Tokens(this (string File, string[] Args) fixture)
        => [fixture.File, .. fixture.Args];
}

/// <summary>CommandRunner 纯函数与真实 spawn（I/O）测试。</summary>
public class CommandRunnerTests
{
    [Fact]
    public void FormatCommand_QuotesTokensWithSpaces()
    {
        Assert.Equal("cmd /c \"echo hello\"", CommandRunner.FormatCommand("cmd", ["/c", "echo hello"]));
        Assert.Equal("\"a b\" c", CommandRunner.FormatCommand("a b", ["c"]));
    }

    [Fact]
    public async Task Execute_Echo_CountsStdoutBytesMatchingFile()
    {
        string dir = Directory.CreateTempSubdirectory("runx-runner-").FullName;
        string stdout = Path.Combine(dir, "stdout");
        string stderr = Path.Combine(dir, "stderr");
        try
        {
            RunReport report = await CommandRunner.ExecuteAsync(
                Fixtures.Echo.Tokens(), dir, stdout, stderr, timeout: null, CancellationToken.None);
            Assert.Equal(0, report.ExitCode);
            Assert.False(report.TimedOut);
            Assert.True(report.DurationMs is > 0);
            Assert.True(File.Exists(stdout));
            Assert.Equal(new FileInfo(stdout).Length, report.StdoutBytes);
            Assert.Equal(new FileInfo(stderr).Length, report.StderrBytes);
            Assert.True(report.StdoutBytes > 0);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_Missing_ThrowsCommandNotFound()
    {
        string dir = Directory.CreateTempSubdirectory("runx-missing-").FullName;
        try
        {
            RunxException ex = await Assert.ThrowsAsync<RunxException>(() =>
                CommandRunner.ExecuteAsync(
                    [Fixtures.Missing], dir, Path.Combine(dir, "stdout"), Path.Combine(dir, "stderr"),
                    timeout: null, CancellationToken.None));
            Assert.Equal("command_not_found", ex.Code);
            Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_Timeout_KillsAndFlagsTimedOut()
    {
        string dir = Directory.CreateTempSubdirectory("runx-timeout-").FullName;
        try
        {
            RunReport report = await CommandRunner.ExecuteAsync(
                Fixtures.Sleep.Tokens(), dir, Path.Combine(dir, "stdout"), Path.Combine(dir, "stderr"),
                TimeSpan.FromMilliseconds(300), CancellationToken.None);
            Assert.True(report.TimedOut);
            Assert.False(report.Cancelled);
            Assert.Null(report.ExitCode);
            Assert.True(report.DurationMs is >= 200 and < 10_000);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_SnapshotEnv_IncludesPathLikeKey()
    {
        string dir = Directory.CreateTempSubdirectory("runx-env-").FullName;
        try
        {
            RunReport report = await CommandRunner.ExecuteAsync(
                Fixtures.Echo.Tokens(), dir, Path.Combine(dir, "stdout"), Path.Combine(dir, "stderr"),
                timeout: null, CancellationToken.None, tee: false, snapshotEnv: true);
            Assert.NotNull(report.Env);
            Assert.Contains(report.Env.Keys, k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(report.Env.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), report.Env.Keys.ToList());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DryRun_SnapshotEnv_CapturesWithoutSpawn()
    {
        RunReport report = CommandRunner.DryRun(Fixtures.Echo.Tokens(), outDir: null, timeout: null, snapshotEnv: true);
        Assert.True(report.DryRun);
        Assert.NotNull(report.Env);
        Assert.Contains(report.Env.Keys, k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase));
    }
}
