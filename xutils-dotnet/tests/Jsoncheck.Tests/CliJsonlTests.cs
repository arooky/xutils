using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    [Fact]
    public void Example_JsonlFile_ValidatesEachRecord()
    {
        using var tmp = new TempDir();
        tmp.Write("events.jsonl", "{\"ok\":true}\n{\"ok\":false}\n");
        CliResult r = RunInCwd(tmp.Root, "--input-format", "jsonl", "events.jsonl");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            "valid  events.jsonl  record_line=1\nvalid  events.jsonl  record_line=2\n",
            r.StdOut);
    }

    [Fact]
    public void Example_JsonlGet_PrintsEachValue()
    {
        CliResult r = RunWithStdin("{\"ok\":1}\n{\"ok\":2}\n", "--input-format", "jsonl", "--get", "/ok", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1\n2\n", r.StdOut);
    }

    [Fact]
    public void Jsonl_LfCrlfAndNoTrailingLf_ShareBytesAndLines()
    {
        using var tmp = new TempDir();
        string lf = tmp.WriteBytes("lf.jsonl", "{\"a\":1}\n{\"b\":2}"u8.ToArray());
        string crlf = tmp.WriteBytes("crlf.jsonl", "{\"a\":1}\r\n{\"b\":2}\r\n"u8.ToArray());

        JsonElement[] lfRows = Jsonl(Run("--json", "--input-format", "jsonl", lf).StdOut);
        JsonElement[] crlfRows = Jsonl(Run("--json", "--input-format", "jsonl", crlf).StdOut);
        Assert.Equal(2, lfRows.Length);
        Assert.Equal(2, crlfRows.Length);
        Assert.Equal(7, lfRows[0].GetProperty("result").GetProperty("bytes").GetInt32());
        Assert.Equal(7, crlfRows[0].GetProperty("result").GetProperty("bytes").GetInt32());
        Assert.Equal(7, lfRows[1].GetProperty("result").GetProperty("bytes").GetInt32());
        Assert.Equal(1, lfRows[0].GetProperty("result").GetProperty("record_line").GetInt64());
        Assert.Equal(2, lfRows[1].GetProperty("result").GetProperty("record_line").GetInt64());
        Assert.Equal(lf, lfRows[0].GetProperty("result").GetProperty("source").GetString());
    }

    [Fact]
    public void Jsonl_EmptyStream_SucceedsWithNoOutput()
    {
        using var tmp = new TempDir();
        string empty = tmp.WriteBytes("empty.jsonl", []);
        CliResult file = Run("--input-format", "jsonl", empty);
        Assert.Equal(ExitCodes.Ok, file.Exit);
        Assert.Equal("", file.StdOut);

        CliResult stdin = RunWithStdin("", "--input-format", "jsonl", "--json", "-");
        Assert.Equal(ExitCodes.Ok, stdin.Exit);
        Assert.Equal("", stdin.StdOut);
    }

    [Fact]
    public void Jsonl_BlankAndWhitespaceLines_AreInvalidAndContinue()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("blank.jsonl", "\n \n{\"a\":1}\n"u8.ToArray());
        CliResult r = Run("--json", "--input-format", "jsonl", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(3, rows.Length);
        Assert.Equal("invalid_json", rows[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("invalid_json", rows[1].GetProperty("error").GetProperty("code").GetString());
        Assert.True(rows[2].GetProperty("result").GetProperty("valid").GetBoolean());
        Assert.Equal(3, rows[2].GetProperty("result").GetProperty("record_line").GetInt64());
        Assert.Equal(0, rows[0].GetProperty("result").GetProperty("bytes").GetInt32());
    }

    [Fact]
    public void Jsonl_AllRootTypes_AreValid()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("types.jsonl", "{\"a\":1}\n[1]\n\"s\"\n1\ntrue\nfalse\nnull\n");
        CliResult r = Run("--json", "--input-format", "jsonl", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        string[] kinds = Jsonl(r.StdOut).Select(row => row.GetProperty("result").GetProperty("root_kind").GetString()!).ToArray();
        Assert.Equal(["object", "array", "string", "number", "boolean", "boolean", "null"], kinds);
    }

    [Fact]
    public void Jsonl_LeadingBom_IsInvalidJson_NotStripped()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("bom.jsonl", [0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}', (byte)'\n', (byte)'1', (byte)'\n']);
        CliResult r = Run("--json", "--input-format", "jsonl", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.False(rows[0].GetProperty("result").GetProperty("valid").GetBoolean());
        Assert.Equal("invalid_json", rows[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("BOM", rows[0].GetProperty("result").GetProperty("message").GetString());
        Assert.Equal(5, rows[0].GetProperty("result").GetProperty("bytes").GetInt32());
        Assert.True(rows[1].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Jsonl_InvalidUtf8_KeepsRecordMetadata_AndContinues()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("bad.jsonl", [0xFF, (byte)'\n', (byte)'1', (byte)'\n']);
        CliResult human = Run("--input-format", "jsonl", "-v", path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Contains("record_line=1", human.StdOut);
        Assert.Contains("invalid UTF-8", human.StdOut);
        Assert.Contains("record_line=2", human.StdOut);
        Assert.DoesNotContain("\uFFFD", human.StdOut);
        Assert.DoesNotContain("^", human.StdErr);

        CliResult json = Run("--json", "--input-format", "jsonl", path);
        JsonElement first = Jsonl(json.StdOut)[0];
        JsonElement result = first.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal(path, result.GetProperty("source").GetString());
        Assert.Equal(1, result.GetProperty("record_line").GetInt64());
        Assert.Equal(1, result.GetProperty("bytes").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("root_kind").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("column").ValueKind);
        Assert.Equal("invalid_encoding", first.GetProperty("error").GetProperty("code").GetString());
        Assert.True(Jsonl(json.StdOut)[1].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Jsonl_Depth64_Passes_Depth65_Fails_AndGoodRecordFollowsBad()
    {
        using var tmp = new TempDir();
        string deep = new string('[', 64) + new string(']', 64);
        string tooDeep = new string('[', 65) + new string(']', 65);
        string path = tmp.Write("depth.jsonl", deep + "\n" + tooDeep + "\n{\"ok\":true}\n");
        CliResult r = Run("--json", "--input-format", "jsonl", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(3, rows.Length);
        Assert.True(rows[0].GetProperty("ok").GetBoolean());
        Assert.Equal(64, rows[0].GetProperty("result").GetProperty("depth").GetInt32());
        Assert.Equal("invalid_json", rows[1].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("result").GetProperty("depth").ValueKind);
        Assert.True(rows[2].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Jsonl_DuplicatePaths_AreSeparatePasses()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.jsonl", "{\"a\":1}\n");
        CliResult r = Run("--json", "--input-format", "jsonl", path, path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal(1, row.GetProperty("result").GetProperty("record_line").GetInt64()));
        Assert.Equal(path, rows[0].GetProperty("result").GetProperty("source").GetString());
        Assert.Equal(path, rows[1].GetProperty("result").GetProperty("source").GetString());
    }

    [Theory]
    [InlineData("missing.jsonl")]
    [InlineData("缺失\u202e.jsonl")]
    public void Jsonl_FileErrors_Continue_AndMissingDoesNotBecomeJson(string name)
    {
        using var tmp = new TempDir();
        string good = tmp.Write("good.jsonl", "1\n");
        string missing = Path.Combine(tmp.Root, name);
        string display = missing.Replace("\\", "\\\\").Replace("\u202e", @"\u202e");
        CliResult r = Run("--json", "--input-format", "jsonl", good, missing, good);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(3, rows.Length);
        Assert.True(rows[0].GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("result").ValueKind);
        Assert.Equal("not_found", rows[1].GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(missing, rows[1].GetProperty("error").GetProperty("message").GetString());
        Assert.True(rows[2].GetProperty("ok").GetBoolean());

        CliResult multiple = Run("--no-color", "--input-format", "jsonl", good, missing, good);
        Assert.Equal(ExitCodes.NotFound, multiple.Exit);
        Assert.Empty(multiple.StdErr);
        Assert.Contains($"\nerror  {display}  not_found\nvalid  ", multiple.StdOut);

        CliResult single = Run("--no-color", "--input-format", "jsonl", missing);
        Assert.Equal(ExitCodes.NotFound, single.Exit);
        Assert.Equal("", single.StdOut);
        Assert.Contains($"path does not exist: '{display}'", single.StdErr);
    }

    [Fact]
    public void Jsonl_Directory_IsNotAFile()
    {
        using var tmp = new TempDir();
        CliResult r = Run("--json", "--input-format", "jsonl", tmp.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("not_a_file", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Contains(tmp.Root, env.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void Jsonl_DuplicateKeysExpectTypeAndPointer_KeepOrder()
    {
        using var tmp = new TempDir();
        string bad = tmp.Write("bad.jsonl", "{]\n");
        CliResult syntax = Run("--json", "--input-format", "jsonl", "--duplicate-keys", "--expect-type", "array", "--get", "/0", bad);
        Assert.Equal(ExitCodes.ResultNo, syntax.Exit);
        Assert.Equal("invalid_json", Envelope(syntax.StdOut).GetProperty("error").GetProperty("code").GetString());

        string dup = tmp.Write("dup.jsonl", "{\"a\":1,\"a\":2}\n");
        CliResult duplicate = Run("--json", "--input-format", "jsonl", "--duplicate-keys", "--expect-type", "array", "--get", "/a", dup);
        Assert.Equal("duplicate_keys", Envelope(duplicate.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(1, Envelope(duplicate.StdOut).GetProperty("result").GetProperty("line").GetInt32());

        string obj = tmp.Write("obj.jsonl", "{\"a\":1}\n");
        CliResult type = Run("--json", "--input-format", "jsonl", "--expect-type", "array", "--get", "/0", obj);
        Assert.Equal("type_mismatch", Envelope(type.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(type.StdOut).GetProperty("result").GetProperty("line").ValueKind);
        Assert.False(Envelope(type.StdOut).GetProperty("result").TryGetProperty("get", out _));
    }

    [Fact]
    public void Jsonl_Get_DistinguishesAmbiguousMissingAndNull()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("get.jsonl", "{\"a\":1,\"a\":2}\n{\"b\":1}\n{\"a\":null}\n");
        CliResult r = Run("--json", "--input-format", "jsonl", "--get", "/a", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal("ambiguous_pointer", rows[0].GetProperty("error").GetProperty("code").GetString());
        Assert.False(rows[0].GetProperty("result").TryGetProperty("get", out _));
        Assert.Equal("not_found", rows[1].GetProperty("error").GetProperty("code").GetString());
        Assert.True(rows[2].GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("result").GetProperty("get").ValueKind);

        CliResult humanFail = Run("--input-format", "jsonl", "--get", "/a", tmp.Write("amb.jsonl", "{\"a\":1,\"a\":2}\n"));
        Assert.StartsWith("invalid  ", humanFail.StdOut);
        Assert.Contains("record_line=1", humanFail.StdOut);
        Assert.DoesNotContain("\"a\":1", humanFail.StdOut);
    }

    [Fact]
    public void Jsonl_InvalidPointer_RejectedBeforeRead()
    {
        string missing = Path.Combine(Path.GetTempPath(), "jsoncheck-jsonl-missing-" + Guid.NewGuid().ToString("N") + ".json");
        CliResult human = Run("--input-format", "jsonl", "--get", "not-a-pointer", missing);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("JSON Pointer", human.StdErr);
        Assert.DoesNotContain("path does not exist", human.StdErr);

        CliResult json = Run("--json", "--input-format", "jsonl", "--get", "not-a-pointer", missing);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Equal("invalid_pointer", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("result").ValueKind);
        Assert.False(File.Exists(missing));
    }

    [Theory]
    [InlineData("--input-format", "jsonl", "--pretty")]
    [InlineData("--input-format", "jsonl", "--sort-keys")]
    [InlineData("--input-format", "jsonl", "--pretty", "--sort-keys")]
    [InlineData("--input-format", "JSONL")]
    [InlineData("--input-format", "")]
    [InlineData("--input-format", "json", "--input-format", "jsonl")]
    public void Jsonl_UsageRejectedBeforeRead(params string[] args)
    {
        string missing = Path.Combine(Path.GetTempPath(), "jsoncheck-jsonl-usage-" + Guid.NewGuid().ToString("N") + ".json");
        CliResult r = Run([.. args, missing]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("path does not exist", r.StdOut + r.StdErr);
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public void JsonMode_DoesNotGuessJsonl_AndOmitsRecordLine()
    {
        CliResult guessed = RunWithStdin("{\"a\":1}\n{\"b\":2}\n", "--json", "-");
        Assert.Equal(ExitCodes.ResultNo, guessed.Exit);
        Assert.False(Envelope(guessed.StdOut).GetProperty("result").TryGetProperty("record_line", out _));

        CliResult explicitJson = RunWithStdin("{\"a\":1}", "--json", "--input-format", "json", "-");
        Assert.Equal(ExitCodes.Ok, explicitJson.Exit);
        Assert.Equal("0.15.1", Envelope(explicitJson.StdOut).GetProperty("version").GetString());
        Assert.False(Envelope(explicitJson.StdOut).GetProperty("result").TryGetProperty("record_line", out _));
    }

    [Fact]
    public void Jsonl_QuietAndVerbose_StayOnTheirTracks()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("mix.jsonl", "{\"a\":1}\n{]\n");
        CliResult quiet = Run("-q", "--input-format", "jsonl", path);
        Assert.Equal("valid\ninvalid\n", quiet.StdOut);

        CliResult verbose = Run("-v", "--input-format", "jsonl", path);
        Assert.Contains("record_line=2", verbose.StdOut);
        Assert.Contains("^", verbose.StdErr);
        Assert.DoesNotContain("^", verbose.StdOut);
    }

    [Fact]
    public void Jsonl_ReadInterruption_KeepsEarlierRecord()
    {
        lock (Gate)
        {
            using var stdout = new StringWriter();
            TextWriter oldOut = Console.Out;
            Console.SetOut(stdout);
            try
            {
                var ctx = new RunContext(
                    Json: true, Quiet: false, Verbose: 0, Color: false, ErrorColor: false,
                    Pretty: false, DuplicateKeys: false, Get: null, ExpectType: null, SortKeys: false,
                    InputFormat: "jsonl");
                byte[] data = "{\"a\":1}\n{\"b\":"u8.ToArray();
                var stream = new PrefixThenFailStream(data, "{\"a\":1}\n{\""u8.Length);
                int exit = CommandRuntime.ConsumeJsonlForTests(ctx, stream, "in.jsonl", multi: false);
                Assert.Equal(ExitCodes.PermissionDenied, exit);
                string text = stdout.ToString();
                Assert.Contains("\"valid\":true", text);
                Assert.Contains("permission_denied", text);
                Assert.Contains("in.jsonl", text);
                Assert.DoesNotContain("invalid_json", text);
            }
            finally
            {
                Console.SetOut(oldOut);
            }
        }
    }

    [Fact]
    public async Task Jsonl_Subprocess_EmitsFirstRecordBeforeStdinCloses()
    {
        using Process proc = StartJsonlProcess("--input-format", "jsonl", "--json", "-");
        proc.StandardInput.BaseStream.Write("{\"a\":1}\n"u8);
        proc.StandardInput.BaseStream.Flush();
        Task<string?> pending = proc.StandardOutput.ReadLineAsync();
        Task finished = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(8)));
        Assert.True(ReferenceEquals(finished, pending), "stdin 仍打开时首条没有输出");
        Assert.Contains("\"record_line\":1", await pending, StringComparison.Ordinal);
        Assert.False(proc.HasExited);
        proc.StandardInput.Close();
        Assert.True(proc.WaitForExit(8000));
        Assert.Equal(ExitCodes.Ok, proc.ExitCode);
    }

    [Fact]
    public void Jsonl_Subprocess_InvalidOptionDoesNotWaitForEof()
    {
        using Process proc = StartJsonlProcess("--input-format", "jsonl", "--pretty", "-");
        bool exited = proc.WaitForExit(5000);
        if (!exited)
        {
            proc.Kill(entireProcessTree: true);
        }

        Assert.True(exited, "非法选项在等待 stdin EOF");
        Assert.Equal(ExitCodes.Usage, proc.ExitCode);
    }

    [Fact]
    public async Task Jsonl_Subprocess_BrokenStdout_ExitsBounded()
    {
        using Process proc = StartJsonlProcess("--input-format", "jsonl", "--json", "-");
        proc.StandardInput.BaseStream.Write("{\"a\":1}\n"u8);
        proc.StandardInput.BaseStream.Flush();
        Task<string?> first = proc.StandardOutput.ReadLineAsync();
        Task finished = await Task.WhenAny(first, Task.Delay(TimeSpan.FromSeconds(8)));
        Assert.True(ReferenceEquals(finished, first));
        Assert.Contains("record_line", await first, StringComparison.Ordinal);
        proc.StandardOutput.Close();
        try
        {
            byte[] more = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"a\":2}\n", 30)));
            proc.StandardInput.BaseStream.Write(more);
            proc.StandardInput.BaseStream.Flush();
        }
        catch (IOException)
        {
        }

        bool exited = proc.WaitForExit(8000);
        if (!exited)
        {
            proc.Kill(entireProcessTree: true);
        }

        Assert.True(exited, "消费者关闭 stdout 后进程没有在时限内退出");
        Assert.Equal(ExitCodes.ResultNo, proc.ExitCode);
    }

    private static Process StartJsonlProcess(params string[] args)
    {
        string dir = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        string exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "jsoncheck.exe" : "jsoncheck");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        return Process.Start(psi)!;
    }

    private sealed class PrefixThenFailStream : MemoryStream
    {
        private int _reads;
        private readonly int _firstCount;

        public PrefixThenFailStream(byte[] data, int firstCount) : base(data) => _firstCount = firstCount;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_reads++ > 0)
            {
                throw new IOException("interrupted");
            }

            return base.Read(buffer, offset, Math.Min(count, _firstCount));
        }

        public override int Read(Span<byte> buffer)
        {
            var tmp = new byte[buffer.Length];
            int n = Read(tmp, 0, tmp.Length);
            tmp.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
    }
}
