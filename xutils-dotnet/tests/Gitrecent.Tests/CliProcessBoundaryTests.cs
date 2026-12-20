using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Gitrecent.Tests;

/// <summary>
/// 子进程边界：ArgumentList、非交互环境、超时分类。
/// 替身 git.exe 只证明本工具怎么 spawn；路径语义仍由真实 git 用例覆盖。
/// </summary>
public partial class CliTests
{
    [Fact]
    public void ChildProcess_PassesArgvAndNonInteractiveEnv()
    {
        PreparedGitStub stub = EnsureGitStub();
        string dump = Path.Combine(Path.GetTempPath(), "gitrecent-stub-dump-" + Guid.NewGuid().ToString("N"));
        string repo = Directory.CreateTempSubdirectory("gitrecent-stub-repo-").FullName;
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        string? oldRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        string? oldDump = Environment.GetEnvironmentVariable("GITRECENT_STUB_DUMP");
        string? oldMode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
        string? oldSentinel = Environment.GetEnvironmentVariable("GITRECENT_SENTINEL");
        try
        {
            Environment.SetEnvironmentVariable("PATH", stub.Directory + Path.PathSeparator + oldPath);
            if (stub.DotnetRoot is not null)
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", stub.DotnetRoot);
            }
            Environment.SetEnvironmentVariable("GITRECENT_STUB_DUMP", dump);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", "protocol");
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", Sentinel);
            CliResult r = Run(
                "--json", "--limit", "3", "--since", "2 weeks ago", "--author", "Ada Lovelace",
                repo, "--", "my file.txt");
            Assert.Equal(0, r.Exit);
            Assert.Equal("", r.StdErr);
            Assert.DoesNotContain(Sentinel, r.StdOut);
            JsonElement commit = Envelope(r.StdOut).GetProperty("result").GetProperty("commits")[0];
            Assert.Equal("hello", commit.GetProperty("subject").GetString());
            Assert.Equal("Ada Lovelace", commit.GetProperty("author_name").GetString());
            Assert.Equal("readme.txt", commit.GetProperty("files")[0].GetString());
            Assert.Equal("2 weeks ago", Envelope(r.StdOut).GetProperty("result").GetProperty("since").GetString());
            Assert.Equal("my file.txt", Envelope(r.StdOut).GetProperty("result").GetProperty("paths")[0].GetString());

            Assert.True(File.Exists(dump));
            string[][] records = File.ReadAllLines(dump).Select(ParseStubRecord).ToArray();
            Assert.NotEmpty(records);
            foreach (string[] record in records)
            {
                Assert.Equal("0", record[0]);
                Assert.Equal("0", record[1]);
                Assert.Equal("Never", record[2]);
            }
            string[] log = records.First(row => row.Skip(4).Contains("log", StringComparer.Ordinal));
            string[] args = log.Skip(4).ToArray();
            AssertContiguous(args, "-c", "core.quotepath=false");
            AssertContiguous(args, "-c", "i18n.logOutputEncoding=utf-8");
            Assert.Contains("--since=2 weeks ago", args);
            Assert.Contains("--author=Ada Lovelace", args);
            AssertContiguous(args, "-n", "3");
            AssertContiguous(args, "--", "my file.txt");
            Assert.Contains("%x00", args.First(a => a.StartsWith("--pretty=format:", StringComparison.Ordinal)));
            Assert.DoesNotContain(Sentinel, string.Join("\n", args));

            var staged = RunInCwd(repo, "--staged", "--files-only", "-0", "--", "--literal");
            Assert.Equal(new CliResult(0, "file\0", ""), staged);
            var untracked = RunInCwd(repo, "--untracked", "--files-only", "-0");
            Assert.Equal(5, untracked.Exit);
            Assert.Empty(untracked.StdOut);
            Assert.Contains("permission denied", untracked.StdErr);
            string[][] queries = File.ReadAllLines(dump).Select(ParseStubRecord)
                .Where(row => row.Contains("diff") || row.Contains("ls-files")).ToArray();
            Assert.Equal(2, queries.Length);
            foreach (string[] row in queries)
            {
                Assert.Equal("0", row[1]);
                AssertContiguous(row, "-c", "diff.autoRefreshIndex=false", "-c", "core.fsmonitor=false");
            }
            AssertContiguous(queries[0], "diff", "--cached", "--name-status", "-z", "--no-ext-diff",
                "--no-textconv", "--no-color", "--no-renames", new string('a', 40), "--", "--literal");
            AssertContiguous(queries[1], "ls-files", "--others", "--exclude-standard", "-z", "--");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("DOTNET_ROOT", oldRoot);
            Environment.SetEnvironmentVariable("GITRECENT_STUB_DUMP", oldDump);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", oldMode);
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", oldSentinel);
            if (File.Exists(dump))
            {
                File.Delete(dump);
            }
            try { Directory.Delete(repo, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ChildProcess_TimeoutIs124()
    {
        PreparedGitStub stub = EnsureGitStub();
        string repo = Directory.CreateTempSubdirectory("gitrecent-stub-timeout-").FullName;
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        string? oldRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        string? oldMode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
        string? oldSentinel = Environment.GetEnvironmentVariable("GITRECENT_SENTINEL");
        int oldTimeout = Gitrecent.GitProcess.TimeoutMs;
        try
        {
            Gitrecent.GitProcess.TimeoutMs = 400;
            Environment.SetEnvironmentVariable("PATH", stub.Directory + Path.PathSeparator + oldPath);
            if (stub.DotnetRoot is not null)
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", stub.DotnetRoot);
            }
            Environment.SetEnvironmentVariable("GITRECENT_STUB", "sleep");
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", Sentinel);

            CliResult json = Run("--json", repo);
            Assert.Equal(124, json.Exit);
            Assert.Equal("", json.StdErr);
            Assert.DoesNotContain(Sentinel, json.StdOut);
            JsonElement env = Envelope(json.StdOut);
            Assert.False(env.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
            Assert.Equal("timeout", env.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal("git command timed out after 30s", env.GetProperty("error").GetProperty("message").GetString());

            CliResult human = Run("--no-color", repo);
            Assert.Equal(124, human.Exit);
            Assert.Equal("", human.StdOut);
            Assert.Equal("gitrecent: git command timed out after 30s\nGit查询超过30秒；请缩小提交范围或路径后重试。\n", human.StdErr);
            Assert.DoesNotContain(Sentinel, human.StdErr);
        }
        finally
        {
            Gitrecent.GitProcess.TimeoutMs = oldTimeout;
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("DOTNET_ROOT", oldRoot);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", oldMode);
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", oldSentinel);
            try { Directory.Delete(repo, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ChildProcess_RangePassesOnlyVerifiedOids()
    {
        PreparedGitStub stub = EnsureGitStub();
        string dump = Path.Combine(Path.GetTempPath(), "gitrecent-stub-dump-" + Guid.NewGuid().ToString("N"));
        string repo = Directory.CreateTempSubdirectory("gitrecent-stub-range-").FullName;
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        string? oldRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        string? oldDump = Environment.GetEnvironmentVariable("GITRECENT_STUB_DUMP");
        string? oldMode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
        try
        {
            Environment.SetEnvironmentVariable("PATH", stub.Directory + Path.PathSeparator + oldPath);
            if (stub.DotnetRoot is not null)
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", stub.DotnetRoot);
            }
            Environment.SetEnvironmentVariable("GITRECENT_STUB_DUMP", dump);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", "protocol");
            CliResult r = Run("--json", "--range", "base..topic", repo);
            Assert.Equal(0, r.Exit);
            JsonElement result = Envelope(r.StdOut).GetProperty("result");
            Assert.Equal(JsonValueKind.Null, result.GetProperty("limit").ValueKind);
            Assert.Equal("base..topic", result.GetProperty("range").GetProperty("expression").GetString());
            Assert.False(result.GetProperty("range").GetProperty("truncated").GetBoolean());
            string oid = new string('a', 40);
            Assert.Equal(oid, result.GetProperty("range").GetProperty("from_sha").GetString());
            Assert.Equal(oid, result.GetProperty("range").GetProperty("to_sha").GetString());

            string[][] records = File.ReadAllLines(dump).Select(ParseStubRecord).ToArray();
            string[] from = records.First(row => row.Skip(4).Contains("base^{commit}", StringComparer.Ordinal));
            string[] to = records.First(row => row.Skip(4).Contains("topic^{commit}", StringComparer.Ordinal));
            Assert.Contains("--end-of-options", from.Skip(4));
            Assert.Contains("--verify", from.Skip(4));
            Assert.Contains("--end-of-options", to.Skip(4));
            string[] log = records.First(row => row.Skip(4).Contains("log", StringComparer.Ordinal));
            string[] args = log.Skip(4).ToArray();
            AssertContiguous(args, "-n", (GitLogParser.DefaultMaxRangeCommits + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            AssertContiguous(args, oid, "--not", oid);
            Assert.DoesNotContain("base..topic", args);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("DOTNET_ROOT", oldRoot);
            Environment.SetEnvironmentVariable("GITRECENT_STUB_DUMP", oldDump);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", oldMode);
            if (File.Exists(dump))
            {
                File.Delete(dump);
            }
            try { Directory.Delete(repo, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ChildProcess_RangeLogTimeoutIs124()
    {
        PreparedGitStub stub = EnsureGitStub();
        string repo = Directory.CreateTempSubdirectory("gitrecent-stub-range-timeout-").FullName;
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        string? oldRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        string? oldMode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
        int oldTimeout = Gitrecent.GitProcess.TimeoutMs;
        try
        {
            Gitrecent.GitProcess.TimeoutMs = 400;
            Environment.SetEnvironmentVariable("PATH", stub.Directory + Path.PathSeparator + oldPath);
            if (stub.DotnetRoot is not null)
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", stub.DotnetRoot);
            }
            Environment.SetEnvironmentVariable("GITRECENT_STUB", "sleep-log");
            CliResult json = Run("--json", "--range", "base..topic", repo);
            Assert.Equal(124, json.Exit);
            Assert.Equal("", json.StdErr);
            JsonElement env = Envelope(json.StdOut);
            Assert.False(env.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
            Assert.Equal("timeout", env.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            Gitrecent.GitProcess.TimeoutMs = oldTimeout;
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("DOTNET_ROOT", oldRoot);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", oldMode);
            try { Directory.Delete(repo, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ChildProcess_RangeOutputCapKillsFloodBeforeReadToEnd()
    {
        PreparedGitStub stub = EnsureGitStub();
        string progress = Path.Combine(Path.GetTempPath(), "gitrecent-stub-progress-" + Guid.NewGuid().ToString("N"));
        string repo = Directory.CreateTempSubdirectory("gitrecent-stub-flood-").FullName;
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        string? oldRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        string? oldMode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
        string? oldProgress = Environment.GetEnvironmentVariable("GITRECENT_STUB_PROGRESS");
        int oldCap = Gitrecent.GitProcess.MaxRangeOutputBytes;
        try
        {
            Gitrecent.GitProcess.MaxRangeOutputBytes = 32 * 1024;
            Environment.SetEnvironmentVariable("PATH", stub.Directory + Path.PathSeparator + oldPath);
            if (stub.DotnetRoot is not null)
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", stub.DotnetRoot);
            }
            Environment.SetEnvironmentVariable("GITRECENT_STUB", "flood");
            Environment.SetEnvironmentVariable("GITRECENT_STUB_PROGRESS", progress);
            CliResult json = Run("--json", "--range", "base..topic", repo);
            Assert.Equal(ExitCodes.InvalidInput, json.Exit);
            Assert.Equal("", json.StdErr);
            JsonElement env = Envelope(json.StdOut);
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
            Assert.Equal("range_too_large", env.GetProperty("error").GetProperty("code").GetString());
            Assert.True(File.Exists(progress));
            int written = int.Parse(File.ReadAllText(progress).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(written > 0);
            Assert.True(written < 256 * 4096);
        }
        finally
        {
            Gitrecent.GitProcess.MaxRangeOutputBytes = oldCap;
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("DOTNET_ROOT", oldRoot);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", oldMode);
            Environment.SetEnvironmentVariable("GITRECENT_STUB_PROGRESS", oldProgress);
            if (File.Exists(progress))
            {
                File.Delete(progress);
            }
            if (File.Exists(progress + ".next"))
            {
                File.Delete(progress + ".next");
            }
            try { Directory.Delete(repo, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string[] ParseStubRecord(string record)
    {
        string[] parts = record.Split('\x1e');
        int n = int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(4 + n, parts.Length);
        return parts;
    }

    private readonly record struct PreparedGitStub(string Directory, string? DotnetRoot);

    private static string GitStubFileName => OperatingSystem.IsWindows() ? "git.exe" : "git";

    private static PreparedGitStub EnsureGitStub()
    {
        string root = Path.Combine(Path.GetTempPath(), "gitrecent-git-stub");
        string exe = Path.Combine(root, "out", GitStubFileName);
        string stampPath = Path.Combine(root, "stamp.txt");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(StubSource + GitStubFileName)));
        if (!(File.Exists(exe) && File.Exists(stampPath) && File.ReadAllText(stampPath) == hash))
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "gitstub.csproj"), StubProject);
            File.WriteAllText(Path.Combine(root, "Program.cs"), StubSource);
            var psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = root,
            };
            psi.ArgumentList.Add("publish");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("Release");
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(Path.Combine(root, "out"));
            psi.ArgumentList.Add("--nologo");
            using var process = new Process { StartInfo = psi };
            process.Start();
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(90_000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                FailStub("编译 git 替身超时，子进程环境与超时分类未验证");
            }
            string stdout = stdoutTask.GetAwaiter().GetResult();
            string stderr = stderrTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0 || !File.Exists(exe))
            {
                FailStub("无法编译 git 替身，子进程环境与超时分类未验证: " + FirstLine(stderr + stdout));
            }
            File.WriteAllText(stampPath, hash);
        }

        return new PreparedGitStub(Path.GetDirectoryName(exe)!, ResolveStubDotnetRoot(exe));
    }

    /// <summary>
    /// 框架依赖的 apphost 在非默认安装位置找不到运行时时，返回当前进程运行时所属的安装根。
    /// 已能启动则返回 null，不改环境。探测只作用在替身子进程上。
    /// </summary>
    private static string? ResolveStubDotnetRoot(string exe)
    {
        if (StubHostStarts(exe, null))
        {
            return null;
        }

        string? root = CurrentProcessDotnetRoot();
        if (root is not null && StubHostStarts(exe, root))
        {
            return root;
        }

        FailStub("git 替身 apphost 找不到 dotnet 运行时，子进程环境与超时分类未验证");
        return null;
    }

    private static bool StubHostStarts(string exe, string? dotnetRoot)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (dotnetRoot is not null)
        {
            psi.Environment["DOTNET_ROOT"] = dotnetRoot;
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or System.ComponentModel.Win32Exception)
        {
            return false;
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15_000))
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            return false;
        }

        string text = stderrTask.GetAwaiter().GetResult() + stdoutTask.GetAwaiter().GetResult();
        return process.ExitCode == 1 && text.Contains("unexpected stub args", StringComparison.Ordinal);
    }

    /// <summary>
    /// 当前进程的运行时目录是 shared/Microsoft.NETCore.App/&lt;version&gt;，DOTNET_ROOT 要安装根。
    /// </summary>
    private static string? CurrentProcessDotnetRoot()
    {
        var version = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
        DirectoryInfo? install = version.Parent?.Parent?.Parent;
        if (install is null)
        {
            return null;
        }

        string host = Path.Combine(install.FullName, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(host) ? install.FullName : null;
    }

    private static void FailStub(string message)
    {
        if (OperatingSystem.IsWindows())
        {
            throw Xunit.Sdk.SkipException.ForSkip(message);
        }

        throw new InvalidOperationException(message);
    }

    private const string StubProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net10.0</TargetFramework>
            <ImplicitUsings>disable</ImplicitUsings>
            <Nullable>disable</Nullable>
            <AssemblyName>git</AssemblyName>
          </PropertyGroup>
        </Project>
        """;

    private const string StubSource = """
        using System;
        using System.IO;
        using System.Text;
        using System.Threading;

        internal static class Program
        {
            private static int Main(string[] args)
            {
                string dump = Environment.GetEnvironmentVariable("GITRECENT_STUB_DUMP");
                if (!string.IsNullOrEmpty(dump))
                {
                    var sb = new StringBuilder();
                    sb.Append(Environment.GetEnvironmentVariable("GIT_TERMINAL_PROMPT"));
                    sb.Append('\x1e');
                    sb.Append(Environment.GetEnvironmentVariable("GIT_OPTIONAL_LOCKS"));
                    sb.Append('\x1e');
                    sb.Append(Environment.GetEnvironmentVariable("GCM_INTERACTIVE"));
                    sb.Append('\x1e');
                    sb.Append(args.Length.ToString());
                    foreach (string arg in args)
                    {
                        sb.Append('\x1e');
                        sb.Append(arg);
                    }
                    sb.Append('\n');
                    File.AppendAllText(dump, sb.ToString(), new UTF8Encoding(false));
                }

                if (Environment.GetEnvironmentVariable("GITRECENT_STUB") == "sleep")
                {
                    Thread.Sleep(8000);
                    return 0;
                }

                if (Has(args, "--show-toplevel"))
                {
                    int c = IndexOf(args, "-C");
                    Console.WriteLine(c >= 0 && c + 1 < args.Length ? args[c + 1] : ".");
                    return 0;
                }
                if (Has(args, "symbolic-ref"))
                {
                    Console.WriteLine("master");
                    return 0;
                }
                if (Has(args, "--verify"))
                {
                    Console.WriteLine(new string('a', 40));
                    return 0;
                }
                if (Has(args, "diff") || Has(args, "ls-files"))
                {
                    if (Environment.GetEnvironmentVariable("GIT_NO_LAZY_FETCH") != "1") return 1;
                    if (Has(args, "diff")) Console.Write("M\0file\0");
                    else
                    {
                        Console.Write("partial\0");
                        Console.Error.WriteLine("warning: could not open directory: Permission denied");
                    }
                    return 0;
                }
                if (Has(args, "log"))
                {
                    string mode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
                    if (mode == "sleep-log")
                    {
                        Thread.Sleep(8000);
                        return 0;
                    }
                    if (mode == "flood")
                    {
                        string progress = Environment.GetEnvironmentVariable("GITRECENT_STUB_PROGRESS");
                        int written = 0;
                        try
                        {
                    using Stream floodOut = Console.OpenStandardOutput();
                    byte[] chunk = new byte[4096];
                            for (int i = 0; i < 256; i++)
                            {
                        floodOut.Write(chunk, 0, chunk.Length);
                        floodOut.Flush();
                                written += chunk.Length;
                                if (!string.IsNullOrEmpty(progress))
                                {
                                    File.WriteAllText(progress + ".next", written.ToString());
                                    File.Move(progress + ".next", progress, overwrite: true);
                                }
                            }
                        }
                        catch
                        {
                            if (!string.IsNullOrEmpty(progress))
                            {
                                File.WriteAllText(progress + ".next", written.ToString());
                                File.Move(progress + ".next", progress, overwrite: true);
                            }
                        }
                        return 0;
                    }
                    using Stream stdout = Console.OpenStandardOutput();
                    var utf8 = new UTF8Encoding(false);
                    void Write(string text)
                    {
                        byte[] bytes = utf8.GetBytes(text);
                        stdout.Write(bytes, 0, bytes.Length);
                    }
                    Write(new string('b', 40));
                    stdout.WriteByte(0);
                    Write("Ada Lovelace");
                    stdout.WriteByte(0);
                    Write("ada@example.com");
                    stdout.WriteByte(0);
                    Write("2026-01-02T03:04:05Z");
                    stdout.WriteByte(0);
                    Write("hello\nreadme.txt\n");
                    stdout.Flush();
                    return 0;
                }

                Console.Error.WriteLine("unexpected stub args");
                return 1;
            }

            private static bool Has(string[] args, string value) => IndexOf(args, value) >= 0;

            private static int IndexOf(string[] args, string value)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == value)
                    {
                        return i;
                    }
                }
                return -1;
            }
        }
        """;
}
