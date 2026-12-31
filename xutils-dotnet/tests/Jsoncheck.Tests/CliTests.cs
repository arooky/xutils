using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// </summary>
public partial class CliTests
{
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args) => RunCore(null, null, null, args);

    private static CliResult RunWithStdin(string stdin, params string[] args) => RunCore(null, stdin, null, args);

    private static CliResult RunWithStdinBytes(byte[] stdin, params string[] args) => RunCore(null, null, stdin, args);

    /// <summary>启动已构建的 jsoncheck 进程，把原始字节写入它的标准输入。</summary>
    private static CliResult RunProcess(byte[] stdin, params string[] args)
    {
        string dir = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        string exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "jsoncheck.exe" : "jsoncheck");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process proc = Process.Start(psi)!;
        proc.StandardInput.BaseStream.Write(stdin);
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd().ReplaceLineEndings("\n");
        string stderr = proc.StandardError.ReadToEnd().ReplaceLineEndings("\n");
        proc.WaitForExit();
        return new CliResult(proc.ExitCode, stdout, stderr);
    }

    private static void AssertInvalidPath(string path)
    {
        CliResult human = Run(path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Empty(human.StdOut);
        Assert.Contains("invalid path", human.StdErr);
        Assert.DoesNotContain("permission denied", human.StdErr);

        CliResult json = Run("--json", path);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("invalid_path", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Empty(json.StdErr);
    }

    private static CliResult RunInCwd(string cwd, params string[] args) => RunCore(cwd, null, null, args);

    private static CliResult RunCore(string? cwd, string? stdin, byte[]? stdinBytes, string[] args)
    {
        lock (Gate)
        {
            string? oldCwd = cwd is null ? null : Environment.CurrentDirectory;
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                if (cwd is not null) Environment.CurrentDirectory = cwd;
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                if (stdinBytes is not null)
                {
                    Console.SetIn(new StreamReader(
                        new MemoryStream(stdinBytes),
                        Encoding.UTF8,
                        detectEncodingFromByteOrderMarks: false,
                        bufferSize: 16,
                        leaveOpen: true));
                }
                else if (stdin is not null)
                {
                    Console.SetIn(new StringReader(stdin));
                }
                int exit = Program.Run(args);
                return new CliResult(
                    exit,
                    outWriter.ToString().ReplaceLineEndings("\n"),
                    errWriter.ToString().ReplaceLineEndings("\n"));
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
                Console.SetIn(oldIn);
                if (oldCwd is not null) Environment.CurrentDirectory = oldCwd;
            }
        }
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private static JsonElement[] Jsonl(string stdout)
        => stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line =>
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                return doc.RootElement.Clone();
            })
            .ToArray();

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("jsoncheck-test-").FullName;

        public string Write(string name, string content, bool crlf = false)
        {
            string path = Path.Combine(Root, name);
            string text = crlf ? content.Replace("\n", "\r\n") : content;
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        public string WriteBytes(string name, byte[] content)
        {
            string path = Path.Combine(Root, name);
            File.WriteAllBytes(path, content);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("jsoncheck 0.15.1\n", r.StdOut);
    }

    [Theory]
    [InlineData("jsoncheck config.json")]
    [InlineData("jsoncheck a.json b.json")]
    [InlineData("jsoncheck --json -")]
    [InlineData("jsoncheck --pretty --sort-keys config.json")]
    [InlineData("jsoncheck --get /name config.json")]
    [InlineData("jsoncheck --input-format jsonl --get /ok events.jsonl")]
    [InlineData("jsoncheck diff before.json after.json --structure")]
    [InlineData("jsoncheck diff before.json after.json --structure --pointer /api --json")]
    [InlineData("jsoncheck --completion bash > jsoncheck-completion.bash")]
    [InlineData("jsoncheck --man > jsoncheck.1")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("jsoncheck", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("jsoncheck config.json", firstLines);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ExplainsTasksAndIncludesExitCodes()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("返回 0 表示全部通过，1 表示校验未通过", r.StdOut);
        Assert.Contains("JSONL不支持美化或排序", r.StdOut);
        Assert.DoesNotContain("envelope", r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("record_line", r.StdOut);
        CliResult manual = Run("--man");
        Assert.Equal(0, manual.Exit);
        Assert.Contains("权限不足", manual.StdOut);
        Assert.Contains("成员不唯一", manual.StdOut);
    }

    [Fact]
    public void ShortHelp_UsesRootOnlyAndShowsHowToContinue()
    {
        var shortHelp = Run("-h");
        Assert.Equal(0, shortHelp.Exit);
        Assert.Empty(shortHelp.StdErr);
        Assert.Equal(shortHelp, Run("-h", "--no-color"));
        Assert.Equal(shortHelp, Run("--no-color", "-h"));
        Assert.Contains("jsoncheck config.json", shortHelp.StdOut);
        Assert.Contains("jsoncheck --get /name config.json", shortHelp.StdOut);
        Assert.Contains("空行", shortHelp.StdOut);
        Assert.Contains("jsoncheck --help", shortHelp.StdOut);
        Assert.DoesNotContain("退出码:", shortHelp.StdOut);
        Assert.Contains("退出码:", Run("-h", "--help").StdOut);
        Assert.NotEqual(shortHelp, Run("--", "-h"));
    }

    /// <summary>示例即契约：jsoncheck config.json</summary>
    [Fact]
    public void Example_ConfigJson_ValidatesFile()
    {
        using var tmp = new TempDir();
        tmp.Write("config.json", """{"name":"xutils","ok":true}""");
        CliResult r = RunInCwd(tmp.Root, "config.json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith("valid\n", r.StdOut);
        Assert.Contains("root_kind  object", r.StdOut);
        Assert.Contains("properties 2", r.StdOut);
    }

    /// <summary>示例即契约：jsoncheck --json -</summary>
    [Fact]
    public void Example_JsonStdin_WritesEnvelope()
    {
        CliResult r = RunWithStdin("""{"ok":true}""", "--json", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("jsoncheck", env.GetProperty("tool").GetString());
        Assert.Equal("0.15.1", env.GetProperty("version").GetString());
        Assert.Equal("jsoncheck", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.True(result.GetProperty("valid").GetBoolean());
        Assert.Equal("-", result.GetProperty("source").GetString());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        Assert.Equal(1, result.GetProperty("property_count").GetInt32());
        Assert.False(result.TryGetProperty("record_line", out _));
    }

    [Fact]
    public void OmittedFile_ReadsStdin()
    {
        CliResult r = RunWithStdin("[1,2,3]");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("root_kind  array", r.StdOut);
        Assert.Contains("elements   3", r.StdOut);
    }

    [Fact]
    public void Quiet_PrintsSingleWord()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("ok.json", "{}");
        CliResult r = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("valid\n", r.StdOut);
    }

    [Fact]
    public void InvalidJson_HumanAndJsonShareLocation()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.json", "{\"a\":1,}");
        CliResult human = Run(path);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.StartsWith("invalid\n", human.StdOut);
        Assert.Contains("line", human.StdOut);
        Assert.Contains("column", human.StdOut);

        CliResult json = Run("--json", path);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_json", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.True(result.GetProperty("line").GetInt32() >= 1);
        Assert.True(result.GetProperty("column").GetInt32() >= 1);
    }

    [Fact]
    public void MissingFile_Exit4()
    {
        CliResult r = Run(Path.Combine(Path.GetTempPath(), "jsoncheck-missing-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("does not exist", r.StdErr);
    }

    [Fact]
    public void MissingFile_JsonEnvelope()
    {
        string missing = Path.Combine(Path.GetTempPath(), "jsoncheck-missing-" + Guid.NewGuid().ToString("N") + ".json");
        CliResult r = Run("--json", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Directory_Exit3()
    {
        using var tmp = new TempDir();
        CliResult r = Run(tmp.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("not a regular file", r.StdErr);
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("jsoncheck:", r.StdErr);
    }

    /// <summary>示例即契约：jsoncheck a.json b.json（两份合法 → 0）。</summary>
    [Fact]
    public void Example_TwoValidFiles_Exit0()
    {
        using var tmp = new TempDir();
        tmp.Write("a.json", """{"a":1}""");
        tmp.Write("b.json", "[1,2]");
        CliResult r = RunInCwd(tmp.Root, "a.json", "b.json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        string[] lines = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("valid  a.json  object  properties=1  depth=2  bytes=", lines[0]);
        Assert.StartsWith("valid  b.json  array  elements=2  depth=2  bytes=", lines[1]);
        Assert.Empty(r.StdErr);
    }

    /// <summary>示例即契约：jsoncheck good.json bad.json（一份非法 → 最终 1）。</summary>
    [Fact]
    public void Example_OneInvalid_FinalExit1()
    {
        using var tmp = new TempDir();
        tmp.Write("good.json", "{}");
        tmp.Write("bad.json", """{"a":1,}""");
        CliResult r = RunInCwd(tmp.Root, "good.json", "bad.json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        string[] lines = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("valid  good.json", lines[0]);
        Assert.StartsWith("invalid  bad.json  line=", lines[1]);
    }

    [Fact]
    public void WindowsSlashAndBackslash_SameFile()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("cfg.json", "{\"x\":1}");
        string slash = path.Replace('\\', '/');
        CliResult backslash = Run(path);
        CliResult forward = Run(slash);
        Assert.Equal(ExitCodes.Ok, backslash.Exit);
        Assert.Equal(ExitCodes.Ok, forward.Exit);
    }

    [Fact]
    public void CrlfFile_IsValid()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("crlf.json", "{\n  \"a\": 1\n}", crlf: true);
        CliResult r = Run(path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("valid", r.StdOut);
    }

    [Fact]
    public void VerboseInvalid_WritesCaretOnStderr()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.json", "{\"a\":1,}");
        CliResult r = Run("-v", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("invalid JSON", r.StdErr);
        Assert.Contains("^", r.StdErr);
    }

    [Fact]
    public void NoColor_ErrorHasNoAnsi()
    {
        CliResult r = Run("--no-color", Path.Combine(Path.GetTempPath(), "jsoncheck-missing-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.DoesNotContain("\e[", r.StdErr);
        Assert.StartsWith("jsoncheck:", r.StdErr);
    }

    /// <summary>示例即契约：jsoncheck --pretty config.json</summary>
    [Fact]
    public void Example_Pretty_WritesIndentedJson()
    {
        using var tmp = new TempDir();
        tmp.Write("config.json", """{"name":"xutils","ok":true}""");
        CliResult r = RunInCwd(tmp.Root, "--pretty", "config.json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("{\n  \"name\": \"xutils\",\n  \"ok\": true\n}\n", r.StdOut);
        Assert.DoesNotContain("valid", r.StdOut);
        Assert.DoesNotContain("\r", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    /// <summary>示例即契约：jsoncheck --duplicate-keys dup.json</summary>
    [Fact]
    public void Example_DuplicateKeys_ReportsSecondOccurrence()
    {
        using var tmp = new TempDir();
        tmp.Write("dup.json", """{"a":1,"a":2}""");
        CliResult r = RunInCwd(tmp.Root, "--duplicate-keys", "dup.json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.StartsWith("invalid\n", r.StdOut);
        Assert.Contains("duplicate object key 'a'", r.StdOut);
        Assert.Contains("pointer    /a", r.StdOut);
        Assert.Contains("occurrence 2", r.StdOut);
    }

    [Fact]
    public void Pretty_JsonEnvelope_IncludesPrettyField()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("config.json", """{"name":"xutils"}""");
        CliResult r = Run("--json", "--pretty", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal("{\n  \"name\": \"xutils\"\n}\n", env.GetProperty("result").GetProperty("pretty").GetString());
        Assert.False(env.GetProperty("result").TryGetProperty("duplicates", out _));
    }

    [Fact]
    public void DefaultJson_OmitsPrettyAndDuplicates()
    {
        CliResult r = RunWithStdin("{}", "--json", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        JsonElement result = env.GetProperty("result");
        Assert.False(result.TryGetProperty("pretty", out _));
        Assert.False(result.TryGetProperty("duplicates", out _));
        Assert.False(result.TryGetProperty("expected_type", out _));
        Assert.Equal("0.15.1", env.GetProperty("version").GetString());
    }

    [Fact]
    public void DuplicateKeys_WithoutFlag_StillValid()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("dup.json", """{"a":1,"a":2}""");
        CliResult r = Run(path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("valid", r.StdOut);
        Assert.Contains("properties 1", r.StdOut);
    }

    [Fact]
    public void DuplicateKeys_JsonEnvelope_OnFailure()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("dup.json", """{"a":1,"a":2}""");
        CliResult r = Run("--json", "--duplicate-keys", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("duplicate_keys", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        JsonElement hits = result.GetProperty("duplicates");
        Assert.Equal(1, hits.GetArrayLength());
        Assert.Equal("/a", hits[0].GetProperty("pointer").GetString());
        Assert.Equal("a", hits[0].GetProperty("key").GetString());
        Assert.Equal(2, hits[0].GetProperty("occurrence").GetInt32());
        Assert.Equal(1, hits[0].GetProperty("line").GetInt32());
        Assert.Equal(8, hits[0].GetProperty("column").GetInt32());
    }

    [Fact]
    public void DuplicateKeys_NoneFound_EmptyArray()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("ok.json", """{"a":1}""");
        CliResult r = Run("--json", "--duplicate-keys", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement hits = Envelope(r.StdOut).GetProperty("result").GetProperty("duplicates");
        Assert.Equal(0, hits.GetArrayLength());
    }

    [Fact]
    public void Quiet_WinsOverPretty()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("ok.json", """{"a":1}""");
        CliResult r = Run("-q", "--pretty", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("valid\n", r.StdOut);
    }

    [Fact]
    public void Pretty_DoesNotWriteFile()
    {
        using var tmp = new TempDir();
        string original = """{"a":1}""";
        string path = tmp.Write("ok.json", original);
        CliResult r = Run("--pretty", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void Pretty_InvalidJson_DoesNotPrettyPrint()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.json", """{"a":1,}""");
        CliResult r = Run("--pretty", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.StartsWith("invalid\n", r.StdOut);
        Assert.DoesNotContain("  \"a\"", r.StdOut);
    }

    [Fact]
    public void MultiFile_Json_IsJsonlNotArray()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        string b = tmp.Write("b.json", "[1]");
        CliResult r = Run("--json", a, b);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.False(r.StdOut.TrimStart().StartsWith('['));
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.Equal("0.15.1", rows[0].GetProperty("version").GetString());
        Assert.True(rows[0].GetProperty("ok").GetBoolean());
        Assert.Equal("object", rows[0].GetProperty("result").GetProperty("root_kind").GetString());
        Assert.True(rows[1].GetProperty("ok").GetBoolean());
        Assert.Equal("array", rows[1].GetProperty("result").GetProperty("root_kind").GetString());
    }

    [Fact]
    public void MultiFile_MissingContinues_Exit4()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        string missing = Path.Combine(tmp.Root, "no-such.json");
        CliResult r = Run(a, missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        string[] lines = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("valid  ", lines[0]);
        Assert.Contains("error  ", lines[1]);
        Assert.Contains("not_found", lines[1]);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void MultiFile_Missing_JsonlFailEnvelope()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        string missing = Path.Combine(tmp.Root, "no-such.json");
        CliResult r = Run("--json", a, missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.True(rows[0].GetProperty("ok").GetBoolean());
        Assert.False(rows[1].GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("result").ValueKind);
        Assert.Equal("not_found", rows[1].GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Pretty_WithTwoFiles_Exit2()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        string b = tmp.Write("b.json", "{}");
        CliResult r = Run("--pretty", a, b);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--pretty", r.StdErr);
        Assert.Empty(r.StdOut);
    }

    [Fact]
    public void StdinDash_MixedWithPath_Exit2()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        CliResult r = Run("-", a);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("stdin", r.StdErr);
    }

    [Fact]
    public void Quiet_MultiFile_OneWordPerFile()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        string b = tmp.Write("b.json", "{");
        CliResult r = Run("-q", a, b);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("valid\ninvalid\n", r.StdOut);
    }

    /// <summary>示例即契约：jsoncheck --get /a/b（stdin {"a":{"b":1}} → 1）。</summary>
    [Fact]
    public void Example_GetPointer_FromStdin()
    {
        CliResult r = RunWithStdin("""{"a":{"b":1}}""", "--get", "/a/b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void Get_JsonEnvelope_GetIsJsonValueNotString()
    {
        CliResult r = RunWithStdin("""{"a":{"b":1}}""", "--json", "--get", "/a/b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("0.15.1", env.GetProperty("version").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        JsonElement result = env.GetProperty("result");
        Assert.True(result.GetProperty("valid").GetBoolean());
        JsonElement get = result.GetProperty("get");
        Assert.Equal(JsonValueKind.Number, get.ValueKind);
        Assert.Equal(1, get.GetInt32());
    }

    [Fact]
    public void Get_ObjectNode_WritesCompactJson()
    {
        CliResult r = RunWithStdin("""{"a":{"b":1}}""", "--get", "/a");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("{\"b\":1}\n", r.StdOut);
    }

    [Fact]
    public void Get_FromFile()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("cfg.json", """{"a":{"b":1}}""");
        CliResult r = Run("--get", "/a/b", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1\n", r.StdOut);
    }

    [Fact]
    public void Get_EmptyPointer_WholeDocument()
    {
        CliResult r = RunWithStdin("""{"a":1}""", "--get", "");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("{\"a\":1}\n", r.StdOut);
    }

    [Fact]
    public void Get_NotFound_Exit1_ErrorCodeNotFound()
    {
        CliResult human = RunWithStdin("""{"a":{"b":1}}""", "--get", "/a/x");
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.StartsWith("invalid\n", human.StdOut);
        Assert.Contains("JSON Pointer '/a/x' not found", human.StdOut);
        Assert.DoesNotContain("line", human.StdOut);

        CliResult json = RunWithStdin("""{"a":{"b":1}}""", "--json", "--get", "/a/x");
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        Assert.False(result.TryGetProperty("get", out _));
    }

    [Fact]
    public void Get_InvalidPointerSyntax_Exit3()
    {
        CliResult r = RunWithStdin("""{"a":1}""", "--get", "a/b");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("JSON Pointer", r.StdErr);
        Assert.Empty(r.StdOut);

        CliResult json = RunWithStdin("""{"a":1}""", "--json", "--get", "/a~");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_pointer", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Get_InvalidJson_DoesNotEvaluatePointer()
    {
        CliResult r = RunWithStdin("""{"a":1,}""", "--json", "--get", "not-a-pointer");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_json", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(env.GetProperty("result").TryGetProperty("get", out _));
    }

    [Fact]
    public void Get_WithTwoFiles_Exit2()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        string b = tmp.Write("b.json", "{}");
        CliResult r = Run("--get", "/a", a, b);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--get", r.StdErr);
        Assert.Empty(r.StdOut);
    }

    [Fact]
    public void Get_WithPretty_Exit2()
    {
        CliResult r = RunWithStdin("""{"a":1}""", "--pretty", "--get", "/a");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--pretty", r.StdErr);
        Assert.Contains("--get", r.StdErr);
    }

    [Fact]
    public void Get_EscapedSlashAndTilde()
    {
        CliResult slash = RunWithStdin("""{"a/b":1}""", "--get", "/a~1b");
        Assert.Equal(ExitCodes.Ok, slash.Exit);
        Assert.Equal("1\n", slash.StdOut);

        CliResult tilde = RunWithStdin("""{"c~d":2}""", "--get", "/c~0d");
        Assert.Equal(ExitCodes.Ok, tilde.Exit);
        Assert.Equal("2\n", tilde.StdOut);
    }

    [Fact]
    public void Get_ArrayIndex()
    {
        CliResult r = RunWithStdin("[10,20]", "--get", "/1");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("20\n", r.StdOut);
    }

    [Fact]
    public void Get_QuietSuccess_StillPrintsCompactJson()
    {
        CliResult r = RunWithStdin("""{"a":{"b":1}}""", "-q", "--get", "/a/b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1\n", r.StdOut);
    }

    [Fact]
    public void Get_ChineseUnescaped()
    {
        CliResult r = RunWithStdin("""{"中文":"值"}""", "--get", "/中文");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("\"值\"\n", r.StdOut);
        Assert.DoesNotContain("\\u", r.StdOut);
    }

    [Fact]
    public void Get_MissingFlagValue_Exit2()
    {
        CliResult r = Run("--get");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void EmptyPath_IsInvalidPath_NotStdin()
    {
        CliResult r = RunWithStdin("""{"onlystdin":true}""", "");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Empty(r.StdOut);
        Assert.Contains("path is empty", r.StdErr);
        Assert.DoesNotContain("onlystdin", r.StdOut);
        Assert.DoesNotContain("onlystdin", r.StdErr);

        CliResult json = Run("--json", "");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("invalid_path", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Empty(json.StdErr);
    }

    [Fact]
    public void WhitespacePath_IsInvalidPath()
    {
        CliResult r = Run("--json", " ");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_path", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void EmptyPath_AmongFiles_Continues()
    {
        using var tmp = new TempDir();
        string ok = tmp.Write("ok.json", "{}");
        CliResult r = RunWithStdin("""{"onlystdin":true}""", "", ok);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        string[] lines = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("invalid_path", lines[0]);
        Assert.StartsWith("valid  ", lines[1]);
        Assert.DoesNotContain("onlystdin", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void StdinTextInjection_ValidUtf8AndBom()
    {
        CliResult plain = RunWithStdinBytes(Encoding.UTF8.GetBytes("{}"), "-");
        Assert.Equal(ExitCodes.Ok, plain.Exit);
        Assert.Contains("root_kind  object", plain.StdOut);

        CliResult bom = RunWithStdinBytes([0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}'], "--json", "-");
        Assert.Equal(ExitCodes.Ok, bom.Exit);
        Assert.Equal(2, Envelope(bom.StdOut).GetProperty("result").GetProperty("bytes").GetInt32());
    }

    [Fact]
    public void ProcessStdin_InvalidUtf8_Exit3_ValidAndBomRoundTrip()
    {
        CliResult bad = RunProcess([0x22, 0xFF, 0x22], "--json", "-");
        Assert.Equal(ExitCodes.InvalidInput, bad.Exit);
        JsonElement env = Envelope(bad.StdOut);
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Empty(bad.StdErr);

        CliResult ok = RunProcess(Encoding.UTF8.GetBytes("""{"中文":"值"}"""), "-");
        Assert.Equal(ExitCodes.Ok, ok.Exit);
        Assert.Contains("root_kind  object", ok.StdOut);
        Assert.Contains("properties 1", ok.StdOut);
        Assert.Empty(ok.StdErr);

        CliResult bom = RunProcess([0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}'], "--json", "-");
        Assert.Equal(ExitCodes.Ok, bom.Exit);
        Assert.Equal(2, Envelope(bom.StdOut).GetProperty("result").GetProperty("bytes").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessStdin_UnicodeValuesPreservedInBothTracks(bool jsonl)
    {
        const string value = "العربية \U00020000";
        byte[] input = Encoding.UTF8.GetBytes("{\"a\":\"" + value + "\"}" + (jsonl ? "\n" : ""));
        string[] mode = jsonl ? ["--input-format", "jsonl"] : [];
        CliResult human = RunProcess(input, [.. mode, "--get", "/a", "-"]);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal(value, JsonDocument.Parse(human.StdOut).RootElement.GetString());
        Assert.Contains("العربية", human.StdOut);
        Assert.EndsWith("\n", human.StdOut);
        Assert.Empty(human.StdErr);
        CliResult json = RunProcess(input, [.. mode, "--json", "--get", "/a", "-"]);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal(value, Envelope(json.StdOut).GetProperty("result").GetProperty("get").GetString());
        Assert.Empty(json.StdErr);
    }

    [Fact]
    public void EmptyStdin_IsInvalidJson()
    {
        CliResult r = RunWithStdin("", "-");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.StartsWith("invalid\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void NdjsonStdin_IsOneDocumentFailure()
    {
        CliResult r = RunWithStdin("{\"a\":1}\n{\"b\":2}", "--json", "-");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_json", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(2, env.GetProperty("result").GetProperty("line").GetInt32());
        Assert.Equal(1, env.GetProperty("result").GetProperty("column").GetInt32());
        Assert.Equal(env.GetProperty("result").GetProperty("message").GetString(), env.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void QuietInvalid_PrintsSingleWordOnStdout()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.json", "{");
        CliResult r = Run("-q", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("invalid\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void JsonQuiet_StillWritesEnvelope()
    {
        CliResult r = RunWithStdin("{}", "--json", "-q", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.True(Envelope(r.StdOut).GetProperty("ok").GetBoolean());
        Assert.DoesNotContain("valid\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void QuietVerbose_DoesNotWriteExcerpt()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.json", "{\"a\":1,}");
        CliResult r = Run("-q", "-v", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("invalid\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void VerboseJson_ExcerptOnStderrEnvelopeOnStdout()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.json", "{\"a\":1,}");
        CliResult r = Run("--json", "-v", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_json", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(1, env.GetProperty("result").GetProperty("line").GetInt32());
        Assert.Equal(8, env.GetProperty("result").GetProperty("column").GetInt32());
        Assert.Contains("{\"a\":1,}", r.StdErr);
        Assert.Contains("^", r.StdErr);
        Assert.DoesNotContain("^", r.StdOut);
    }

    [Fact]
    public void VerboseCaret_AlignsToByteColumn()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.json", "{\"a\":1,}");
        CliResult r = Run("-v", "--no-color", path);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("  {\"a\":1,}\n         ^\n", r.StdErr);
        Assert.StartsWith("invalid\n", r.StdOut);
    }

    [Fact]
    public void MultiFile_ExitCodeIsMax_AndBothLinesStay()
    {
        using var tmp = new TempDir();
        string bad = tmp.Write("bad.json", "{");
        string missing = Path.Combine(tmp.Root, "missing.json");
        CliResult invalidThenMissing = Run(bad, missing);
        Assert.Equal(ExitCodes.NotFound, invalidThenMissing.Exit);
        Assert.Equal(2, invalidThenMissing.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Empty(invalidThenMissing.StdErr);

        CliResult missingThenInvalid = Run(missing, bad);
        Assert.Equal(ExitCodes.NotFound, missingThenInvalid.Exit);
        string[] lines = missingThenInvalid.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("not_found", lines[0]);
        Assert.StartsWith("invalid  ", lines[1]);

        CliResult directoryThenMissing = Run(tmp.Root, missing);
        Assert.Equal(ExitCodes.NotFound, directoryThenMissing.Exit);
        Assert.Contains("not_a_file", directoryThenMissing.StdOut);
        Assert.Contains("not_found", directoryThenMissing.StdOut);
        Assert.Empty(directoryThenMissing.StdErr);
    }

    [Fact]
    public void MultiFile_InvalidEncoding_Continues()
    {
        using var tmp = new TempDir();
        string bad = Path.Combine(tmp.Root, "bad.json");
        File.WriteAllBytes(bad, [0xFF]);
        string ok = tmp.Write("ok.json", "1");
        CliResult r = Run("--json", bad, ok);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.Equal("invalid_encoding", rows[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("result").ValueKind);
        Assert.True(rows[1].GetProperty("ok").GetBoolean());
        Assert.Equal("number", rows[1].GetProperty("result").GetProperty("root_kind").GetString());
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void MultiFile_Quiet_ErrorWordForIoFailure()
    {
        using var tmp = new TempDir();
        string ok = tmp.Write("ok.json", "{}");
        string missing = Path.Combine(tmp.Root, "missing.json");
        CliResult r = Run("-q", ok, missing, tmp.Root);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("valid\nerror\nerror\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void PrettyWithMissingFiles_FailFastUsage()
    {
        CliResult human = Run("--pretty", "no-such-a.json", "no-such-b.json");
        Assert.Equal(ExitCodes.Usage, human.Exit);
        Assert.Empty(human.StdOut);
        Assert.Contains("--pretty", human.StdErr);
        Assert.DoesNotContain("not_found", human.StdErr);

        CliResult json = Run("--json", "--pretty", "no-such-a.json", "no-such-b.json");
        Assert.Equal(ExitCodes.Usage, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Empty(json.StdErr);
    }

    [Fact]
    public void DoubleStdin_Exit2()
    {
        CliResult r = Run("-", "-");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Empty(r.StdOut);
        Assert.Contains("stdin", r.StdErr);
    }

    [Fact]
    public void LockedFile_Exit5()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("busy.json", "{}");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        CliResult r = Run("--json", path);
        Assert.Equal(ExitCodes.PermissionDenied, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("permission_denied", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void IllegalPath_Exit3_ForThisPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            AssertInvalidPath("foo|bar.json");
            AssertInvalidPath("NUL");
            AssertInvalidPath("nul.json");
            return;
        }

        AssertInvalidPath("foo\0bar.json");
    }

    [Fact]
    public void IllegalPath_AmongFiles_ContinuesWithExit3()
    {
        using var tmp = new TempDir();
        string ok = tmp.Write("ok.json", "{}");
        string illegal = OperatingSystem.IsWindows() ? "foo|bar.json" : "bad\0name.json";
        CliResult r = Run("--json", illegal, ok);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement[] rows = Jsonl(r.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.Equal("invalid_path", rows[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("result").ValueKind);
        Assert.True(rows[1].GetProperty("ok").GetBoolean());
        Assert.Empty(r.StdErr);
    }

    /// <summary>冒号别名、大小写和扩展名都是 Windows 保留设备名。只传路径，不打开 CON/PRN 等设备。</summary>
    [WindowsOnlyTheory]
    [InlineData("NUL:")]
    [InlineData("nul:")]
    [InlineData("CoN:")]
    [InlineData("NUL.json")]
    [InlineData("nul.JSON")]
    [InlineData("COM1:")]
    [InlineData("LPT1:")]
    [InlineData("PRN:")]
    [InlineData("AUX:")]
    [InlineData("NUL:.")]
    [InlineData(@"\\.\NUL")]
    public void WindowsDeviceAlias_IsInvalidPath(string path) => AssertInvalidPath(path);

    /// <summary>盘符里的冒号不是设备别名。合法文件仍成功，缺失文件仍是 4。</summary>
    [WindowsOnlyFact]
    public void DriveLetterColon_IsNotAnIllegalPath()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("ok.json", "{}");
        Assert.Contains(':', path);

        CliResult ok = Run("--json", path);
        Assert.Equal(ExitCodes.Ok, ok.Exit);
        JsonElement env = Envelope(ok.StdOut);
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal("object", env.GetProperty("result").GetProperty("root_kind").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        Assert.Empty(ok.StdErr);

        string missing = Path.Combine(tmp.Root, "missing.json");
        Assert.Contains(':', missing);
        CliResult absent = Run("--json", missing);
        Assert.Equal(ExitCodes.NotFound, absent.Exit);
        Assert.Equal("not_found", Envelope(absent.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(absent.StdErr);

        CliResult drive = Run("--json", "C:");
        Assert.Equal(ExitCodes.InvalidInput, drive.Exit);
        Assert.Equal("not_a_file", Envelope(drive.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(drive.StdErr);
    }

    /// <summary>Unix 上 <c>foo|bar.json</c>、<c>NUL</c> 与 <c>NUL:</c> 是普通文件名。Windows 上它们是保留设备，不能创建。</summary>
    [UnixOnlyFact]
    public void UnixPipeAndNulNames_AreOrdinaryFiles()
    {
        using var tmp = new TempDir();
        string pipe = tmp.Write("foo|bar.json", "{}");
        string nul = tmp.Write("NUL", "1");
        string nulColon = tmp.Write("NUL:", "{}");
        CliResult pipeResult = Run("--json", pipe);
        Assert.Equal(ExitCodes.Ok, pipeResult.Exit);
        Assert.True(Envelope(pipeResult.StdOut).GetProperty("ok").GetBoolean());
        Assert.Equal("object", Envelope(pipeResult.StdOut).GetProperty("result").GetProperty("root_kind").GetString());

        CliResult nulResult = Run(nul);
        Assert.Equal(ExitCodes.Ok, nulResult.Exit);
        Assert.Contains("root_kind  number", nulResult.StdOut);
        Assert.Empty(nulResult.StdErr);

        CliResult colonResult = Run("--json", nulColon);
        Assert.Equal(ExitCodes.Ok, colonResult.Exit);
        Assert.True(Envelope(colonResult.StdOut).GetProperty("ok").GetBoolean());
        Assert.Equal("object", Envelope(colonResult.StdOut).GetProperty("result").GetProperty("root_kind").GetString());
        Assert.Empty(colonResult.StdErr);
    }

    [Fact]
    public void Directory_Json_NotAFileOnStdout()
    {
        using var tmp = new TempDir();
        CliResult r = Run("--json", tmp.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("not_a_file", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void Get_NotFoundQuiet_IsInvalidWord()
    {
        CliResult r = RunWithStdin("{}", "-q", "--get", "/missing");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("invalid\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void Get_DuplicateKeys_SkipsGet()
    {
        CliResult human = RunWithStdin("""{"a":1,"a":2}""", "--duplicate-keys", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Contains("duplicate object key 'a'", human.StdOut);
        Assert.DoesNotContain("\n2\n", "\n" + human.StdOut);

        CliResult json = RunWithStdin("""{"a":1,"a":2}""", "--json", "--duplicate-keys", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("duplicate_keys", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.False(result.TryGetProperty("get", out _));
    }

    [Fact]
    public void Get_AmbiguousMember_FailsWithoutCandidate()
    {
        const string message = "JSON Pointer '/a' is ambiguous; object member 'a' is not unique";

        CliResult human = RunWithStdin("""{"a":1,"a":2}""", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.StartsWith("invalid\n", human.StdOut);
        Assert.Contains(message, human.StdOut);
        Assert.Contains("source     -", human.StdOut);
        Assert.DoesNotContain("line", human.StdOut);
        Assert.DoesNotContain("not found", human.StdOut);
        Assert.DoesNotContain("invalid JSON Pointer", human.StdOut);
        Assert.DoesNotContain("\n1\n", "\n" + human.StdOut);
        Assert.DoesNotContain("\n2\n", "\n" + human.StdOut);
        Assert.Empty(human.StdErr);

        CliResult quiet = RunWithStdin("""{"a":1,"a":2}""", "-q", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("invalid\n", quiet.StdOut);
        Assert.Empty(quiet.StdErr);

        CliResult verbose = RunWithStdin("""{"a":1,"a":2}""", "-v", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, verbose.Exit);
        Assert.Contains(message, verbose.StdOut);
        Assert.Empty(verbose.StdErr);
        Assert.DoesNotContain("^", verbose.StdErr);

        CliResult json = RunWithStdin("""{"a":1,"a":2}""", "--json", "--expect-type", "object", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("0.15.1", env.GetProperty("version").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("ambiguous_pointer", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(message, env.GetProperty("error").GetProperty("message").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal("-", result.GetProperty("source").GetString());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        Assert.Equal(1, result.GetProperty("property_count").GetInt32());
        Assert.Equal(2, result.GetProperty("depth").GetInt32());
        Assert.Equal(13, result.GetProperty("bytes").GetInt32());
        Assert.Equal("object", result.GetProperty("expected_type").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("column").ValueKind);
        Assert.False(result.TryGetProperty("get", out _));
        Assert.Equal(message, result.GetProperty("message").GetString());
    }

    [Fact]
    public void Get_AmbiguousMember_KeepsPriorityUnrelatedPathAndFileBytes()
    {
        CliResult syntax = RunWithStdin("""{"a":1,"a":2,}""", "--json", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, syntax.Exit);
        Assert.Equal("invalid_json", Envelope(syntax.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult type = RunWithStdin("""{"a":1,"a":2}""", "--expect-type", "array", "--get", "/a");
        Assert.Equal(ExitCodes.ResultNo, type.Exit);
        Assert.Contains("expected root type 'array'", type.StdOut);
        Assert.DoesNotContain("not unique", type.StdOut);

        CliResult badPointer = RunWithStdin("""{"a":1,"a":2}""", "--get", "not-a-pointer");
        Assert.Equal(ExitCodes.InvalidInput, badPointer.Exit);
        Assert.Contains("JSON Pointer", badPointer.StdErr);
        Assert.Empty(badPointer.StdOut);

        CliResult unrelated = RunWithStdin("""{"ok":4,"a":1,"a":2}""", "--get", "/ok");
        Assert.Equal(ExitCodes.Ok, unrelated.Exit);
        Assert.Equal("4\n", unrelated.StdOut);

        CliResult missing = RunWithStdin("""{"a":1,"a":2}""", "--json", "--get", "/missing");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Equal("not_found", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult whole = RunWithStdin("""{"a":1,"a":2}""", "--get", "");
        Assert.Equal(ExitCodes.Ok, whole.Exit);
        Assert.Equal("{\"a\":1,\"a\":2}\n", whole.StdOut);

        CliResult nested = RunWithStdin("""{"a":{"b":38142071},"a":{"b":92683413}}""", "--json", "--get", "/a/b");
        Assert.Equal(ExitCodes.ResultNo, nested.Exit);
        Assert.Contains("member 'a' is not unique", nested.StdOut);
        Assert.False(Envelope(nested.StdOut).GetProperty("result").TryGetProperty("get", out _));
        Assert.DoesNotContain("38142071", nested.StdOut);
        Assert.DoesNotContain("92683413", nested.StdOut);

        CliResult unicode = RunWithStdin("""{"a":1,"\u0061":2}""", "--json", "--get", "/a");
        Assert.Equal("ambiguous_pointer", Envelope(unicode.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult escaped = RunWithStdin("""{"a/b":1,"a/b":2}""", "--get", "/a~1b");
        Assert.Equal(ExitCodes.ResultNo, escaped.Exit);
        Assert.Contains("member 'a/b' is not unique", escaped.StdOut);
        Assert.DoesNotContain("\n1\n", "\n" + escaped.StdOut);
        Assert.DoesNotContain("\n2\n", "\n" + escaped.StdOut);

        using var tmp = new TempDir();
        string path = tmp.Write("dup.json", """{"a":1,"a":2}""");
        byte[] before = File.ReadAllBytes(path);
        CliResult file = Run("--get", "/a", path);
        Assert.Equal(ExitCodes.ResultNo, file.Exit);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Contains("not unique", file.StdOut);
    }

    [Fact]
    public void Get_ScalarsAndEmptyKey()
    {
        Assert.Equal("false\n", RunWithStdin("false", "--get", "").StdOut);
        Assert.Equal("null\n", RunWithStdin("null", "--get", "").StdOut);
        Assert.Equal("\"hi\"\n", RunWithStdin("\"hi\"", "--get", "").StdOut);
        Assert.Equal("1\n", RunWithStdin("""{"":1}""", "--get", "/").StdOut);

        CliResult missing = RunWithStdin("[1]", "--json", "--get", "/5");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Equal("not_found", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void MultiFile_DuplicateKeyWithNewline_StaysOneLineAndJsonKeepsIt()
    {
        using var tmp = new TempDir();
        string dup = tmp.Write("dup.json", "{\"a\\nb\":1,\"a\\nb\":2}");
        string ok = tmp.Write("ok.json", "{}");
        CliResult human = Run("--duplicate-keys", dup, ok);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        string[] lines = human.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("duplicate object key 'a\\nb'", lines[0]);
        Assert.StartsWith("valid  ", lines[1]);

        CliResult json = Run("--json", "--duplicate-keys", dup, ok);
        JsonElement[] rows = Jsonl(json.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.Contains("\n", rows[0].GetProperty("error").GetProperty("message").GetString());
        Assert.Equal("a\nb", rows[0].GetProperty("result").GetProperty("duplicates")[0].GetProperty("key").GetString());
    }

    [Fact]
    public void TopLevelFalse_HumanRootKind()
    {
        CliResult r = RunWithStdin("false");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("root_kind  boolean", r.StdOut);
        Assert.DoesNotContain("properties", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    /// <summary>
    /// 未启用长路径时，超过 260 字符的合法 JSON 与指向它的文件链接仍应成功。
    /// 夹具只建在临时目录，结束删除。
    /// </summary>
    [Fact]
    public void LongPath_JsonAndFileLink_Exit0()
    {
        string root = Directory.CreateTempSubdirectory("jsoncheck-long-").FullName;
        try
        {
            string dir = root;
            string file;
            do
            {
                dir = Path.Combine(dir, new string('a', 40));
                file = Path.Combine(dir, "ok.json");
            }
            while (file.Length <= 260);

            Directory.CreateDirectory(dir);
            File.WriteAllText(file, "{\"a\":1}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.True(file.Length > 260, $"路径长度应超过 260，实际 {file.Length}");

            CliResult human = Run(file);
            Assert.Equal(ExitCodes.Ok, human.Exit);
            Assert.Contains("valid", human.StdOut);
            Assert.Contains("root_kind  object", human.StdOut);
            Assert.Empty(human.StdErr);

            CliResult json = Run("--json", file);
            Assert.Equal(ExitCodes.Ok, json.Exit);
            JsonElement env = Envelope(json.StdOut);
            Assert.True(env.GetProperty("ok").GetBoolean());
            Assert.Equal("object", env.GetProperty("result").GetProperty("root_kind").GetString());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
            Assert.Empty(json.StdErr);

            string link = Path.Combine(dir, "link.json");
            File.CreateSymbolicLink(link, file);
            Assert.True(link.Length > 260);
            CliResult via = Run("--json", link);
            Assert.Equal(ExitCodes.Ok, via.Exit);
            JsonElement linkEnv = Envelope(via.StdOut);
            Assert.True(linkEnv.GetProperty("ok").GetBoolean());
            Assert.Equal("object", linkEnv.GetProperty("result").GetProperty("root_kind").GetString());
            Assert.Equal(JsonValueKind.Null, linkEnv.GetProperty("error").ValueKind);
            Assert.Empty(via.StdErr);
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    /// <summary>
    /// 命名管道的属性不是目录。元数据打开必须立刻返回 not_a_file，不能进入会阻塞的读取。
    /// </summary>
    [WindowsPipeFact]
    public void NamedPipe_IsNotAFileAndReturnsPromptly()
    {
        string name = "jsoncheck-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        string path = @"\\.\pipe\" + name;
        AssertNotAFilePromptly(path);
    }

    /// <summary>
    /// FIFO 与指向 FIFO 的符号链接在打开前拒绝。普通 JSON 文件和普通文件链接仍成功。
    /// 子进程限时，超时即杀掉，避免回归时留下阻塞的 jsoncheck。
    /// </summary>
    [UnixFifoFact]
    public void UnixFifoAndFifoLink_AreNotAFileAndReturnPromptly()
    {
        string root = Directory.CreateTempSubdirectory("jsoncheck-fifo-").FullName;
        try
        {
            string regular = Path.Combine(root, "ok.json");
            File.WriteAllText(regular, "{\"a\":1}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            string regularLink = Path.Combine(root, "ok-link.json");
            File.CreateSymbolicLink(regularLink, regular);

            CliResult humanFile = Run(regular);
            Assert.Equal(ExitCodes.Ok, humanFile.Exit);
            Assert.Contains("valid", humanFile.StdOut);
            Assert.Contains("root_kind  object", humanFile.StdOut);
            Assert.Empty(humanFile.StdErr);

            CliResult jsonLink = Run("--json", regularLink);
            Assert.Equal(ExitCodes.Ok, jsonLink.Exit);
            JsonElement linkEnv = Envelope(jsonLink.StdOut);
            Assert.True(linkEnv.GetProperty("ok").GetBoolean());
            Assert.Equal("object", linkEnv.GetProperty("result").GetProperty("root_kind").GetString());
            Assert.Equal(JsonValueKind.Null, linkEnv.GetProperty("error").ValueKind);
            Assert.Empty(jsonLink.StdErr);

            string fifo = Path.Combine(root, "pipe");
            int mk = MkFifo(fifo, 0x180);
            Assert.Equal(0, mk);
            string fifoLink = Path.Combine(root, "pipe-link");
            File.CreateSymbolicLink(fifoLink, fifo);

            AssertNotAFilePromptly(fifo);
            AssertNotAFilePromptly(fifoLink);
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    private static void AssertNotAFilePromptly(string path)
    {
        CliResult human = RunBounded(2000, path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Empty(human.StdOut);
        Assert.Contains("not a regular file", human.StdErr);
        Assert.DoesNotContain("valid", human.StdOut);

        CliResult json = RunBounded(2000, "--json", path);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_a_file", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Empty(json.StdErr);
        Assert.DoesNotContain("\"root_kind\"", json.StdOut);
    }

    /// <summary>启动 jsoncheck 子进程。超时则杀掉整棵进程树，避免 FIFO / 管道上的阻塞读取留下来。</summary>
    private static CliResult RunBounded(int timeoutMs, params string[] args)
    {
        string dir = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        string exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "jsoncheck.exe" : "jsoncheck");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process proc = Process.Start(psi)!;
        try
        {
            proc.StandardInput.Close();
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                KillProcess(proc);
                _ = stdoutTask.Wait(1000);
                _ = stderrTask.Wait(1000);
                Assert.Fail($"jsoncheck 未在 {timeoutMs}ms 内返回，已终止进程");
            }

            proc.WaitForExit();
            return new CliResult(
                proc.ExitCode,
                stdoutTask.GetAwaiter().GetResult().ReplaceLineEndings("\n"),
                stderrTask.GetAwaiter().GetResult().ReplaceLineEndings("\n"));
        }
        finally
        {
            if (!proc.HasExited)
            {
                KillProcess(proc);
            }
        }
    }

    private static void KillProcess(Process proc)
    {
        try
        {
            proc.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (NotSupportedException)
        {
            try { proc.Kill(); }
            catch (InvalidOperationException) { }
        }

        proc.WaitForExit(2000);
    }

    private static void DeleteFixture(string root)
    {
        for (int i = 0; i < 8 && Directory.Exists(root); i++)
        {
            try
            {
                Directory.Delete(root, recursive: true);
                return;
            }
            catch (IOException) when (i < 7)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (i < 7)
            {
                Thread.Sleep(50);
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "mkfifo", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MkFifo(string path, uint mode);
}

/// <summary>xUnit 2 在发现测试时写入 <see cref="FactAttribute.Skip"/>，不用 xUnit 3 的动态跳过。</summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows 保留设备名与盘符仅在 Windows 上验证";
        }
    }
}

/// <summary>xUnit 2 在发现测试时写入 <see cref="FactAttribute.Skip"/>，不用 xUnit 3 的动态跳过。</summary>
public sealed class WindowsOnlyTheoryAttribute : TheoryAttribute
{
    public WindowsOnlyTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows 保留设备名（含冒号别名）仅在 Windows 上是非法路径";
        }
    }
}

/// <summary>xUnit 2 在发现测试时写入 <see cref="FactAttribute.Skip"/>，不用 xUnit 3 的动态跳过。</summary>
public sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "这些名字在 Windows 上是保留设备，不能当作普通文件创建";
        }
    }
}

/// <summary>FIFO 只能在 Unix 上创建。Windows 上跳过，不能代替实跑验收。</summary>
public sealed class UnixFifoFactAttribute : FactAttribute
{
    public UnixFifoFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "FIFO 类型探测只在 Unix 上实跑";
        }
    }
}

/// <summary>命名管道回归只在 Windows 上实跑。</summary>
public sealed class WindowsPipeFactAttribute : FactAttribute
{
    public WindowsPipeFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "命名管道只在 Windows 上验证非阻塞拒绝";
        }
    }
}
