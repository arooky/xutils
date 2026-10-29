using System.Text;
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

    /// <summary>把文件原样复制到子进程 stdout（及可选 stderr）。路径经参数传递，不经 shell 拼接。</summary>
    internal static (string File, string[] Args) CopyFiles(string stdoutPath, string? stderrPath = null)
    {
        if (OperatingSystem.IsWindows())
        {
            string command = stderrPath is null
                ? $"$o=[System.IO.File]::OpenRead({PsQuote(stdoutPath)}); try {{ $o.CopyTo([Console]::OpenStandardOutput()) }} finally {{ $o.Dispose() }}"
                : $"$o=[System.IO.File]::OpenRead({PsQuote(stdoutPath)}); $e=[System.IO.File]::OpenRead({PsQuote(stderrPath)}); try {{ $o.CopyTo([Console]::OpenStandardOutput()); $e.CopyTo([Console]::OpenStandardError()) }} finally {{ $o.Dispose(); $e.Dispose() }}";
            return ("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command]);
        }

        if (stderrPath is null)
        {
            return ("/bin/cat", [stdoutPath]);
        }

        return ("/bin/sh", ["-c", "cat -- \"$1\"; cat -- \"$2\" >&2", "sh", stdoutPath, stderrPath]);
    }

    /// <summary>从继承的 stdin 原样复制到 stdout。</summary>
    internal static (string File, string[] Args) CopyStdin()
        => OperatingSystem.IsWindows()
            ? ("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "[Console]::OpenStandardInput().CopyTo([Console]::OpenStandardOutput())"])
            : ("/bin/cat", []);

    /// <summary>若被 spawn，会创建标记文件。用于证明校验发生在 spawn 之前。</summary>
    internal static (string File, string[] Args) TouchMarker(string path)
        => OperatingSystem.IsWindows()
            ? ("cmd", ["/c", "echo spawned>" + path])
            : ("/bin/sh", ["-c", "echo spawned > \"$1\"", "sh", path]);

    internal static (string File, string[] Args) EchoThenHang { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "echo hello& ping -n 30 127.0.0.1 >nul"])
        : ("/bin/sh", ["-c", "echo hello; sleep 30"]);

    internal static (string File, string[] Args) EchoThenExitSeven { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "echo hello& exit 7"])
        : ("/bin/sh", ["-c", "echo hello; exit 7"]);

    private static string PsQuote(string path) => "'" + path.Replace("'", "''") + "'";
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
            Assert.Null(report.TailBytes);
            Assert.Null(report.StdoutTail);
            Assert.Null(report.StderrTail);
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
        Assert.Null(report.TailBytes);
        Assert.Null(report.StdoutTail);
    }

    [Fact]
    public async Task Execute_Tail_ZeroExactAndOnePast_KeepFullCapture()
    {
        string dir = Directory.CreateTempSubdirectory("runx-tail-len-").FullName;
        try
        {
            await AssertTailLength(dir, "empty", [], 8);
            await AssertTailLength(dir, "exact", Repeat((byte)'A', 8), 8);
            await AssertTailLength(dir, "past", Repeat((byte)'B', 9), 8);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_Tail_StreamsDiffer_AndLargeCaptureIsNotCapped()
    {
        string dir = Directory.CreateTempSubdirectory("runx-tail-mix-").FullName;
        try
        {
            byte[] stdoutPayload = Repeat((byte)'S', 10);
            byte[] stderrPayload = Repeat((byte)'E', 3);
            string sourceOut = Path.Combine(dir, "src-out");
            string sourceErr = Path.Combine(dir, "src-err");
            await File.WriteAllBytesAsync(sourceOut, stdoutPayload);
            await File.WriteAllBytesAsync(sourceErr, stderrPayload);
            string stdout = Path.Combine(dir, "stdout");
            string stderr = Path.Combine(dir, "stderr");
            RunReport report = await CommandRunner.ExecuteAsync(
                Fixtures.CopyFiles(sourceOut, sourceErr).Tokens(),
                dir,
                stdout,
                stderr,
                timeout: null,
                CancellationToken.None,
                tailBytes: 4);
            byte[] capturedOut = await File.ReadAllBytesAsync(stdout);
            byte[] capturedErr = await File.ReadAllBytesAsync(stderr);
            Assert.Equal(stdoutPayload, capturedOut);
            Assert.Equal(stderrPayload, capturedErr);
            Assert.Equal(10, report.StdoutBytes);
            Assert.Equal(3, report.StderrBytes);
            AssertTail(report.StdoutTail, stdoutPayload, 4);
            AssertTail(report.StderrTail, stderrPayload, 4);

            byte[] large = Repeat((byte)'B', 200_000);
            large[^3] = (byte)'X';
            large[^2] = (byte)'Y';
            large[^1] = (byte)'Z';
            string largeSource = Path.Combine(dir, "large");
            await File.WriteAllBytesAsync(largeSource, large);
            string largeOut = Path.Combine(dir, "large-stdout");
            string largeErr = Path.Combine(dir, "large-stderr");
            RunReport largeReport = await CommandRunner.ExecuteAsync(
                Fixtures.CopyFiles(largeSource).Tokens(),
                dir,
                largeOut,
                largeErr,
                timeout: null,
                CancellationToken.None,
                tailBytes: 3);
            Assert.Equal(large, await File.ReadAllBytesAsync(largeOut));
            Assert.Equal(large.LongLength, largeReport.StdoutBytes);
            AssertTail(largeReport.StdoutTail, large, 3);
            Assert.Equal("XYZ", largeReport.StdoutTail!.Text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_Tail_BinaryEdges_RoundTrip()
    {
        byte[] payload =
        [
            0x00,
            0x1B, 0x5B, 0x33, 0x31, 0x6D,
            0xFF,
            0xE4, 0xB8, 0xAD,
            0x41,
        ];
        string dir = Directory.CreateTempSubdirectory("runx-tail-bin-").FullName;
        try
        {
            string source = Path.Combine(dir, "src");
            await File.WriteAllBytesAsync(source, payload);
            RunReport report = await CommandRunner.ExecuteAsync(
                Fixtures.CopyFiles(source).Tokens(),
                dir,
                Path.Combine(dir, "stdout"),
                Path.Combine(dir, "stderr"),
                timeout: null,
                CancellationToken.None,
                tailBytes: payload.Length);
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(dir, "stdout")));
            AssertTail(report.StdoutTail, payload, payload.Length);
            Assert.Contains("\\u0000", report.StdoutTail!.ToPreview(), StringComparison.Ordinal);
            Assert.Contains("\\u001b", report.StdoutTail.ToPreview(), StringComparison.Ordinal);
            Assert.DoesNotContain("\u001b", report.StdoutTail.ToPreview(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_Tail_NonzeroTimeoutAndCancel_UseCapturedBytes()
    {
        string dir = Directory.CreateTempSubdirectory("runx-tail-fate-").FullName;
        try
        {
            RunReport nonzero = await CommandRunner.ExecuteAsync(
                Fixtures.EchoThenExitSeven.Tokens(),
                dir,
                Path.Combine(dir, "nz-out"),
                Path.Combine(dir, "nz-err"),
                timeout: null,
                CancellationToken.None,
                tailBytes: 64);
            Assert.Equal(7, nonzero.ExitCode);
            Assert.Contains("hello", nonzero.StdoutTail!.Text, StringComparison.Ordinal);
            Assert.False(nonzero.StdoutTail.Truncated);

            RunReport timed = await CommandRunner.ExecuteAsync(
                Fixtures.EchoThenHang.Tokens(),
                dir,
                Path.Combine(dir, "to-out"),
                Path.Combine(dir, "to-err"),
                TimeSpan.FromMilliseconds(400),
                CancellationToken.None,
                tailBytes: 64);
            Assert.True(timed.TimedOut);
            Assert.Null(timed.ExitCode);
            Assert.Contains("hello", timed.StdoutTail!.Text, StringComparison.Ordinal);

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
            RunReport cancelled = await CommandRunner.ExecuteAsync(
                Fixtures.EchoThenHang.Tokens(),
                dir,
                Path.Combine(dir, "ca-out"),
                Path.Combine(dir, "ca-err"),
                timeout: null,
                cts.Token,
                tailBytes: 64);
            Assert.True(cancelled.Cancelled);
            Assert.False(cancelled.TimedOut);
            Assert.Null(cancelled.ExitCode);
            Assert.Contains("hello", cancelled.StdoutTail!.Text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static async Task AssertTailLength(string dir, string name, byte[] payload, int limit)
    {
        string source = Path.Combine(dir, name + "-src");
        string stdout = Path.Combine(dir, name + "-stdout");
        string stderr = Path.Combine(dir, name + "-stderr");
        await File.WriteAllBytesAsync(source, payload);
        RunReport report = await CommandRunner.ExecuteAsync(
            Fixtures.CopyFiles(source).Tokens(),
            dir,
            stdout,
            stderr,
            timeout: null,
            CancellationToken.None,
            tailBytes: limit);
        Assert.Equal(payload, await File.ReadAllBytesAsync(stdout));
        Assert.Equal(payload.LongLength, report.StdoutBytes);
        Assert.Equal(0, report.StderrBytes);
        Assert.Equal(limit, report.TailBytes);
        AssertTail(report.StdoutTail, payload, limit);
        AssertTail(report.StderrTail, [], limit);
    }

    private static void AssertTail(TailSegment? segment, byte[] full, int limit)
    {
        Assert.NotNull(segment);
        byte[] expected = full.Length <= limit ? full : full[^limit..];
        Assert.Equal(expected.Length, segment.Bytes);
        Assert.Equal(full.Length > limit, segment.Truncated);
        Assert.Equal(expected.Length == 0 ? "" : Convert.ToBase64String(expected), segment.Base64);
        Assert.Equal(Encoding.UTF8.GetString(expected), segment.Text);
        Assert.Equal(expected, Convert.FromBase64String(segment.Base64.Length == 0 ? "" : segment.Base64));
    }

    private static byte[] Repeat(byte value, int count)
    {
        byte[] buffer = new byte[count];
        Array.Fill(buffer, value);
        return buffer;
    }
}
