using System.Diagnostics;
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
        string stubDir = EnsureGitStub();
        string dump = Path.Combine(Path.GetTempPath(), "gitrecent-stub-dump-" + Guid.NewGuid().ToString("N"));
        string repo = Directory.CreateTempSubdirectory("gitrecent-stub-repo-").FullName;
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        string? oldDump = Environment.GetEnvironmentVariable("GITRECENT_STUB_DUMP");
        string? oldMode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
        string? oldSentinel = Environment.GetEnvironmentVariable("GITRECENT_SENTINEL");
        try
        {
            Environment.SetEnvironmentVariable("PATH", stubDir + Path.PathSeparator + oldPath);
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
            AssertContiguous(args, "--", "my file.txt");
            Assert.Contains("%x00", args.First(a => a.StartsWith("--pretty=format:", StringComparison.Ordinal)));
            Assert.DoesNotContain(Sentinel, string.Join("\n", args));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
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
        string stubDir = EnsureGitStub();
        string repo = Directory.CreateTempSubdirectory("gitrecent-stub-timeout-").FullName;
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        string? oldMode = Environment.GetEnvironmentVariable("GITRECENT_STUB");
        string? oldSentinel = Environment.GetEnvironmentVariable("GITRECENT_SENTINEL");
        int oldTimeout = Gitrecent.GitProcess.TimeoutMs;
        try
        {
            Gitrecent.GitProcess.TimeoutMs = 400;
            Environment.SetEnvironmentVariable("PATH", stubDir + Path.PathSeparator + oldPath);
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
            Assert.Equal("gitrecent: git command timed out after 30s\n", human.StdErr);
            Assert.DoesNotContain(Sentinel, human.StdErr);
        }
        finally
        {
            Gitrecent.GitProcess.TimeoutMs = oldTimeout;
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("GITRECENT_STUB", oldMode);
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", oldSentinel);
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

    private static string EnsureGitStub()
    {
        string root = Path.Combine(Path.GetTempPath(), "gitrecent-git-stub");
        string exe = Path.Combine(root, "out", "git.exe");
        string stampPath = Path.Combine(root, "stamp.txt");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(StubSource)));
        if (File.Exists(exe) && File.Exists(stampPath) && File.ReadAllText(stampPath) == hash)
        {
            return Path.GetDirectoryName(exe)!;
        }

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
            throw Xunit.Sdk.SkipException.ForSkip("编译 git.exe 替身超时，子进程环境与超时分类未验证");
        }
        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0 || !File.Exists(exe))
        {
            throw Xunit.Sdk.SkipException.ForSkip(
                "无法编译 git.exe 替身，子进程环境与超时分类未验证: " + FirstLine(stderr + stdout));
        }
        File.WriteAllText(stampPath, hash);
        return Path.GetDirectoryName(exe)!;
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
                if (Has(args, "log"))
                {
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
