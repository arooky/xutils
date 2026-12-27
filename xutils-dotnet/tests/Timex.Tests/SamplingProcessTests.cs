using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Timex;

namespace Timex.Tests;

/// <summary>
/// 真实子进程验收：启动 timex 可执行文件（或 <c>TIMEX_UNDER_TEST</c> 指向的 AOT 产物），
/// 被计时命令是自建 helper。进程内 Console 重定向不代替这里的 stdout。
/// </summary>
public class SamplingProcessTests : IClassFixture<SamplingHelperFixture>
{
    private readonly SamplingHelperFixture _helper;

    public SamplingProcessTests(SamplingHelperFixture helper) => _helper = helper;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DurationBelowOneTick_RejectsBeforeStartingWarmupOrOpeningFiles(bool auto)
    {
        using WorkDir work = WorkDir.Create();
        string[] options = auto ? ["--min-time", "0.00001ms", "--max-runs", "3"] : ["--timeout", "0.00001ms"];
        string output = Path.GetDirectoryName(work.Journal)!;
        CliResult result = TimexProcess.Run(["--json", "--warmup", "1", "--child-output-dir", output,
            .. options, "--", _helper.ExePath, "--journal", work.Journal]);
        Assert.Equal(3, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.Equal("invalid_duration", TimexProcess.Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.False(File.Exists(work.Journal));
        Assert.False(File.Exists(Path.Combine(output, "stdout.bin")));
        Assert.False(File.Exists(Path.Combine(output, "stderr.bin")));
    }

    [Fact]
    public void Stdout_MinTimeStop_ForwardsArguments()
    {
        using WorkDir work = WorkDir.Create();
        CliResult result = TimexProcess.Run(
            "--json", "--no-color", "--min-time", "1ms", "--max-runs", "30", "--",
            _helper.ExePath, "--journal", work.Journal, "--sleep-ms", "40", "--marker", "FORWARD-TOKEN");
        Assert.Equal(0, result.Exit);
        Assert.Equal(1, work.ParentStarts);
        Assert.Contains("FORWARD-TOKEN", File.ReadAllText(work.Journal));

        JsonElement root = TimexProcess.Envelope(result.StdOut);
        Assert.Equal("0.8.0", root.GetProperty("version").GetString());
        Assert.True(root.GetProperty("ok").GetBoolean());
        JsonElement body = root.GetProperty("result");
        Assert.Equal(1, body.GetProperty("runs").GetInt32());
        Assert.Contains("FORWARD-TOKEN", body.GetProperty("command").GetString());
        JsonElement sampling = body.GetProperty("sampling");
        Assert.True(sampling.GetProperty("target_met").GetBoolean());
        Assert.Equal("min_time", sampling.GetProperty("stop_reason").GetString());
        Assert.Equal(30, sampling.GetProperty("max_runs").GetInt32());
    }

    [Fact]
    public void Stdout_MaxRunsStop_IsSuccessWhenTargetMissed()
    {
        using WorkDir work = WorkDir.Create();
        CliResult result = TimexProcess.Run(
            "--json", "--min-time", "30m", "--max-runs", "3", "--",
            _helper.ExePath, "--journal", work.Journal, "--exit-code", "0");
        Assert.Equal(0, result.Exit);
        Assert.Equal(3, work.ParentStarts);
        JsonElement sampling = TimexProcess.Envelope(result.StdOut).GetProperty("result").GetProperty("sampling");
        Assert.False(sampling.GetProperty("target_met").GetBoolean());
        Assert.Equal("max_runs", sampling.GetProperty("stop_reason").GetString());
        Assert.Equal(3, sampling.GetProperty("max_runs").GetInt32());
    }

    [Fact]
    public void Stdout_HumanAndQuiet_ShareTheSamplingResult()
    {
        using WorkDir humanWork = WorkDir.Create();
        CliResult human = TimexProcess.Run(
            "--no-color", "--min-time", "30m", "--max-runs", "2", "--",
            _helper.ExePath, "--journal", humanWork.Journal);
        Assert.Equal(0, human.Exit);
        Assert.Contains("Sampling:", human.StdOut);
        Assert.Contains("target", human.StdOut);
        Assert.Contains("elapsed", human.StdOut);
        Assert.Contains("met", human.StdOut);
        Assert.Contains("max_runs", human.StdOut);
        Assert.DoesNotContain("\"sampling\"", human.StdOut);

        using WorkDir quietWork = WorkDir.Create();
        CliResult quiet = TimexProcess.Run(
            "-q", "--min-time", "30m", "--max-runs", "1", "--",
            _helper.ExePath, "--journal", quietWork.Journal);
        Assert.Equal(0, quiet.Exit);
        Assert.Matches(new Regex(@"^[0-9]+\.[0-9]\n$"), quiet.StdOut.Replace("\r\n", "\n"));
        Assert.DoesNotContain("Sampling:", quiet.StdOut);
    }

    [Fact]
    public void Failures_ConsumeTheBudget_WithoutExtraSuccesses()
    {
        using WorkDir work = WorkDir.Create();
        CliResult result = TimexProcess.Run(
            "--json", "--min-time", "30m", "--max-runs", "2", "--exclude-failures", "--",
            _helper.ExePath, "--journal", work.Journal, "--exit-code", "4");
        Assert.Equal(0, result.Exit);
        Assert.Equal(2, work.ParentStarts);
        JsonElement body = TimexProcess.Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(2, body.GetProperty("runs").GetInt32());
        Assert.Equal(2, body.GetProperty("timings").GetArrayLength());
        Assert.Equal(0, body.GetProperty("statistics").GetProperty("count").GetInt32());
        Assert.Equal(2, body.GetProperty("statistics").GetProperty("nonzero_runs").GetInt32());
        Assert.False(body.GetProperty("sampling").GetProperty("target_met").GetBoolean());
    }

    [Fact]
    public void Warmup_DoesNotCountAsMeasurementRuns()
    {
        using WorkDir work = WorkDir.Create();
        CliResult result = TimexProcess.Run(
            "--json", "--warmup", "2", "--min-time", "30m", "--max-runs", "1", "--",
            _helper.ExePath, "--journal", work.Journal);
        Assert.Equal(0, result.Exit);
        Assert.Equal(3, work.ParentStarts);
        JsonElement body = TimexProcess.Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(1, body.GetProperty("runs").GetInt32());
        Assert.Equal(2, body.GetProperty("warmup_runs").GetInt32());
        Assert.Equal(1, body.GetProperty("timings").GetArrayLength());
    }

    [Fact]
    public void Resources_AreCollectedForTheMeasuredRun()
    {
        using WorkDir work = WorkDir.Create();
        CliResult result = TimexProcess.Run(
            "--json", "--resources", "--min-time", "30m", "--max-runs", "1", "--",
            _helper.ExePath, "--journal", work.Journal, "--sleep-ms", "400");
        Assert.Equal(0, result.Exit);
        Assert.Equal(1, work.ParentStarts);
        JsonElement resources = TimexProcess.Envelope(result.StdOut).GetProperty("result").GetProperty("resources");
        Assert.Equal(JsonValueKind.Object, resources.ValueKind);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(resources.GetProperty("peak_working_set_bytes").GetInt64() > 0);
            Assert.Equal(JsonValueKind.Null, resources.GetProperty("minor_page_faults").ValueKind);
        }
        else if (OperatingSystem.IsLinux())
        {
            // VmHWM 是直接子进程高水位下界，不是进程树同时占用。
            Assert.True(resources.GetProperty("max_rss_bytes").GetInt64() > 0);
            Assert.Equal(JsonValueKind.Number, resources.GetProperty("minor_page_faults").ValueKind);
        }
    }

    [Theory]
    [InlineData("--t11-invalid", false)]
    [InlineData("--t11-invalid", true)]
    [InlineData("--t11-invalid=value", false)]
    [InlineData("--t11-invalid=value", true)]
    [InlineData("-Z", false)]
    [InlineData("-Z", true)]
    public void UnknownOptionBeforeSeparator_IsUsageErrorWithoutStartingHelper(string option, bool json)
    {
        using WorkDir work = WorkDir.Create();
        string[] presentation = json ? ["--json"] : ["--no-color"];
        CliResult result = TimexProcess.Run([.. presentation, option, "--", _helper.ExePath, "--journal", work.Journal]);
        Assert.Equal(ExitCodes.Usage, result.Exit);
        Assert.False(File.Exists(work.Journal));
        if (json)
        {
            Assert.Empty(result.StdErr);
            Assert.Equal("usage_error", TimexProcess.Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
        else
        {
            Assert.Empty(result.StdOut);
            Assert.NotEmpty(result.StdErr);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownChildOption_OnlyForwardedWithSeparator(bool separator)
    {
        using WorkDir work = WorkDir.Create();
        string[] delimiter = separator ? ["--"] : [];
        CliResult result = TimexProcess.Run(["--json", .. delimiter, _helper.ExePath, "--journal", work.Journal, "--t11-invalid"]);
        if (!separator)
        {
            Assert.Equal(2, result.Exit);
            Assert.Equal(0, work.ParentStarts);
            Assert.Equal("usage_error", TimexProcess.Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
            return;
        }
        Assert.Equal(0, result.Exit);
        Assert.Equal(1, work.ParentStarts);
        Assert.Contains("--t11-invalid", File.ReadAllText(work.Journal));
        Assert.True(TimexProcess.Envelope(result.StdOut).GetProperty("ok").GetBoolean());
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--version")]
    public void HelpAndVersion_StillShortCircuitUnknownOptionBeforeSeparator(string action)
    {
        using WorkDir work = WorkDir.Create();
        CliResult result = TimexProcess.Run("--t11-invalid", action, "--", _helper.ExePath, "--journal", work.Journal);
        Assert.Equal(0, result.Exit);
        Assert.False(File.Exists(work.Journal));
    }

    [Fact]
    public void UsageAndInvalidValues_DoNotStartTheHelper()
    {
        using WorkDir missing = WorkDir.Create();
        CliResult pair = TimexProcess.Run(
            "--min-time", "1s", "--", _helper.ExePath, "--journal", missing.Journal);
        Assert.Equal(2, pair.Exit);
        Assert.False(File.Exists(missing.Journal));

        using WorkDir invalid = WorkDir.Create();
        CliResult runs = TimexProcess.Run(
            "--json", "--min-time", "1s", "--max-runs", "0", "--",
            _helper.ExePath, "--journal", invalid.Journal);
        Assert.Equal(3, runs.Exit);
        Assert.Equal("invalid_max_runs", TimexProcess.Envelope(runs.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.False(File.Exists(invalid.Journal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Timeout_LeavesNoHelperChild(bool discard)
    {
        using WorkDir work = WorkDir.Create();
        string[] options = discard ? ["--discard-child-output"] : [];
        CliResult result = TimexProcess.Run([
            "--json", .. options, "--timeout", "2s", "--min-time", "30s", "--max-runs", "4", "--",
            _helper.ExePath,
            "--journal", work.Journal,
            "--sleep-ms", "30000",
            "--spawn-child-ms", "30000",
            "--child-pid", work.ChildPid,
            "--child-journal", work.ChildJournal]);
        Assert.Equal(124, result.Exit);
        using var doc = JsonDocument.Parse(result.StdOut);
        Assert.Equal("timeout", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(1, work.ParentStarts);
        Assert.True(File.Exists(work.ChildPid));
        int pid = int.Parse(File.ReadAllText(work.ChildPid).Trim(), CultureInfo.InvariantCulture);
        Assert.True(ProcessTree.WaitUntilDead(pid, TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelToken_LeavesNoHelperChild_AndDoesNotStartNextRun(bool capture)
    {
        using WorkDir work = WorkDir.Create();
        using ChildOutput? output = capture ? ChildOutput.Create(work.Root) : null;
        using var cts = new CancellationTokenSource();
        Task watch = Task.Run(() =>
        {
            if (ProcessTree.WaitForFile(work.ChildPid, TimeSpan.FromSeconds(8)))
            {
                cts.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommandTimer.ExecuteAsync(
            _helper.ExePath,
            [
                "--journal", work.Journal,
                "--sleep-ms", "20000",
                "--spawn-child-ms", "20000",
                "--child-pid", work.ChildPid,
                "--child-journal", work.ChildJournal,
            ],
            runs: 1, warmup: 0, timeout: null, cts.Token,
            sampling: new SamplingBudget(60_000, 5), childOutput: output));
        await watch;
        Assert.Equal(1, work.ParentStarts);
        int pid = int.Parse(File.ReadAllText(work.ChildPid).Trim(), CultureInfo.InvariantCulture);
        Assert.True(ProcessTree.WaitUntilDead(pid, TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelSignal_OnRealTimex_LeavesNoHelperChild(bool capture)
    {
        using WorkDir work = WorkDir.Create();
        string[] options = capture ? ["--child-output-dir", work.Root] : [];
        string[] args =
        [
            .. options, "--min-time", "30s", "--max-runs", "4", "--",
            _helper.ExePath,
            "--journal", work.Journal,
            "--sleep-ms", "20000",
            "--spawn-child-ms", "20000",
            "--child-pid", work.ChildPid,
            "--child-journal", work.ChildJournal,
        ];
        using CancelLaunch timex = ProcessTree.StartForCancel(TimexProcess.Executable, args);
        try
        {
            Assert.True(ProcessTree.WaitForFile(work.ChildPid, TimeSpan.FromSeconds(8)));
            ProcessTree.RequestCancel(timex.Id);
            Assert.True(timex.WaitForExit(10_000), "timex 未在取消后退出");
            int exit = timex.ExitCode;
            if (OperatingSystem.IsWindows())
            {
                // 新进程组上的 Ctrl+Break 会让运行时以 STATUS_CONTROL_C_EXIT 结束进程。
                // 托管取消路径仍返回 1，由 CancelToken_LeavesNoHelperChild 覆盖。
                Assert.True(exit is 1 or unchecked((int)0xC000013A), $"取消后的退出码为 {exit}");
            }
            else
            {
                Assert.Equal(1, exit);
            }

            Assert.Equal(1, work.ParentStarts);
            int pid = int.Parse(File.ReadAllText(work.ChildPid).Trim(), CultureInfo.InvariantCulture);
            Assert.True(ProcessTree.WaitUntilDead(pid, TimeSpan.FromSeconds(5)), $"子进程 {pid} 仍在运行");
        }
        finally
        {
            timex.Kill();
        }
    }
}

public sealed class SamplingHelperFixture : IDisposable
{
    private readonly string _root;
    private readonly string _output;
    private readonly string _intermediate;
    private readonly string _source;

    public SamplingHelperFixture()
    {
        string project = FindProject();
        _root = Directory.CreateTempSubdirectory("timex-helper-fixture-").FullName;
        _output = Path.Combine(_root, "out");
        _intermediate = Path.Combine(_root, "obj");
        _source = Path.Combine(_root, "source");
        try
        {
            Directory.CreateDirectory(_output);
            Directory.CreateDirectory(_intermediate);
            // 在私有源码目录构建，避免切换BaseIntermediateOutputPath后把原项目已有obj源码再次编译。
            string source = _source;
            Directory.CreateDirectory(source);
            string originalDirectory = Path.GetDirectoryName(project)!;
            File.Copy(project, Path.Combine(source, Path.GetFileName(project)));
            File.Copy(Path.Combine(originalDirectory, "Program.cs"), Path.Combine(source, "Program.cs"));
            string dotnetRoot = Directory.GetParent(originalDirectory)!.Parent!.FullName;
            File.Copy(Path.Combine(dotnetRoot, "Directory.Build.props"), Path.Combine(source, "Directory.Build.props"));
            project = Path.Combine(source, Path.GetFileName(project));
            string intermediate = _intermediate.Replace('\\', '/').TrimEnd('/') + "/";
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new System.Text.UTF8Encoding(false),
                StandardErrorEncoding = new System.Text.UTF8Encoding(false),
            };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(project);
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("Release");
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add(_output);
            start.ArgumentList.Add($"-p:BaseIntermediateOutputPath={intermediate}");
            start.ArgumentList.Add("-p:UseSharedCompilation=false");
            start.ArgumentList.Add("--nologo");
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("dotnet 未能启动");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                throw new InvalidOperationException("helper构建超时。" + stdoutTask.GetAwaiter().GetResult() + stderrTask.GetAwaiter().GetResult());
            }
            string stdout = stdoutTask.GetAwaiter().GetResult();
            string stderr = stderrTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"helper 构建失败，退出码 {process.ExitCode}{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
            }

            ExePath = Path.Combine(_output, OperatingSystem.IsWindows() ? "timex-sampling-helper.exe" : "timex-sampling-helper");
            if (!File.Exists(ExePath))
            {
                throw new FileNotFoundException("找不到 helper 可执行文件", ExePath);
            }
        }
        catch
        {
            TryDelete(_root);
            throw;
        }
    }

    internal string ExePath { get; }

    public void Dispose()
    {
        TryDelete(_root);
    }

    private static string FindProject()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "Timex.SamplingHelper", "TimexSamplingHelper.csproj");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到 TimexSamplingHelper.csproj", AppContext.BaseDirectory);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // 测试进程刚退出时文件可能仍被占用；残留在临时目录，不跟随链接清理别处。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal readonly record struct CliResult(int Exit, string StdOut, string StdErr);

internal static class TimexProcess
{
    internal static string Executable { get; } = Resolve();

    internal static CliResult Run(params string[] args)
    {
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("timex 未能启动");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            ProcessTree.KillIfAlive(process);
            throw new TimeoutException("timex 超过 30s 未退出");
        }

        return new CliResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    internal static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private static string Resolve()
    {
        string? overridePath = Environment.GetEnvironmentVariable("TIMEX_UNDER_TEST");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath);
        }

        string? dir = Path.GetDirectoryName(typeof(CommandTimer).Assembly.Location);
        string exe = Path.Combine(dir ?? "", OperatingSystem.IsWindows() ? "timex.exe" : "timex");
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("找不到 timex 可执行文件", exe);
        }

        return exe;
    }
}

internal sealed class WorkDir : IDisposable
{
    private WorkDir(string root)
    {
        Root = root;
        Directory.CreateDirectory(root);
    }

    internal string Root { get; }
    internal string Journal => Path.Combine(Root, "parent.log");
    internal string ChildJournal => Path.Combine(Root, "child.log");
    internal string ChildPid => Path.Combine(Root, "child.pid");
    internal int ParentStarts => Count(Journal);

    internal static WorkDir Create()
        => new(Path.Combine(Path.GetTempPath(), "timex-sampling-" + Guid.NewGuid().ToString("N")));

    public void Dispose()
    {
        if (File.Exists(ChildPid)
            && int.TryParse(File.ReadAllText(ChildPid).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
        {
            ProcessTree.KillPid(pid);
        }

        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static int Count(string path)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        return File.ReadAllLines(path).Count(line => line.Length > 0);
    }
}

internal static class ProcessTree
{
    internal static bool WaitForFile(string path, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                return true;
            }

            Thread.Sleep(20);
        }

        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    internal static bool WaitUntilDead(int pid, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (!IsAlive(pid))
            {
                return true;
            }

            Thread.Sleep(30);
        }

        return !IsAlive(pid);
    }

    internal static void KillIfAlive(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    internal static void KillPid(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    internal static CancelLaunch StartForCancel(string fileName, IReadOnlyList<string> args)
    {
        if (OperatingSystem.IsWindows())
        {
            (IntPtr handle, int pid) = WindowsCancel.Start(fileName, args);
            return CancelLaunch.FromHandle(handle, pid);
        }

        var start = new ProcessStartInfo(fileName) { UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        Process process = Process.Start(start) ?? throw new InvalidOperationException("timex 未能启动");
        return CancelLaunch.FromProcess(process);
    }

    internal static void RequestCancel(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsCancel.SendBreak(pid);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            if (LinuxKill(pid, SigInt) != 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return;
        }

        throw new PlatformNotSupportedException("macOS 未实跑取消信号");
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private const int SigInt = 2;

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int LinuxKill(int pid, int sig);
}

/// <summary>可等待退出码的 timex 进程。Windows 上保留 CreateProcess 句柄，因为 GetProcessById 读不到退出码。</summary>
internal sealed class CancelLaunch : IDisposable
{
    private readonly Process? _process;
    private IntPtr _handle;

    private CancelLaunch(Process? process, IntPtr handle, int id)
    {
        _process = process;
        _handle = handle;
        Id = id;
    }

    internal int Id { get; }

    internal static CancelLaunch FromProcess(Process process) => new(process, IntPtr.Zero, process.Id);

    internal static CancelLaunch FromHandle(IntPtr handle, int pid) => new(null, handle, pid);

    internal bool WaitForExit(int milliseconds)
    {
        if (_process is not null)
        {
            return _process.WaitForExit(milliseconds);
        }

        return WaitForSingleObject(_handle, (uint)milliseconds) == 0;
    }

    internal int ExitCode
    {
        get
        {
            if (_process is not null)
            {
                return _process.ExitCode;
            }

            if (!GetExitCodeProcess(_handle, out uint code))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return unchecked((int)code);
        }
    }

    internal void Kill() => ProcessTree.KillPid(Id);

    public void Dispose()
    {
        _process?.Dispose();
        if (_handle != IntPtr.Zero)
        {
            CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr handle, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}

internal static class WindowsCancel
{
    internal static (IntPtr Handle, int Pid) Start(string fileName, IReadOnlyList<string> args)
    {
        var command = new StringBuilder();
        command.Append(Quote(fileName));
        foreach (string arg in args)
        {
            command.Append(' ');
            command.Append(Quote(arg));
        }

        var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
        if (!CreateProcessW(
                fileName, command, IntPtr.Zero, IntPtr.Zero, false, CreateNewProcessGroup,
                IntPtr.Zero, null, ref startup, out ProcessInformation info))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        CloseHandle(info.hThread);
        return (info.hProcess, info.dwProcessId);
    }

    internal static void SendBreak(int pid)
    {
        if (!GenerateConsoleCtrlEvent(CtrlBreakEvent, (uint)pid))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static string Quote(string value)
    {
        var builder = new StringBuilder();
        builder.Append('"');
        int slashes = 0;
        foreach (char ch in value)
        {
            if (ch == '\\')
            {
                slashes++;
                continue;
            }

            if (ch == '"')
            {
                builder.Append('\\', (slashes * 2) + 1);
                builder.Append('"');
                slashes = 0;
                continue;
            }

            if (slashes > 0)
            {
                builder.Append('\\', slashes);
                slashes = 0;
            }

            builder.Append(ch);
        }

        if (slashes > 0)
        {
            builder.Append('\\', slashes * 2);
        }

        builder.Append('"');
        return builder.ToString();
    }

    private const uint CreateNewProcessGroup = 0x00000200;
    private const uint CtrlBreakEvent = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
    private static extern bool CreateProcessW(
        string lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);
}
