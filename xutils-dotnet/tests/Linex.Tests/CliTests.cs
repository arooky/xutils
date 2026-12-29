using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Linex;

namespace Linex.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// </summary>
public partial class CliTests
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
                CommandRuntime.PrepareStdinCapture();
                if (cwd is not null) Environment.CurrentDirectory = cwd;
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                if (stdin is not null) Console.SetIn(new StringReader(stdin));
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

        public string WriteBytes(string relative, byte[] content)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(path);
            if (parent is not null) Directory.CreateDirectory(parent);
            File.WriteAllBytes(path, content);
            return path;
        }

        /// <summary>
        /// 创建目录重解析点。Windows 用真实 junction（仅此时启动 cmd.exe / mklink /J）；
        /// Unix 用真实目录符号链接，不调用 cmd.exe。
        /// </summary>
        public string DirectoryReparse(string relative, string target)
        {
            string link = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(link);
            if (parent is not null) Directory.CreateDirectory(parent);

            if (OperatingSystem.IsWindows())
            {
                CreateWindowsJunction(link, target);
            }
            else
            {
                Directory.CreateSymbolicLink(link, target);
            }

            FileAttributes attr = File.GetAttributes(link);
            Assert.True((attr & FileAttributes.ReparsePoint) != 0, $"不是重解析点：{link}");
            if (OperatingSystem.IsWindows())
            {
                Assert.True((attr & FileAttributes.Directory) != 0, $"junction 未带目录属性：{link}");
            }

            return link;
        }

        private static void CreateWindowsJunction(string link, string target)
        {
            var start = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("mklink");
            start.ArgumentList.Add("/J");
            start.ArgumentList.Add(link);
            start.ArgumentList.Add(target);
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 cmd");
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(15_000);
            Assert.True(
                process.HasExited && process.ExitCode == 0 && Directory.Exists(link),
                $"无法创建 junction：{stderr}");
        }

        public void Dispose() => DeleteWithoutFollowing(Root);

        /// <summary>只删除链接本身，不跟随 junction / 目录符号链接。</summary>
        private static void DeleteWithoutFollowing(string path)
        {
            try
            {
                var dir = new DirectoryInfo(path);
                if (!dir.Exists)
                {
                    return;
                }

                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    dir.Delete();
                    return;
                }

                foreach (FileInfo file in dir.EnumerateFiles())
                {
                    file.Delete();
                }

                foreach (DirectoryInfo child in dir.EnumerateDirectories())
                {
                    DeleteWithoutFollowing(child.FullName);
                }

                dir.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("linex 0.8.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("linex notes.txt")]
    [InlineData("linex -v notes.txt")]
    [InlineData("linex --json a.txt b.txt")]
    [InlineData("linex --extensions cs,md src/")]
    [InlineData("linex --longer-than 80 notes.txt")]
    [InlineData("linex --histogram notes.txt")]
    [InlineData("linex --text-metrics -")]
    [InlineData("linex --completion bash > linex-completion.bash")]
    [InlineData("linex --man > linex.1")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult result = Run("--help");
        Assert.Equal(0, result.Exit);Assert.Contains(expectedExample,result.StdOut);Assert.Empty(result.StdErr);
    }
    [Fact]
    public void Help_IsTaskFocused_ManualKeepsErrorReference()
    {
        CliResult result = Run("--help");
        Assert.StartsWith("统计文本行数、查找超长行，并汇总文件或目录。",result.StdOut);
        string[] firstLines = result.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("linex notes.txt", firstLines);
        Assert.Contains("linex --longer-than 80 notes.txt", firstLines);
        Assert.Contains("linex -v notes.txt", firstLines);
        Assert.Contains("互斥",result.StdOut);Assert.Contains("查看版本",result.StdOut);
        Assert.DoesNotContain("envelope",result.StdOut);Assert.DoesNotContain("退出码:",result.StdOut);
        Assert.Contains(".SH EXIT STATUS",Run("--man").StdOut);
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
        Assert.Equal("0.8.0", env.GetProperty("version").GetString());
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
    public void RepeatedExtensions_AccumulateWithoutConsumingPositionalPaths()
    {
        using var tmp = new TempDir();
        tmp.Write("tree/a.TXT", "a\n");
        tmp.Write("tree/deep/b.md", "b\n");
        string explicitFile = tmp.Write("c.cs", "c\n");
        string tree = Path.Combine(tmp.Root, "tree");
        CliResult result = Run("--json", "-e", "txt", "--extensions", ".MD,TXT", tree, explicitFile);
        Assert.Equal(ExitCodes.Ok, result.Exit);
        Assert.Equal(3, Envelope(result.StdOut).GetProperty("result").GetProperty("files").GetInt32());
        Assert.Equal("", result.StdErr);
        foreach (string[] args in new[]
        {
            new[] { "-e" },
            new[] { "-e", "txt", "--extensions" },
            new[] { "-e", "--extensions", "txt" },
            new[] { "-e", "txt", "--extensions", "--json" },
        })
        {
            CliResult missing = Run(args);
            Assert.True(missing.Exit == ExitCodes.Usage, $"{string.Join(' ', args)}: {missing.StdErr}");
            Assert.Equal("", missing.StdOut);
            Assert.NotEmpty(missing.StdErr);
        }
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
        Assert.Equal("0.8.0", env.GetProperty("version").GetString());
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
    public void LongestAt_OrdersTiesByPathThenLine_AndCountsScalars()
    {
        using var tmp = new TempDir();
        tmp.Write("b.txt", "1234\n");
        tmp.Write("a.txt", "A中😀\n中😀e\u0301\nabcd");
        var hits = RunInCwd(tmp.Root, "--longer-than", "3", "b.txt", "a.txt");
        Assert.Equal("a.txt:2 4\na.txt:3 4\nb.txt:1 4\n", hits.StdOut);
        Assert.Empty(RunInCwd(tmp.Root, "--longer-than", "4", "a.txt").StdOut);
        var verbose = RunInCwd(tmp.Root, "-v", "b.txt", "a.txt");
        Assert.Contains("longest_at a.txt:2\n", verbose.StdOut);
        var json = RunInCwd(tmp.Root, "--json", "b.txt", "a.txt");
        var location = Envelope(json.StdOut).GetProperty("result").GetProperty("longest_at");
        Assert.Equal("a.txt", location.GetProperty("path").GetString());
        Assert.Equal(2, location.GetProperty("line").GetInt32());
        Assert.Equal(4, location.GetProperty("length").GetInt32());
    }

    [Fact]
    public void LongestAt_SkipsFilesWithNoLines_EvenForLengthZero()
    {
        using var tmp = new TempDir();
        tmp.Write("a.txt", "");
        tmp.Write("b.txt", "\n\n");
        var empty = RunInCwd(tmp.Root, "--json", "a.txt");
        Assert.Equal(JsonValueKind.Null, Envelope(empty.StdOut).GetProperty("result").GetProperty("longest_at").ValueKind);
        Assert.Contains("longest_at 无行\n", RunInCwd(tmp.Root, "-v", "a.txt").StdOut);
        var result = Envelope(RunInCwd(tmp.Root, "--json", "a.txt", "b.txt").StdOut).GetProperty("result");
        Assert.Equal("a.txt", result.GetProperty("longest_path").GetString());
        var location = result.GetProperty("longest_at");
        Assert.Equal("b.txt", location.GetProperty("path").GetString());
        Assert.Equal(1, location.GetProperty("line").GetInt32());
        Assert.Equal(0, location.GetProperty("length").GetInt32());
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
        Assert.Equal("0.8.0", env.GetProperty("version").GetString());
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

    [Fact]
    public void EmptyFile_QuietSummary_IsZero()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("empty.txt", "");
        CliResult r = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Fact]
    public void TrailingNewlineAndBareLine_SameCounts()
    {
        using var tmp = new TempDir();
        string withNl = tmp.Write("nl.txt", "a\n");
        string bare = tmp.Write("bare.txt", "a");
        CliResult a = Run("-q", withNl);
        CliResult b = Run("-q", bare);
        Assert.Equal(ExitCodes.Ok, a.Exit);
        Assert.Equal("1 0 1 1\n", a.StdOut);
        Assert.Equal(a.StdOut, b.StdOut);
    }

    [Fact]
    public void MixedNewlines_FileCountsFourLines()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("mix.txt", "a\nb\r\nc\rd"u8.ToArray());
        CliResult human = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal("4 0 4 1\n", human.StdOut);

        CliResult json = Run("--json", path);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(4, result.GetProperty("lines").GetInt32());
        Assert.Equal(0, result.GetProperty("empty").GetInt32());
        Assert.Equal(1, result.GetProperty("longest").GetInt32());
    }

    [Fact]
    public void Utf8Bom_StrippedBeforeCount()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("bom.txt", [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n']);
        CliResult r = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1 0 1 1\n", r.StdOut);
    }

    [Fact]
    public void NonBmpAndCombining_UseRuneCount()
    {
        using var tmp = new TempDir();
        string emoji = tmp.Write("emoji.txt", "\U0001F600\n");
        string combining = tmp.Write("comb.txt", "e\u0301\n");
        CliResult emojiQuiet = Run("-q", emoji);
        Assert.Equal("1 0 1 1\n", emojiQuiet.StdOut);
        CliResult hit = Run("--longer-than", "0", emoji);
        Assert.Equal($"{emoji}:1 1\n", hit.StdOut);
        CliResult miss = Run("--longer-than", "1", emoji);
        Assert.Equal("", miss.StdOut);

        CliResult comb = Run("-q", "--histogram", combining);
        Assert.Equal("1 0 0 0\n", comb.StdOut);
        CliResult combJson = Run("--json", combining);
        Assert.Equal(2, Envelope(combJson.StdOut).GetProperty("result").GetProperty("longest").GetInt32());
    }

    [Fact]
    public void UnicodeWhitespace_EmptyButBucketFollowsLength()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("ws.txt", new string('\u3000', 41) + "\n");
        CliResult quiet = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("1 1 0 41\n", quiet.StdOut);

        CliResult hist = Run("--json", "--histogram", path);
        JsonElement result = Envelope(hist.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("empty").GetInt32());
        Assert.Equal(0, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(1, result.GetProperty("histogram").GetProperty("41-80").GetInt32());
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
    }

    [Fact]
    public void DirectoryInvalidUtf8_PartialFailure_KeepsSuccessfulFile()
    {
        using var tmp = new TempDir();
        tmp.Write("ok.txt", "ab\n\n");
        tmp.WriteBytes("bad.txt", [0x80]);
        CliResult human = Run("-q", "--no-color", tmp.Root);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Equal("2 1 1 2\n", human.StdOut);

        CliResult json = Run("--json", tmp.Root);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("partial_failure", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetInt32());
        Assert.Equal(1, result.GetProperty("empty").GetInt32());
        Assert.Equal(1, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(2, result.GetProperty("longest").GetInt32());
        Assert.Equal("invalid_encoding", result.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.Contains("ok.txt", result.GetProperty("items")[0].GetProperty("path").GetString());
    }

    [Fact]
    public void ExplicitNulFile_IsText_DirectoryNul_IsBinary()
    {
        using var tmp = new TempDir();
        byte[] payload = "a\0b\n"u8.ToArray();
        string file = tmp.WriteBytes("explicit.txt", payload);
        CliResult explicitFile = Run("-q", file);
        Assert.Equal(ExitCodes.Ok, explicitFile.Exit);
        Assert.Equal("1 0 1 3\n", explicitFile.StdOut);

        string dir = Path.Combine(tmp.Root, "tree");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "blob.bin"), payload);
        tmp.Write("tree/ok.txt", "z\n");
        CliResult scanned = Run("--json", dir);
        Assert.Equal(ExitCodes.ResultNo, scanned.Exit);
        JsonElement result = Envelope(scanned.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        Assert.Equal("binary_file", result.GetProperty("errors")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void DirectoryNul_OnlyWithinFirst8KiB()
    {
        using var tmp = new TempDir();
        string dir = Path.Combine(tmp.Root, "scan");
        Directory.CreateDirectory(dir);

        byte[] after = new byte[8194];
        Array.Fill(after, (byte)'x');
        after[8192] = 0;
        after[8193] = (byte)'\n';
        File.WriteAllBytes(Path.Combine(dir, "after.txt"), after);

        byte[] within = new byte[8192];
        Array.Fill(within, (byte)'y');
        within[8191] = 0;
        File.WriteAllBytes(Path.Combine(dir, "within.bin"), within);

        CliResult r = Run("--json", dir);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        Assert.Equal(8193, result.GetProperty("longest").GetInt32());
        Assert.Equal("binary_file", Assert.Single(result.GetProperty("errors").EnumerateArray()).GetProperty("code").GetString());
        Assert.Contains("within.bin", result.GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public void DirectoryReparse_DoesNotFollowEscapeOrCycle()
    {
        using var tmp = new TempDir();
        string scan = Path.Combine(tmp.Root, "scan");
        string outside = Path.Combine(tmp.Root, "outside");
        Directory.CreateDirectory(scan);
        Directory.CreateDirectory(outside);
        tmp.Write("scan/keep.txt", "yes\n");
        tmp.Write("scan/sub/inner.txt", "zz\n");
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "SECRET-NOT-COUNTED\n", new UTF8Encoding(false));
        tmp.DirectoryReparse("scan/jump", outside);
        tmp.DirectoryReparse("scan/loop", scan);

        CliResult r = Run("--json", "-q", scan);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("files").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetInt32());
        Assert.Equal(0, result.GetProperty("empty").GetInt32());
        Assert.Equal(3, result.GetProperty("longest").GetInt32());
        Assert.Equal(0, result.GetProperty("errors").GetArrayLength());
        string blob = r.StdOut;
        Assert.DoesNotContain("SECRET-NOT-COUNTED", blob);
        Assert.DoesNotContain("secret.txt", blob);
    }

    [Fact]
    public void ExplicitDirectoryReparse_IsNotAFile()
    {
        using var tmp = new TempDir();
        const string contentMarker = "LINEX-REPARSE-PRIVATE-CONTENT-7F2D";
        tmp.Write("target/a.txt", contentMarker + "\n");
        string link = tmp.DirectoryReparse("link", Path.Combine(tmp.Root, "target"));
        CliResult human = Run(link);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("not a regular file", human.StdErr);

        CliResult json = Run("--json", link);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("not_a_file", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain(contentMarker, json.StdOut);
    }

    /// <summary>
    /// 文件符号链接：目录展开不跟随，显式路径退出 3。
    /// 探测失败时由 <see cref="FileSymlinkFactAttribute"/> 设置 Fact.Skip，xUnit 2 会把它报成跳过。
    /// </summary>
    [FileSymlinkFact]
    public void FileSymlink_NotFollowedWhenPresent()
    {
        using var tmp = new TempDir();
        string real = tmp.Write("scan/real.txt", "real\n");
        string link = Path.Combine(tmp.Root, "scan", "link.txt");
        string explicitLink = Path.Combine(tmp.Root, "explicit-link.txt");
        File.CreateSymbolicLink(link, real);
        File.CreateSymbolicLink(explicitLink, real);

        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        CliResult scanned = Run("--json", Path.Combine(tmp.Root, "scan"));
        Assert.Equal(ExitCodes.Ok, scanned.Exit);
        JsonElement result = Envelope(scanned.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        Assert.DoesNotContain("link.txt", scanned.StdOut);

        CliResult explicitFile = Run(explicitLink);
        Assert.Equal(ExitCodes.InvalidInput, explicitFile.Exit);
        Assert.Contains("not a regular file", explicitFile.StdErr);
        Assert.Equal("", explicitFile.StdOut);
    }

    /// <summary>
    /// 子目录无权列出时，同层已成功的文件仍计入。Windows 对当前用户拒绝 ListDirectory；
    /// Unix 去掉该目录的读和执行位。先确认枚举确实抛出 UnauthorizedAccessException，再跑 linex。
    /// </summary>
    [Fact]
    public void DeniedChildDirectory_KeepsSuccessfulFiles()
    {
        using var tmp = new TempDir();
        tmp.Write("scan/ok.txt", "yes\n");
        tmp.Write("scan/later.txt", "zz\n");
        string secret = tmp.Write("scan/locked/secret.txt", "SECRET-NOT-COUNTED\n");
        string locked = Path.GetDirectoryName(secret)!;
        string scan = Path.Combine(tmp.Root, "scan");
        using var denial = DirectoryListDenial.Apply(locked);
        Assert.Throws<UnauthorizedAccessException>(() => Directory.EnumerateFileSystemEntries(locked).Count());

        CliResult quiet = Run("-q", scan);
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("2 0 2 3\n", quiet.StdOut);
        Assert.DoesNotContain("SECRET-NOT-COUNTED", quiet.StdOut);

        CliResult json = Run("--json", scan);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("partial_failure", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(2, result.GetProperty("files").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetInt32());
        Assert.Equal(0, result.GetProperty("empty").GetInt32());
        Assert.Equal(2, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(3, result.GetProperty("longest").GetInt32());
        Assert.Equal(2, result.GetProperty("items").GetArrayLength());
        string items = result.GetProperty("items").ToString();
        Assert.Contains("ok.txt", items);
        Assert.Contains("later.txt", items);
        JsonElement error = Assert.Single(result.GetProperty("errors").EnumerateArray());
        Assert.Equal("permission_denied", error.GetProperty("code").GetString());
        Assert.Contains("locked", error.GetProperty("path").GetString());
        Assert.DoesNotContain("SECRET-NOT-COUNTED", json.StdOut);
    }

    /// <summary>
    /// 代表性较大文件：200×8192 字节的 "a\n"（819200 行），再加 1 个空行与 1 行 150 个 b。
    /// 合计 819202 行、1638552 字节。只证明这一规模，不承诺任意大小。
    /// </summary>
    [Fact]
    public void LargeFile_KnownLineCounts()
    {
        const int chunks = 200;
        const int chunkBytes = 8192;
        const int expectedBytes = chunks * chunkBytes + 1 + 151;
        const int expectedLines = chunks * (chunkBytes / 2) + 2;
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "large.txt");
        byte[] chunk = new byte[chunkBytes];
        for (int i = 0; i < chunk.Length; i += 2)
        {
            chunk[i] = (byte)'a';
            chunk[i + 1] = (byte)'\n';
        }

        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 65536))
        {
            for (int i = 0; i < chunks; i++)
            {
                stream.Write(chunk);
            }

            stream.WriteByte((byte)'\n');
            stream.Write(Encoding.UTF8.GetBytes(new string('b', 150) + "\n"));
        }

        Assert.Equal(expectedBytes, new FileInfo(path).Length);

        CliResult quiet = Run("-q", path);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal($"{expectedLines} 1 {expectedLines - 1} 150\n", quiet.StdOut);

        CliResult json = Run("--json", "--histogram", path);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(expectedLines, result.GetProperty("lines").GetInt32());
        Assert.Equal(1, result.GetProperty("empty").GetInt32());
        Assert.Equal(expectedLines - 1, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(150, result.GetProperty("longest").GetInt32());
        JsonElement hist = result.GetProperty("histogram");
        Assert.Equal(expectedLines - 1, hist.GetProperty("0-40").GetInt32());
        Assert.Equal(0, hist.GetProperty("41-80").GetInt32());
        Assert.Equal(0, hist.GetProperty("81-120").GetInt32());
        Assert.Equal(1, hist.GetProperty("121+").GetInt32());
    }

    [Fact]
    public void StdinPipe_InvalidUtf8_Exit3()
    {
        CliResult human = RunPipe([0xFF, 0xFE], "-");
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid UTF-8", human.StdErr);

        CliResult json = RunPipe([0x80], "--json", "-");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void StdinPipe_BomAndCjk_CountsRunes()
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, 0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, (byte)'\n'];
        CliResult r = RunPipe(payload, "--json", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        Assert.Equal(2, result.GetProperty("longest").GetInt32());
        Assert.Equal("-", result.GetProperty("items")[0].GetProperty("path").GetString());
    }

    private static CliResult RunPipe(byte[] stdin, params string[] args)
    {
        string exe = LinexExe();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false, true),
            StandardErrorEncoding = new UTF8Encoding(false, true),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 linex");
        process.StandardInput.BaseStream.Write(stdin);
        process.StandardInput.Close();
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(20_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("linex 管道测试超时");
        }

        return new CliResult(
            process.ExitCode,
            stdout.ReplaceLineEndings("\n"),
            stderr.ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// 显式 FIFO 与 /dev/null 必须在打开前退出 3；目录里的 FIFO 静默跳过。
    /// 外部进程带时限，超时杀掉进程树。进程内 ReadAllBytes 会卡住测试宿主。
    /// </summary>
    [LinuxOnlyFact]
    public void LinuxNonRegularFile_DoesNotBlock()
    {
        string root = Directory.CreateTempSubdirectory("linex-fifo-").FullName;
        try
        {
            string scan = Path.Combine(root, "scan");
            Directory.CreateDirectory(scan);
            string keep = Path.Combine(scan, "keep.txt");
            File.WriteAllText(keep, "yes\n");
            string fifo = Path.Combine(scan, "skip-me.fifo");
            CreateFifo(fifo);
            string socketPath = Path.Combine(scan, "skip.sock");
            using (var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix,
                System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
                socket.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));

            CliResult explicitJson = RunBounded(FifoBoundMs, "--json", fifo);
            Assert.Equal(ExitCodes.InvalidInput, explicitJson.Exit);
            JsonElement explicitEnv = Envelope(explicitJson.StdOut);
            Assert.False(explicitEnv.GetProperty("ok").GetBoolean());
            Assert.Equal("not_a_file", explicitEnv.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, explicitEnv.GetProperty("result").ValueKind);

            CliResult scanned = RunBounded(FifoBoundMs, "--json", scan);
            Assert.Equal(ExitCodes.Ok, scanned.Exit);
            JsonElement result = Envelope(scanned.StdOut).GetProperty("result");
            Assert.Equal(1, result.GetProperty("files").GetInt32());
            Assert.Equal(1, result.GetProperty("items").GetArrayLength());
            Assert.Contains("keep.txt", result.GetProperty("items")[0].GetProperty("path").GetString());
            Assert.DoesNotContain("skip-me.fifo", result.GetProperty("items").ToString());
            Assert.DoesNotContain("skip.sock", result.GetProperty("items").ToString());
            Assert.Equal(0, result.GetProperty("errors").GetArrayLength());

            if (File.Exists("/dev/null"))
            {
                CliResult device = RunBounded(FifoBoundMs, "--json", "/dev/null");
                Assert.Equal(ExitCodes.InvalidInput, device.Exit);
                JsonElement deviceEnv = Envelope(device.StdOut);
                Assert.False(deviceEnv.GetProperty("ok").GetBoolean());
                Assert.Equal("not_a_file", deviceEnv.GetProperty("error").GetProperty("code").GetString());
                Assert.Equal(JsonValueKind.Null, deviceEnv.GetProperty("result").ValueKind);
            }
        }
        finally
        {
            DeleteOwnedFifoFixture(root);
        }
    }

    private const int FifoBoundMs = 5_000;

    private static void CreateFifo(string path)
    {
        var start = new ProcessStartInfo("mkfifo")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add("600");
        start.ArgumentList.Add(path);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 mkfifo");
        Task<string> error = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(FifoBoundMs))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(FifoBoundMs);
            throw new TimeoutException("mkfifo 超时，已终止");
        }

        if (!error.Wait(FifoBoundMs))
        {
            throw new TimeoutException("mkfifo 错误输出未排空");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"mkfifo 失败：{error.Result}");
        }
    }

    /// <summary>外部 linex。先等退出再读完输出；超时则杀掉整个进程树，避免卡在 FIFO 的 open 上。</summary>
    private static CliResult RunBounded(int timeoutMs, params string[] args)
    {
        var start = new ProcessStartInfo(LinexExe())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 linex");
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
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

            if (!Task.WaitAll([stdout, stderr], timeoutMs))
            {
                throw new TimeoutException("linex 输出未在期限内排空");
            }

            if (!exited)
            {
                throw new TimeoutException("linex 在期限内未退出，已终止进程树");
            }

            return new CliResult(
                process.ExitCode,
                stdout.Result.ReplaceLineEndings("\n"),
                stderr.Result.ReplaceLineEndings("\n"));
        }
        finally
        {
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
        }
    }

    private static void DeleteOwnedFifoFixture(string root)
    {
        string name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!name.StartsWith("linex-fifo-", StringComparison.Ordinal) || !Directory.Exists(root))
        {
            return;
        }

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(root, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static string LinexExe()
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
        string config = baseDir.Parent!.Name;
        string file = OperatingSystem.IsWindows() ? "linex.exe" : "linex";
        string exe = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Linex", "bin", config, "net10.0", file));
        Assert.True(File.Exists(exe), $"找不到 linex 可执行文件：{exe}");
        return exe;
    }
}

/// <summary>仅 Linux 执行；其他平台 Skip。FIFO 不能在发现阶段直接 return，否则会被记成通过。</summary>
internal sealed class LinuxOnlyFactAttribute : FactAttribute
{
    public LinuxOnlyFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "需要 Linux 实跑 FIFO";
        }
    }
}

/// <summary>
/// 文件符号链接可创建时运行用例；否则设置 <see cref="FactAttribute.Skip"/>。
/// xUnit 2.9 在发现阶段读取 Skip，测试报告为跳过，而不是通过。
/// </summary>
internal sealed class FileSymlinkFactAttribute : FactAttribute
{
    private static readonly string? ProbeSkipReason = ProbeFileSymlink();

    public FileSymlinkFactAttribute()
    {
        if (ProbeSkipReason is not null)
        {
            Skip = ProbeSkipReason;
        }
    }

    private static string? ProbeFileSymlink()
    {
        string root = Path.Combine(Path.GetTempPath(), "linex-symlink-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string target = Path.Combine(root, "target.txt");
            File.WriteAllText(target, "x");
            string link = Path.Combine(root, "link.txt");
            File.CreateSymbolicLink(link, target);
            if ((File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0)
            {
                return "文件符号链接已创建，但没有 ReparsePoint 属性";
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return $"本机无法创建文件符号链接（{e.GetType().Name}: {e.Message}）";
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>让一个目录无法被列出，Dispose 时恢复。Windows 拒绝 ListDirectory；Unix 去掉读和执行位。</summary>
internal sealed class DirectoryListDenial : IDisposable
{
    private readonly string _directory;
    private readonly FileSystemAccessRule? _deny;

    private DirectoryListDenial(string directory, FileSystemAccessRule? deny)
    {
        _directory = directory;
        _deny = deny;
    }

    internal static DirectoryListDenial Apply(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            SecurityIdentifier user = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException("当前进程没有 Windows 用户 SID，无法构造目录拒绝访问");
            var deny = new FileSystemAccessRule(
                user,
                FileSystemRights.ListDirectory,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Deny);
            var info = new DirectoryInfo(directory);
            DirectorySecurity security = info.GetAccessControl();
            security.AddAccessRule(deny);
            info.SetAccessControl(security);
            return new DirectoryListDenial(directory, deny);
        }

        File.SetUnixFileMode(
            directory,
            UnixFileMode.UserWrite);
        return new DirectoryListDenial(directory, deny: null);
    }

    public void Dispose()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var info = new DirectoryInfo(_directory);
                DirectorySecurity security = info.GetAccessControl();
                if (_deny is not null)
                {
                    security.RemoveAccessRule(_deny);
                }

                info.SetAccessControl(security);
                return;
            }

            File.SetUnixFileMode(
                _directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }
}
