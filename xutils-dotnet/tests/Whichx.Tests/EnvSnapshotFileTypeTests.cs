using System.Diagnostics;
using System.Text.Json;
using Whichx;

using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

public class EnvSnapshotFileTypeTests
{
    private const int ProcessTimeoutMs = 5_000;

    [UnixOnlyFact]
    public void ResolveAndPath_NonRegularEnvFiles_Exit3WithoutBlocking()
    {
        string root = Directory.CreateTempSubdirectory("whichx-env-type-").FullName;
        string fifo = Path.Combine(root, "env.fifo");
        string fifoLink = Path.Combine(root, "env-link");
        string regular = Path.Combine(root, "env.json");
        string regularLink = Path.Combine(root, "env-regular-link");
        string bin = Path.Combine(root, "bin");
        try
        {
            Directory.CreateDirectory(bin);
            TempPath.Exe(bin, ExeName("tool"));
            File.WriteAllText(regular, $$"""{"path":"{{J(bin)}}","pathext":"{{TestPathExt}}"}""");
            CreateFifo(fifo);
            File.CreateSymbolicLink(fifoLink, fifo);
            File.CreateSymbolicLink(regularLink, regular);

            AssertProcessExit(ExitCodes.Ok, RunBounded(bin, "resolve", "tool", "--env", regularLink, "--json"));
            AssertProcessExit(ExitCodes.Ok, RunBounded(bin, "path", "--env", regularLink, "--json"));

            foreach (string target in new[] { fifo, fifoLink, "/dev/null" })
            {
                AssertInvalidEnvFile(RunBounded(bin, "resolve", "tool", "--env", target, "--json"));
                AssertInvalidEnvFile(RunBounded(bin, "path", "--env", target, "--json"));
            }
        }
        finally
        {
            TryDeleteFile(fifoLink);
            TryDeleteFile(regularLink);
            TryDeleteFile(fifo);
            TryDeleteFile(regular);
            TryDeleteFile(Path.Combine(bin, ExeName("tool")));
            TryDeleteDirectory(bin);
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void ResolveAndPath_RegularMissingDirectoryAndInvalidEncoding_PreserveContract()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin");
        TempPath.Exe(bin, ExeName("tool"));
        string regular = Path.Combine(temp.Root, "env.json");
        string invalid = Path.Combine(temp.Root, "invalid.json");
        string missing = Path.Combine(temp.Root, "missing.json");
        string directory = temp.Dir("env-dir");
        File.WriteAllText(regular, $$"""{"path":"{{J(bin)}}","pathext":"{{TestPathExt}}"}""");
        File.WriteAllBytes(invalid, [0xFF]);

        Assert.Equal(ExitCodes.Ok, Run(null, bin, TestPathExt, "resolve", "tool", "--env", regular).Exit);
        Assert.Equal(ExitCodes.Ok, Run(null, bin, TestPathExt, "path", "--env", regular).Exit);

        foreach (string target in new[] { missing, directory })
        {
            AssertEnvError(Run(null, bin, TestPathExt, "resolve", "tool", "--env", target, "--json"), ExitCodes.NotFound, "env_file_not_found");
            AssertEnvError(Run(null, bin, TestPathExt, "path", "--env", target, "--json"), ExitCodes.NotFound, "env_file_not_found");
        }

        AssertInvalidEnvFile(Run(null, bin, TestPathExt, "resolve", "tool", "--env", invalid, "--json"));
        AssertInvalidEnvFile(Run(null, bin, TestPathExt, "path", "--env", invalid, "--json"));
    }

    [Fact]
    public void ResolveAndPath_EmptyEnvArgument_Exit4WithoutException()
    {
        // ArgumentList 才能把精确空字符串送进进程；shell 会吞掉 ""。
        AssertNoProbeLeak(RunBounded(".", "path", "--env", "", "--no-color"), json: false, command: "path");
        AssertNoProbeLeak(RunBounded(".", "path", "--env", "", "--json", "--no-color"), json: true, command: "path");
        AssertNoProbeLeak(
            RunBounded(".", "resolve", "not-a-real-command", "--env", "", "--no-color"),
            json: false,
            command: "resolve");
        AssertNoProbeLeak(
            RunBounded(".", "resolve", "not-a-real-command", "--env", "", "--json", "--no-color"),
            json: true,
            command: "resolve");
    }

    [WindowsOnlyFact]
    public void ResolveAndPath_WindowsIllegalEnvPath_Exit4WithoutException()
    {
        // '|' 能经 argv 传入。GetFullPath 接受它，CreateFile 返回 ERROR_INVALID_NAME。
        const string illegal = "env|snap.json";
        AssertNoProbeLeak(RunBounded(".", "path", "--env", illegal, "--no-color"), json: false, command: "path");
        AssertNoProbeLeak(RunBounded(".", "path", "--env", illegal, "--json", "--no-color"), json: true, command: "path");
        AssertNoProbeLeak(
            RunBounded(".", "resolve", "not-a-real-command", "--env", illegal, "--no-color"),
            json: false,
            command: "resolve");
        AssertNoProbeLeak(
            RunBounded(".", "resolve", "not-a-real-command", "--env", illegal, "--json", "--no-color"),
            json: true,
            command: "resolve");
    }

    [UnixOnlyFact]
    public void ResolveAndPath_UnixOverlongEnvComponent_Exit4WithoutException()
    {
        // 单个路径分量超过 NAME_MAX。stat 返回 ENAMETOOLONG，不能当成普通缺失文件用阻塞读取验证。
        string root = Directory.CreateTempSubdirectory("whichx-env-long-").FullName;
        try
        {
            string illegal = Path.Combine(root, new string('a', 256));
            AssertNoProbeLeak(RunBounded(".", "path", "--env", illegal, "--json", "--no-color"), json: true, command: "path");
            AssertNoProbeLeak(
                RunBounded(".", "resolve", "not-a-real-command", "--env", illegal, "--json", "--no-color"),
                json: true,
                command: "resolve");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Resolve_RelativePath_UsesStableChildDirectory()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin");
        string executable = TempPath.Exe(bin, ExeName("tool"));
        string relative = Path.GetRelativePath(AppContext.BaseDirectory, bin);
        CliResult result = RunBounded(relative, "resolve", "tool", "--json");
        AssertProcessExit(ExitCodes.Ok, result);
        Assert.Empty(result.StdErr);
        using JsonDocument document = JsonDocument.Parse(result.StdOut);
        Assert.Equal(executable, document.RootElement.GetProperty("result").GetProperty("selected").GetString());
    }

    private static void AssertProcessExit(int expected, CliResult result)
        => Assert.True(result.Exit == expected,
            $"期望退出 {expected}，实际 {result.Exit}\nstdout:\n{result.StdOut}\nstderr:\n{result.StdErr}");

    private static void AssertInvalidEnvFile(CliResult result)
        => AssertEnvError(result, ExitCodes.InvalidInput, "invalid_env_file");

    private static void AssertEnvError(CliResult result, int exit, string code)
    {
        AssertProcessExit(exit, result);
        Assert.Equal("", result.StdErr);
        using JsonDocument document = JsonDocument.Parse(result.StdOut);
        JsonElement root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal(code, root.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
    }

    private static void AssertNoProbeLeak(CliResult result, bool json, string command)
    {
        AssertProcessExit(ExitCodes.NotFound, result);
        string combined = result.StdOut + result.StdErr;
        Assert.DoesNotContain("ArgumentException", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("PathTooLongException", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("at Whichx", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("GetFullPath", combined, StringComparison.Ordinal);
        if (json)
        {
            Assert.Equal("", result.StdErr);
            Assert.False(string.IsNullOrWhiteSpace(result.StdOut));
            using JsonDocument document = JsonDocument.Parse(result.StdOut);
            JsonElement root = document.RootElement;
            Assert.Equal("whichx", root.GetProperty("tool").GetString());
            Assert.Equal("0.7.2", root.GetProperty("version").GetString());
            Assert.Equal(command, root.GetProperty("command").GetString());
            Assert.False(root.GetProperty("ok").GetBoolean());
            Assert.Equal("env_file_not_found", root.GetProperty("error").GetProperty("code").GetString());
            Assert.Contains("env snapshot file not found", root.GetProperty("error").GetProperty("message").GetString());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
            return;
        }

        Assert.Equal("", result.StdOut);
        Assert.Contains("whichx:", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("env snapshot file not found", result.StdErr, StringComparison.Ordinal);
    }

    private static void CreateFifo(string path)
    {
        // 其他用例会在进程内临时替换 PATH。裸命令名会落到那份临时 PATH 上，所以这里用绝对路径。
        var start = new ProcessStartInfo(ResolveMkfifo())
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add("600");
        start.ArgumentList.Add(path);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 mkfifo");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(ProcessTimeoutMs))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(ProcessTimeoutMs);
            throw new TimeoutException("mkfifo 超时，已终止进程树");
        }

        if (!Task.WaitAll([stdout, stderr], ProcessTimeoutMs))
        {
            throw new TimeoutException("mkfifo 输出未在期限内排空");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"mkfifo 失败：{stderr.Result}");
        }
    }

    private static string ResolveMkfifo()
    {
        foreach (string candidate in new[] { "/usr/bin/mkfifo", "/bin/mkfifo" })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "mkfifo";
    }

    private static CliResult RunBounded(string path, params string[] args)
    {
        var start = new ProcessStartInfo(WhichxExe())
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["PATH"] = path;
        start.Environment["PATHEXT"] = TestPathExt;
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 whichx");
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        bool exited = process.WaitForExit(ProcessTimeoutMs);
        if (!exited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(ProcessTimeoutMs);
        }

        if (!Task.WaitAll([stdout, stderr], ProcessTimeoutMs))
        {
            throw new TimeoutException("whichx 输出未在期限内排空");
        }

        if (!exited)
        {
            throw new TimeoutException("whichx 在期限内未退出，已终止进程树");
        }

        return new CliResult(
            process.ExitCode,
            stdout.Result.ReplaceLineEndings("\n"),
            stderr.Result.ReplaceLineEndings("\n"));
    }

    private static string WhichxExe()
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
        string config = baseDir.Parent!.Name;
        string file = OperatingSystem.IsWindows() ? "whichx.exe" : "whichx";
        string exe = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Whichx", "bin", config, "net10.0", file));
        Assert.True(File.Exists(exe), $"找不到 whichx 可执行文件：{exe}");
        return exe;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
