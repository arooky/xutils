using System.Text;
using System.Text.Json;
using Linex;

namespace Linex.Tests;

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

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("linex-test-").FullName;

        public string Write(string relative, string content, bool crlf = false)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(path);
            if (parent is not null) Directory.CreateDirectory(parent);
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
        Assert.Equal("linex 0.3.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("linex samples/fixtures/tree/src/main.cpp")]
    [InlineData("linex --extensions md --json samples/fixtures/tree")]
    [InlineData("linex --longer-than 10 samples/fixtures/tree/src/main.cpp")]
    [InlineData("linex --histogram samples/fixtures/tree/src/main.cpp")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("linex", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("1    部分文件跳过或读失败", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("4    资源不存在", r.StdOut);
    }

    /// <summary>示例即契约：linex samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_MainCpp_CountsSingleFile()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        CliResult r = RunInCwd(tmp.Root, relative.Replace('\\', '/'));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("files      1", r.StdOut);
        Assert.Contains("lines      1", r.StdOut);
        Assert.Contains("empty      0", r.StdOut);
        Assert.Contains("nonempty   1", r.StdOut);
        Assert.Contains("longest    24", r.StdOut);
    }

    /// <summary>示例即契约：linex --extensions md --json samples/fixtures/tree</summary>
    [Fact]
    public void Example_ExtensionsJson_FiltersDirectory()
    {
        using var tmp = new TempDir();
        tmp.Write("samples/fixtures/tree/docs/README.md", "# 文档根（夹具占位）\n");
        tmp.Write("samples/fixtures/tree/docs/api/v1/reference/index.md", "# API 参考（夹具占位）\n");
        tmp.Write("samples/fixtures/tree/src/main.cpp", "int main() { return 0; }\n");
        string tree = Path.Combine("samples", "fixtures", "tree");
        CliResult r = RunInCwd(tmp.Root, "--extensions", "md", "--json", tree);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("linex", env.GetProperty("tool").GetString());
        Assert.Equal("0.3.0", env.GetProperty("version").GetString());
        Assert.Equal("linex", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal(2, result.GetProperty("files").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetInt32());
        Assert.Equal(0, result.GetProperty("empty").GetInt32());
        Assert.Equal(2, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(JsonValueKind.Array, result.GetProperty("errors").ValueKind);
        Assert.Equal(0, result.GetProperty("errors").GetArrayLength());
    }

    [Fact]
    public void Quiet_PrintsFourIntegers()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.txt", "hi\n\nthere\n");
        CliResult r = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("3 1 2 5\n", r.StdOut);
    }

    [Fact]
    public void JsonAndHuman_ShareCounts()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("mix.txt", "aa\n\nbbb\n");
        CliResult human = Run("--no-color", path);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("lines      3", human.StdOut);
        Assert.Contains("empty      1", human.StdOut);
        Assert.Contains("nonempty   2", human.StdOut);
        Assert.Contains("longest    3", human.StdOut);

        CliResult json = Run("--json", path);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(3, result.GetProperty("lines").GetInt32());
        Assert.Equal(1, result.GetProperty("empty").GetInt32());
        Assert.Equal(2, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(3, result.GetProperty("longest").GetInt32());
    }

    [Fact]
    public void CrlfFile_SameCounts()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("crlf.txt", "a\nb\n", crlf: true);
        CliResult r = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("2 0 2 1\n", r.StdOut);
    }

    [Fact]
    public void WindowsSlash_Accepted()
    {
        using var tmp = new TempDir();
        tmp.Write("sub/note.txt", "x\n");
        string mixed = tmp.Root.Replace('\\', '/') + "/sub/note.txt";
        CliResult r = Run("-q", mixed);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1 0 1 1\n", r.StdOut);
    }

    [Fact]
    public void StdinDash_CountsStream()
    {
        CliResult r = RunWithStdin("one\n\ntwo\n", "--json", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("-", result.GetProperty("items")[0].GetProperty("path").GetString());
        Assert.Equal(3, result.GetProperty("lines").GetInt32());
        Assert.Equal(1, result.GetProperty("empty").GetInt32());
    }

    [Fact]
    public void MissingFile_Exit4()
    {
        string missing = Path.Combine(Path.GetTempPath(), "linex-missing-" + Guid.NewGuid().ToString("N") + ".txt");
        CliResult r = Run(missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("does not exist", r.StdErr);
    }

    [Fact]
    public void MissingFile_JsonEnvelope()
    {
        string missing = Path.Combine(Path.GetTempPath(), "linex-missing-" + Guid.NewGuid().ToString("N") + ".txt");
        CliResult r = Run("--json", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("linex:", r.StdErr);
    }

    [Fact]
    public void InvalidUtf8_Exit3()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "bad.txt");
        File.WriteAllBytes(path, [0xFF, 0xFE, 0x00]);
        CliResult r = Run(path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("invalid UTF-8", r.StdErr);
    }

    [Fact]
    public void DirectoryBinary_PartialFailure()
    {
        using var tmp = new TempDir();
        tmp.Write("ok.txt", "hi\n");
        File.WriteAllBytes(Path.Combine(tmp.Root, "blob.bin"), [1, 0, 2, 3]);
        CliResult r = Run("--json", tmp.Root);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("partial_failure", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(1, result.GetProperty("errors").GetArrayLength());
        Assert.Equal("binary_file", result.GetProperty("errors")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void EmptyExtensions_Exit3()
    {
        using var tmp = new TempDir();
        tmp.Write("a.txt", "x\n");
        CliResult r = Run("--extensions", ".", tmp.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("extension", r.StdErr);
    }

    [Fact]
    public void Verbose_ListsEachFile()
    {
        using var tmp = new TempDir();
        tmp.Write("a.txt", "aa\n");
        tmp.Write("b.txt", "b\n");
        CliResult r = Run("-v", "--no-color", tmp.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("a.txt", r.StdOut);
        Assert.Contains("b.txt", r.StdOut);
        Assert.Contains("files      2", r.StdOut);
    }

    [Fact]
    public void ExplicitFile_IgnoresExtensionFilter()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("note.md", "hello\n");
        CliResult r = Run("-q", "--extensions", "cs", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1 0 1 5\n", r.StdOut);
    }

    /// <summary>示例即契约：linex --longer-than 10 samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_LongerThan_MainCpp()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--longer-than", "10", arg);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal($"{arg}:1 24\n", r.StdOut);
    }

    [Fact]
    public void LongerThan_Quiet_PrintsPathColonLine()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.txt", "short\nthis line is quite long\n");
        CliResult r = Run("-q", "--longer-than", "10", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal($"{path}:2\n", r.StdOut);
    }

    [Fact]
    public void LongerThan_Json_IncludesHitsAndOmitsWithoutFlag()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.txt", "aa\nbbbbbbbbbbbb\n");
        CliResult withFlag = Run("--json", "--longer-than", "3", path);
        Assert.Equal(ExitCodes.Ok, withFlag.Exit);
        JsonElement env = Envelope(withFlag.StdOut);
        Assert.Equal("0.3.0", env.GetProperty("version").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(3, result.GetProperty("longer_than").GetInt32());
        Assert.Equal(1, result.GetProperty("hits").GetArrayLength());
        Assert.Equal(path, result.GetProperty("hits")[0].GetProperty("path").GetString());
        Assert.Equal(2, result.GetProperty("hits")[0].GetProperty("line").GetInt32());
        Assert.Equal(12, result.GetProperty("hits")[0].GetProperty("length").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetInt32());

        CliResult without = Run("--json", path);
        Assert.Equal(ExitCodes.Ok, without.Exit);
        JsonElement plain = Envelope(without.StdOut).GetProperty("result");
        Assert.False(plain.TryGetProperty("longer_than", out _));
        Assert.False(plain.TryGetProperty("hits", out _));
    }

    [Fact]
    public void LongerThan_NoHits_EmptyStdout_Exit0()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.txt", "hi\n");
        CliResult r = Run("--longer-than", "100", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdOut);

        CliResult json = Run("--json", "--longer-than", "100", path);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(100, result.GetProperty("longer_than").GetInt32());
        Assert.Equal(0, result.GetProperty("hits").GetArrayLength());
    }

    [Fact]
    public void LongerThan_Negative_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.txt", "hi\n");
        CliResult r = Run("--longer-than=-1", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("invalid --longer-than", r.StdErr);

        CliResult json = Run("--json", "--longer-than=-1", path);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_longer_than", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void LongerThan_MissingValue_Exit2()
    {
        CliResult r = Run("--longer-than");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("linex:", r.StdErr);
    }

    [Fact]
    public void LongerThan_ChineseRunes_UsesScalarCount()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("zh.txt", "你好世界\n");
        CliResult r = Run("--longer-than", "3", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal($"{path}:1 4\n", r.StdOut);
    }

    [Fact]
    public void LongerThan_Crlf_SameLineNumbers()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("crlf.txt", "a\nthis is a long line\n", crlf: true);
        CliResult r = Run("-q", "--longer-than", "5", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal($"{path}:2\n", r.StdOut);
    }

    [Fact]
    public void LongerThan_EqualLength_IsNotHit()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("eq.txt", "abcd\n");
        CliResult r = Run("--longer-than", "4", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void LongerThan_Stdin_UsesDashPath()
    {
        CliResult r = RunWithStdin("short\nthis line is longer\n", "--json", "--longer-than", "8", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement hit = Envelope(r.StdOut).GetProperty("result").GetProperty("hits")[0];
        Assert.Equal("-", hit.GetProperty("path").GetString());
        Assert.Equal(2, hit.GetProperty("line").GetInt32());
    }

    /// <summary>示例即契约：linex --histogram samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_Histogram_MainCpp()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--histogram", "--no-color", arg);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0-40       1\n41-80      0\n81-120     0\n121+       0\n", r.StdOut);
    }

    [Fact]
    public void Histogram_SyntheticShortAndLong_BucketCounts()
    {
        using var tmp = new TempDir();
        string path = tmp.Write(
            "hist.txt",
            "\n" +
            new string('a', 40) + "\n" +
            new string('b', 41) + "\n" +
            new string('c', 80) + "\n" +
            new string('d', 81) + "\n" +
            new string('e', 120) + "\n" +
            new string('f', 121) + "\n");
        CliResult quiet = Run("-q", "--histogram", path);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("2 2 2 1\n", quiet.StdOut);

        CliResult json = Run("--json", "--histogram", path);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("0.3.0", env.GetProperty("version").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(7, result.GetProperty("lines").GetInt32());
        JsonElement hist = result.GetProperty("histogram");
        Assert.Equal(2, hist.GetProperty("0-40").GetInt32());
        Assert.Equal(2, hist.GetProperty("41-80").GetInt32());
        Assert.Equal(2, hist.GetProperty("81-120").GetInt32());
        Assert.Equal(1, hist.GetProperty("121+").GetInt32());
        JsonElement item = result.GetProperty("items")[0];
        Assert.False(item.TryGetProperty("bucket0_to40", out _));
        Assert.False(item.TryGetProperty("0-40", out _));
        Assert.False(item.TryGetProperty("histogram", out _));
    }

    [Fact]
    public void Histogram_OmitsJsonKeyWithoutFlag()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.txt", "hi\n");
        CliResult r = Run("--json", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.False(result.TryGetProperty("histogram", out _));
    }

    [Fact]
    public void Histogram_EmptyFile_AllZero()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("empty.txt", "");
        CliResult r = Run("-q", "--histogram", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Fact]
    public void Histogram_EmptyLine_CountsInFirstBucket()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("blank.txt", "\n  \n");
        CliResult r = Run("-q", "--histogram", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("2 0 0 0\n", r.StdOut);
    }

    [Fact]
    public void Histogram_ChineseRunes_UseScalarCount()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("zh.txt", new string('你', 41) + "\n");
        CliResult r = Run("-q", "--histogram", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 1 0 0\n", r.StdOut);
    }

    [Fact]
    public void Histogram_Crlf_SameBucketsAsLf()
    {
        using var tmp = new TempDir();
        string lf = tmp.Write("lf.txt", new string('x', 41) + "\n" + new string('y', 121) + "\n");
        string crlf = tmp.Write("crlf.txt", new string('x', 41) + "\n" + new string('y', 121) + "\n", crlf: true);
        CliResult a = Run("-q", "--histogram", lf);
        CliResult b = Run("-q", "--histogram", crlf);
        Assert.Equal(ExitCodes.Ok, a.Exit);
        Assert.Equal(a.StdOut, b.StdOut);
        Assert.Equal("0 1 0 1\n", a.StdOut);
    }

    [Fact]
    public void Histogram_WithLongerThan_Exit2()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.txt", "hi\n");
        CliResult r = Run("--histogram", "--longer-than", "10", path);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("cannot combine --histogram with --longer-than", r.StdErr);

        CliResult json = Run("--json", "--histogram", "--longer-than", "3", path);
        Assert.Equal(ExitCodes.Usage, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }
}
