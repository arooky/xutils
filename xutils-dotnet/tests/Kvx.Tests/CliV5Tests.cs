using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Kvx.Tests;

/// <summary>
/// diff 最多一侧从 stdin 读取整份文档（设计文档 v0.5）。
/// 这些用例启动真实 kvx 进程并写入原始字节；不能只替换 <see cref="Console.In"/>。
/// </summary>
public class DiffStdinProcessTests
{
    private const string SyntheticSecret = "synthetic-secret-value-xxxx";
    private const string OtherSecret = "other-synthetic-secret-yyyy";
    private const string LongNote = "abcdefghijklmnopqrstuvwxyz0123";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneSideStdin_ReportsDirectionAndRawJson(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        const string leftText = "ONLY_L=synthetic-left\nSHARED=alpha\n";
        const string rightText = "ONLY_R=synthetic-right\nSHARED=beta\n";
        string fileName = stdinIsLeft ? "right.env" : "left.env";
        string file = tmp.Write(fileName, stdinIsLeft ? rightText : leftText);
        byte[] stdin = Encoding.UTF8.GetBytes(stdinIsLeft ? leftText : rightText);

        CliResult json = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--reveal", "--json"));
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_identical", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(stdinIsLeft ? "-" : file, result.GetProperty("left").GetString());
        Assert.Equal(stdinIsLeft ? file : "-", result.GetProperty("right").GetString());
        Assert.Equal("ONLY_L", result.GetProperty("only_left")[0].GetString());
        Assert.Equal("ONLY_R", result.GetProperty("only_right")[0].GetString());
        JsonElement change = result.GetProperty("different")[0];
        Assert.Equal("SHARED", change.GetProperty("key").GetString());
        Assert.Equal("alpha", change.GetProperty("left").GetString());
        Assert.Equal("beta", change.GetProperty("right").GetString());

        CliResult human = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--no-color"));
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Contains("ONLY_L", human.StdOut);
        Assert.Contains("ONLY_R", human.StdOut);
        Assert.Contains("SHARED", human.StdOut);
        Assert.DoesNotContain("synthetic-left", human.StdOut);
        Assert.DoesNotContain("synthetic-right", human.StdOut);
        Assert.DoesNotContain("alpha", human.StdOut);
        Assert.DoesNotContain("beta", human.StdOut);

        CliResult quiet = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--no-color", "-q"));
        Assert.Equal("-ONLY_L\n+ONLY_R\n~SHARED\n", quiet.StdOut);
        Assert.DoesNotContain("alpha", quiet.StdOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptyStream_DiffersFromEmptyValue(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string file = tmp.Write(stdinIsLeft ? "right.env" : "left.env", "KEY=\n");
        CliResult json = RunPipe([], tmp.Root, SideArgs(stdinIsLeft, file, "--json"));
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(0, result.GetProperty("different").GetArrayLength());
        string side = stdinIsLeft ? "only_right" : "only_left";
        string other = stdinIsLeft ? "only_left" : "only_right";
        Assert.Equal("KEY", result.GetProperty(side)[0].GetString());
        Assert.Equal(0, result.GetProperty(other).GetArrayLength());

        string emptyFile = tmp.Write("empty.env", "");
        CliResult sameEmpty = RunPipe([], tmp.Root, SideArgs(stdinIsLeft, emptyFile, "--no-color", "-q"));
        Assert.Equal(ExitCodes.Ok, sameEmpty.Exit);
        Assert.Equal("", sameEmpty.StdOut);

        string valued = tmp.Write("valued.env", "KEY=\n");
        byte[] emptyValue = "KEY=\n"u8.ToArray();
        CliResult identical = RunPipe(emptyValue, tmp.Root, SideArgs(stdinIsLeft, valued, "--json"));
        Assert.Equal(ExitCodes.Ok, identical.Exit);
        Assert.True(Envelope(identical.StdOut).GetProperty("result").GetProperty("identical").GetBoolean());

        string filled = tmp.Write("filled.env", "KEY=value\n");
        CliResult different = RunPipe(emptyValue, tmp.Root, SideArgs(stdinIsLeft, filled, "--reveal", "--json"));
        Assert.Equal(ExitCodes.ResultNo, different.Exit);
        JsonElement row = Envelope(different.StdOut).GetProperty("result").GetProperty("different")[0];
        Assert.Equal("KEY", row.GetProperty("key").GetString());
        Assert.Equal(stdinIsLeft ? "" : "value", row.GetProperty("left").GetString());
        Assert.Equal(stdinIsLeft ? "value" : "", row.GetProperty("right").GetString());
    }

    [Fact]
    public void Stdin_KeepsEnvIniTomlAndDuplicateRules()
    {
        using var tmp = new TempDir();
        string env = tmp.Write("env.env", "A=1\n");
        CliResult colon = RunPipe("A:1\n"u8.ToArray(), tmp.Root, "--no-color", "-q", "diff", "-", env);
        Assert.Equal(ExitCodes.Ok, colon.Exit);
        CliResult exported = RunPipe("export A=1\r\n"u8.ToArray(), tmp.Root, "--json", "diff", env, "-");
        Assert.Equal(ExitCodes.Ok, exported.Exit);
        Assert.Equal("-", Envelope(exported.StdOut).GetProperty("result").GetProperty("right").GetString());

        string ini = tmp.Write("app.ini", "[database]\nhost=b\n");
        CliResult sections = RunPipe("[database]\nhost=a\nport=1\n"u8.ToArray(), tmp.Root, "--reveal", "--json", "diff", "-", ini);
        Assert.Equal(ExitCodes.ResultNo, sections.Exit);
        JsonElement sectionResult = Envelope(sections.StdOut).GetProperty("result");
        Assert.Equal("database.port", sectionResult.GetProperty("only_left")[0].GetString());
        Assert.Equal("database.host", sectionResult.GetProperty("different")[0].GetProperty("key").GetString());
        Assert.Equal("a", sectionResult.GetProperty("different")[0].GetProperty("left").GetString());

        string doubled = tmp.Write("dup.env", "A=2\n");
        CliResult dup = RunPipe("A=1\nA=2\n"u8.ToArray(), tmp.Root, "--no-color", "-q", "diff", "-", doubled);
        Assert.Equal(ExitCodes.Ok, dup.Exit);

        string tomlNamed = tmp.Write("app.toml", "A:1\n");
        CliResult noGuess = RunPipe("A=1\n"u8.ToArray(), tmp.Root, "--json", "diff", tomlNamed, "-");
        Assert.Equal(ExitCodes.Ok, noGuess.Exit);

        string toml = tmp.Write("right.toml", "[database]\nhost = \"db\"\n");
        CliResult tomlDiff = RunPipe(
            "[database]\nhost = \"localhost\"\n"u8.ToArray(),
            tmp.Root,
            "--format", "toml", "--reveal", "--json", "diff", "-", toml);
        Assert.Equal(ExitCodes.ResultNo, tomlDiff.Exit);
        JsonElement tomlChange = Envelope(tomlDiff.StdOut).GetProperty("result").GetProperty("different")[0];
        Assert.Equal("database.host", tomlChange.GetProperty("key").GetString());
        Assert.Equal("localhost", tomlChange.GetProperty("left").GetString());
        Assert.Equal("db", tomlChange.GetProperty("right").GetString());

        CliResult tomlColon = RunPipe(
            "A:1\n"u8.ToArray(),
            tmp.Root,
            "--json", "--format", "toml", "diff", "-", toml);
        Assert.Equal(ExitCodes.InvalidInput, tomlColon.Exit);
        Assert.Equal("invalid_line", Envelope(tomlColon.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(tomlColon.StdOut).GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stdin_BomIsStripped_BadBytesRejected(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string peer = tmp.Write("peer.env", "A=1\n");
        byte[] bom = [0xEF, 0xBB, 0xBF, (byte)'A', (byte)'=', (byte)'1', (byte)'\n'];
        CliResult ok = RunPipe(bom, tmp.Root, SideArgs(stdinIsLeft, peer, "--no-color", "-q"));
        Assert.Equal(ExitCodes.Ok, ok.Exit);
        Assert.Equal("", ok.StdOut);

        byte[] bad = [0xFF, 0xFE];
        CliResult encoding = RunPipe(bad, tmp.Root, SideArgs(stdinIsLeft, peer, "--json"));
        Assert.Equal(ExitCodes.InvalidInput, encoding.Exit);
        JsonElement env = Envelope(encoding.StdOut);
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("invalid UTF-8 encoding: '-'", env.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void DotSlashDash_IsARegularFile()
    {
        using var tmp = new TempDir();
        tmp.Write("-", "A=1\n");
        tmp.Write("other.env", "A=1\n");
        byte[] marker = "Z=stdin-marker-value\n"u8.ToArray();
        CliResult same = RunPipe(marker, tmp.Root, "--no-color", "-q", "diff", "./-", "other.env");
        Assert.Equal(ExitCodes.Ok, same.Exit);
        Assert.Equal("", same.StdOut);
        Assert.DoesNotContain("stdin-marker-value", same.StdOut);
        Assert.DoesNotContain("stdin-marker-value", same.StdErr);

        CliResult againstStdin = RunPipe("B=2\n"u8.ToArray(), tmp.Root, "--json", "diff", "./-", "-");
        Assert.Equal(ExitCodes.ResultNo, againstStdin.Exit);
        JsonElement result = Envelope(againstStdin.StdOut).GetProperty("result");
        Assert.Equal("./-", result.GetProperty("left").GetString());
        Assert.Equal("-", result.GetProperty("right").GetString());
        Assert.Equal("A", result.GetProperty("only_left")[0].GetString());
        Assert.Equal("B", result.GetProperty("only_right")[0].GetString());
    }

    [Fact]
    public void BothStdin_IsUsage_WhileStdinStaysOpen()
    {
        using var tmp = new TempDir();
        string dash = tmp.Write("-", "SECRET-NOT-IN-OUTPUT\n");
        byte[] before = File.ReadAllBytes(dash);

        CliResult human = RunHeld(2_000, tmp.Root, "--no-color", "diff", "-", "-");
        Assert.Equal(ExitCodes.Usage, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Equal("kvx: at most one input may be '-'\n", human.StdErr);
        Assert.DoesNotContain("SECRET-NOT-IN-OUTPUT", human.StdErr);

        CliResult json = RunHeld(2_000, tmp.Root, "--json", "diff", "-", "-");
        Assert.Equal(ExitCodes.Usage, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("diff", env.GetProperty("command").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("at most one input may be '-'", env.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(before, File.ReadAllBytes(dash));
    }

    [Fact]
    public void LeftError_WinsBeforeRightIsRead()
    {
        using var tmp = new TempDir();
        string bad = tmp.Write("bad.env", "not-a-pair\n");
        string missing = Path.Combine(tmp.Root, "missing.env");

        CliResult leftLine = RunPipe([], tmp.Root, "--json", "diff", bad, missing);
        Assert.Equal(ExitCodes.InvalidInput, leftLine.Exit);
        Assert.Equal("invalid_line", Envelope(leftLine.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(leftLine.StdOut).GetProperty("result").ValueKind);

        CliResult stdinBad = RunPipe([0xFF], tmp.Root, "--json", "diff", "-", missing);
        Assert.Equal(ExitCodes.InvalidInput, stdinBad.Exit);
        JsonElement stdinEnv = Envelope(stdinBad.StdOut);
        Assert.Equal("invalid_encoding", stdinEnv.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("'-'", stdinEnv.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain("not_found", stdinBad.StdOut);

        CliResult missingLeft = RunHeld(2_000, tmp.Root, "--json", "diff", missing, "-");
        Assert.Equal(ExitCodes.NotFound, missingLeft.Exit);
        Assert.Equal("not_found", Envelope(missingLeft.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(missing, Envelope(missingLeft.StdOut).GetProperty("error").GetProperty("message").GetString());

        CliResult heldRight = RunHeld(2_000, tmp.Root, "--json", "diff", bad, "-");
        Assert.Equal(ExitCodes.InvalidInput, heldRight.Exit);
        Assert.Equal("invalid_line", Envelope(heldRight.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult badToken = RunHeld(2_000, tmp.Root, "--json", "diff", "-", "-unknown");
        Assert.Equal(ExitCodes.Usage, badToken.Exit);
        Assert.Equal("usage", Envelope(badToken.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(badToken.StdOut).GetProperty("result").ValueKind);

        CliResult blankRight = RunHeld(2_000, tmp.Root, "--json", "diff", "-", "   ");
        Assert.Equal(ExitCodes.InvalidInput, blankRight.Exit);
        Assert.Equal("invalid_path", Envelope(blankRight.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HumanProjection_DoesNotLeakUnlessReveal(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string leftText = $"PASSWORD={SyntheticSecret}\nNOTE={LongNote}\n";
        string rightText = $"PASSWORD={OtherSecret}\nNOTE=short\n";
        string file = tmp.Write(stdinIsLeft ? "right.env" : "left.env", stdinIsLeft ? rightText : leftText);
        byte[] stdin = Encoding.UTF8.GetBytes(stdinIsLeft ? leftText : rightText);

        CliResult plain = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--no-color"));
        Assert.Equal(ExitCodes.ResultNo, plain.Exit);
        Assert.DoesNotContain(SyntheticSecret, plain.StdOut);
        Assert.DoesNotContain(OtherSecret, plain.StdOut);
        Assert.DoesNotContain(LongNote, plain.StdOut);
        Assert.DoesNotContain("********", plain.StdOut);

        CliResult quietVerbose = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--no-color", "-q", "-v"));
        Assert.Contains("~PASSWORD\n", quietVerbose.StdOut);
        Assert.DoesNotContain(SyntheticSecret, quietVerbose.StdOut);
        Assert.DoesNotContain("********", quietVerbose.StdOut);

        CliResult verbose = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--no-color", "-v"));
        Assert.Contains("值不同 2", verbose.StdOut);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwx…", verbose.StdOut);
        Assert.DoesNotContain(SyntheticSecret, verbose.StdOut);
        Assert.DoesNotContain(OtherSecret, verbose.StdOut);
        Assert.DoesNotContain(LongNote, verbose.StdOut);

        CliResult reveal = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--no-color", "--reveal"));
        Assert.Contains(SyntheticSecret, reveal.StdOut);
        Assert.Contains(OtherSecret, reveal.StdOut);
        Assert.Contains(LongNote, reveal.StdOut);

        CliResult json = RunPipe(stdin, tmp.Root, SideArgs(stdinIsLeft, file, "--json", "-q"));
        string raw = json.StdOut;
        Assert.DoesNotContain(SyntheticSecret, raw);
        Assert.DoesNotContain(OtherSecret, raw);
        Assert.DoesNotContain(LongNote, raw);
        Assert.DoesNotContain("********", raw);
    }

    /// <summary>示例即契约：kvx diff - right.env</summary>
    [Fact]
    public void Example_DiffStdinLeft()
    {
        using var tmp = new TempDir();
        tmp.Write("right.env", "DB_HOST=db.prod\nTLS_CERT_PATH=/etc/tls\n");
        CliResult r = RunPipe(
            "DEBUG=true\nDB_HOST=localhost\n"u8.ToArray(),
            tmp.Root,
            "--no-color", "diff", "-", "right.env");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("DEBUG", r.StdOut);
        Assert.Contains("TLS_CERT_PATH", r.StdOut);
        Assert.DoesNotContain("localhost", r.StdOut);
        Assert.DoesNotContain("db.prod", r.StdOut);
    }

    /// <summary>示例即契约：kvx diff left.env -</summary>
    [Fact]
    public void Example_DiffStdinRight()
    {
        using var tmp = new TempDir();
        tmp.Write("left.env", "DEBUG=true\nDB_HOST=localhost\n");
        CliResult r = RunPipe(
            "DB_HOST=db.prod\nTLS_CERT_PATH=/etc/tls\n"u8.ToArray(),
            tmp.Root,
            "--no-color", "diff", "left.env", "-");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("DEBUG", r.StdOut);
        Assert.Contains("TLS_CERT_PATH", r.StdOut);
        Assert.DoesNotContain("localhost", r.StdOut);
        Assert.DoesNotContain("db.prod", r.StdOut);
    }

    private static string[] SideArgs(bool stdinIsLeft, string path, params string[] prefix)
    {
        var args = new List<string>(prefix) { "diff" };
        if (stdinIsLeft)
        {
            args.Add("-");
            args.Add(path);
        }
        else
        {
            args.Add(path);
            args.Add("-");
        }

        return [.. args];
    }

    private static CliResult RunPipe(byte[] stdin, string? cwd, params string[] args)
        => RunExternal(stdin, cwd, holdStdin: false, timeoutMs: 20_000, args);

    private static CliResult RunHeld(int timeoutMs, string? cwd, params string[] args)
        => RunExternal(stdin: null, cwd, holdStdin: true, timeoutMs, args);

    internal static CliResult RunExternal(byte[]? stdin, string? cwd, bool holdStdin, int timeoutMs, string[] args)
    {
        var start = new ProcessStartInfo(KvxExe())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = cwd ?? Environment.CurrentDirectory,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 kvx");
        if (!holdStdin)
        {
            if (stdin is { Length: > 0 })
            {
                process.StandardInput.BaseStream.Write(stdin, 0, stdin.Length);
                process.StandardInput.BaseStream.Flush();
            }

            process.StandardInput.Close();
        }

        // 子进程按 UTF-8 写管道。不能用 StandardOutput 的文本读取器，它会按控制台代码页解码，把省略号弄丢。
        using var stdoutBytes = new MemoryStream();
        using var stderrBytes = new MemoryStream();
        // 同步测试会等待进程/排空任务；匿名管道读取使用专属线程，不依赖受限runner的线程池调度。
        Task copyOut = Task.Factory.StartNew(() => process.StandardOutput.BaseStream.CopyTo(stdoutBytes),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task copyErr = Task.Factory.StartNew(() => process.StandardError.BaseStream.CopyTo(stderrBytes),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool exited = false;
        try
        {
            exited = process.WaitForExit(timeoutMs);
            if (!exited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(timeoutMs);
            }
            else
            {
                process.WaitForExit();
            }

            if (!Task.WaitAll([copyOut, copyErr], timeoutMs))
            {
                throw new TimeoutException("kvx 输出未在期限内排空");
            }

            if (!exited)
            {
                throw new TimeoutException("kvx 在期限内未退出，已终止进程树");
            }

            return new CliResult(
                process.ExitCode,
                Encoding.UTF8.GetString(stdoutBytes.ToArray()).ReplaceLineEndings("\n"),
                Encoding.UTF8.GetString(stderrBytes.ToArray()).ReplaceLineEndings("\n"));
        }
        finally
        {
            if (holdStdin)
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }

            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                process.WaitForExit(timeoutMs);
            }
            if (!copyOut.IsCompleted || !copyErr.IsCompleted)
            {
                process.StandardOutput.Close();
                process.StandardError.Close();
                try
                {
                    if (!Task.WaitAll([copyOut, copyErr], timeoutMs))
                        throw new TimeoutException("kvx 管道读取线程未在清理期限内结束");
                }
                catch (AggregateException) when (copyOut.IsCompleted && copyErr.IsCompleted)
                {
                    // 主路径已报告原失败；关闭管道造成的读取异常仅在确认读线程结束后忽略。
                }
            }
        }
    }

    private static string KvxExe()
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
        string config = baseDir.Parent!.Name;
        string file = OperatingSystem.IsWindows() ? "kvx.exe" : "kvx";
        string exe = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Kvx", "bin", config, "net10.0", file));
        Assert.True(File.Exists(exe), $"找不到 kvx 可执行文件：{exe}");
        return exe;
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("kvx-v5-").FullName;

        public string Write(string name, string content)
        {
            string path = Path.Combine(Root, name);
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
