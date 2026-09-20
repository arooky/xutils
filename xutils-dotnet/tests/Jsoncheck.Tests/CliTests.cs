using System.Text;
using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// </summary>
public class CliTests
{
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args) => RunCore(null, null, args);

    private static CliResult RunWithStdin(string stdin, params string[] args) => RunCore(null, stdin, args);

    private static CliResult RunInCwd(string cwd, params string[] args) => RunCore(cwd, null, args);

    private static CliResult RunCore(string? cwd, string? stdin, string[] args)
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
                if (stdin is not null) Console.SetIn(new StringReader(stdin));
                int exit = Program.Main(args);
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
        Assert.Equal("jsoncheck 0.4.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("jsoncheck config.json")]
    [InlineData("jsoncheck --json -")]
    [InlineData("jsoncheck --pretty config.json")]
    [InlineData("jsoncheck --duplicate-keys dup.json")]
    [InlineData("jsoncheck a.json b.json")]
    [InlineData("jsoncheck good.json bad.json")]
    [InlineData("jsoncheck --get /a/b")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("jsoncheck", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("1    校验不通过", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("4    资源不存在", r.StdOut);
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
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
        Assert.Equal("jsoncheck", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.True(result.GetProperty("valid").GetBoolean());
        Assert.Equal("-", result.GetProperty("source").GetString());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        Assert.Equal(1, result.GetProperty("property_count").GetInt32());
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
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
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
        Assert.Equal("0.4.0", rows[0].GetProperty("version").GetString());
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
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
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
}
