using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Envx.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向与进程环境块均为 I/O，全部用例经全局锁串行执行；
/// 测试变量用 SetEnvironmentVariable 实写，禁止把查找当成纯计算。
/// </summary>
public partial class CliTests
{
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args)
    {
        lock (Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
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
            }
        }
    }

    private static CliResult RunIn(string cwd, params string[] args)
    {
        lock (Gate)
        {
            string oldCwd = Directory.GetCurrentDirectory();
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Directory.SetCurrentDirectory(cwd);
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                int exit = Program.Run(args);
                return new CliResult(
                    exit,
                    outWriter.ToString().ReplaceLineEndings("\n"),
                    errWriter.ToString().ReplaceLineEndings("\n"));
            }
            finally
            {
                Directory.SetCurrentDirectory(oldCwd);
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private static string UniqueName() => "ENVX_TEST_" + Guid.NewGuid().ToString("N");

    private sealed class EnvVar : IDisposable
    {
        public string Name { get; }

        public EnvVar(string name, string? value, bool empty = false)
        {
            Name = name;
            if (empty)
            {
                SetEmpty(name);
            }
            else
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose() => Environment.SetEnvironmentVariable(Name, null);

        private static void SetEmpty(string name)
        {
            if (OperatingSystem.IsWindows())
            {
                if (!NativeSetEnvironmentVariable(name, ""))
                {
                    throw new InvalidOperationException("failed to set empty environment variable");
                }
            }
            else
            {
                Environment.SetEnvironmentVariable(name, "");
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "SetEnvironmentVariableW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool NativeSetEnvironmentVariable(string lpName, string lpValue);
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("envx-test-").FullName;

        public string Dir(string relative)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(path);
            return path;
        }

        public string WriteFile(string relative, string contents)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            System.IO.File.WriteAllText(path, contents);
            return path;
        }

        public string WriteBytes(string relative, byte[] contents)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            System.IO.File.WriteAllBytes(path, contents);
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
        Assert.Equal("envx 0.9.2\n", r.StdOut);
    }

    [Fact]
    public void Help_ContainsExamples()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("示例:", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("envx PATH", firstLines);
        Assert.Contains("选项:", r.StdOut);
        Assert.DoesNotContain("Usage:", r.StdOut);
        Assert.DoesNotContain("Description:", r.StdOut);
        Assert.Contains("envx PATH", r.StdOut);
        Assert.Contains("envx --split PATH", r.StdOut);
        Assert.Contains("envx --file .env FOO", r.StdOut);
        Assert.Contains("envx --file - FOO", r.StdOut);
        Assert.Contains("envx -q", r.StdOut);
        Assert.Contains("envx --completion bash > envx-completion.bash", r.StdOut);
        Assert.Contains("envx --man > envx.1", r.StdOut);
    }

    [Fact]
    public void Help_KeepsBusinessResultAndMovesErrorsToManual()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("0 已设置（含空值），1 未设置", r.StdOut);
        foreach (string term in new[] { "退出码:", "用法错误", "输入无效", "权限不足", "envelope", "机器轨", "原始 stdin", "Show help", "Show version" })
            Assert.DoesNotContain(term, r.StdOut);
        Assert.Contains("查看用法和示例", r.StdOut);
        Assert.Contains("查看版本", r.StdOut);
        CliResult manual = Run("--man");
        Assert.Equal(0, manual.Exit);
        foreach (string value in new[] { ".B 0", ".B 1", ".B 2", ".B 3", ".B 4", ".B 5", "用法错误", "标准流读写失败" }) Assert.Contains(value, manual.StdOut);
    }

    /// <summary>示例即契约：envx（无参数列出；环境块是 I/O）。</summary>
    [Fact]
    public void Example_List_NoArgs()
    {
        // PATH 由隔离子进程显式构造，不读取宿主环境。
        CliResult r = RunExternal(null, true, null, false, 20_000, null, []);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"(?im)^PATH$", r.StdOut);
        Assert.DoesNotMatch(@"name\s+PATH", r.StdOut);
    }

    /// <summary>示例即契约：envx PATH（环境块是 I/O）。</summary>
    [Fact]
    public void Example_Path_ExistsExit0()
    {
        // PATH 使用显式合成环境块。
        CliResult r = RunExternal(null, true, null, false, 20_000, null, ["--no-color", "PATH"]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"name\s+PATH", r.StdOut);
        Assert.Matches(@"exists\s+true", r.StdOut);
        Assert.Contains("value", r.StdOut);
    }

    /// <summary>示例即契约：envx --json PATH。</summary>
    [Fact]
    public void Example_Path_JsonShape()
    {
        // PATH 使用显式合成环境块。
        CliResult r = RunExternal(null, true, null, false, 20_000, null, ["--json", "PATH"]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("envx", env.GetProperty("tool").GetString());
        Assert.Equal("0.9.2", env.GetProperty("version").GetString());
        Assert.Equal("envx", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        JsonElement result = env.GetProperty("result");
        Assert.Equal("PATH", result.GetProperty("name").GetString());
        Assert.Equal("process", result.GetProperty("target").GetString());
        Assert.True(result.GetProperty("exists").GetBoolean());
        Assert.False(string.IsNullOrEmpty(result.GetProperty("value").GetString()));
        Assert.False(result.GetProperty("split").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("entries").ValueKind);
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
    }

    [Fact]
    public void SetVar_ExistsExit0_JsonOk()
    {
        using var env = new EnvVar(UniqueName(), "hello");
        CliResult r = Run("--json", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement envJson = Envelope(r.StdOut);
        Assert.True(envJson.GetProperty("ok").GetBoolean());
        Assert.Equal("hello", envJson.GetProperty("result").GetProperty("value").GetString());
        Assert.True(envJson.GetProperty("result").GetProperty("exists").GetBoolean());
    }

    [Fact]
    public void UnsetVar_Exit1_NotSet()
    {
        string name = UniqueName();
        Environment.SetEnvironmentVariable(name, null);
        CliResult human = Run("--no-color", name);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Matches(@"exists\s+false", human.StdOut);
        Assert.DoesNotContain("value", human.StdOut);

        CliResult json = Run("--json", name);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_set", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(env.GetProperty("result").GetProperty("exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").GetProperty("value").ValueKind);
    }

    [Fact]
    public void EmptyValue_ExistsExit0()
    {
        using var env = new EnvVar(UniqueName(), value: null, empty: true);
        CliResult r = Run("--json", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement envJson = Envelope(r.StdOut);
        Assert.True(envJson.GetProperty("ok").GetBoolean());
        Assert.Equal("", envJson.GetProperty("result").GetProperty("value").GetString());
        Assert.True(envJson.GetProperty("result").GetProperty("exists").GetBoolean());
    }

    [Fact]
    public void Quiet_PrintsValue()
    {
        using var env = new EnvVar(UniqueName(), "only-value");
        CliResult r = Run("-q", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("only-value\n", r.StdOut);
    }

    [Fact]
    public void Quiet_Unset_EmptyStdout()
    {
        string name = UniqueName();
        Environment.SetEnvironmentVariable(name, null);
        CliResult r = Run("-q", name);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void JsonAndHuman_ShareExists()
    {
        using var env = new EnvVar(UniqueName(), "shared");
        CliResult human = Run("--no-color", env.Name);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Matches(@"exists\s+true", human.StdOut);
        Assert.Contains("shared", human.StdOut);

        CliResult json = Run("--json", env.Name);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("shared", Envelope(json.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void Verbose_ListsSourceAndLength()
    {
        using var env = new EnvVar(UniqueName(), "abcd");
        CliResult r = Run("-v", "--no-color", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"source\s+process", r.StdOut);
        Assert.Matches(@"length\s+4", r.StdOut);
    }

    [Fact]
    public void QuietWinsOverVerbose()
    {
        using var env = new EnvVar(UniqueName(), "abcd");
        CliResult r = Run("-q", "-v", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("abcd\n", r.StdOut);
        Assert.DoesNotContain("source", r.StdOut);
    }

    [Fact]
    public void Split_MarksMissingAndDuplicate()
    {
        using var tmp = new TempDir();
        string present = tmp.Dir("present");
        string missing = Path.Combine(tmp.Root, "no-such-envx-dir");
        char sep = Path.PathSeparator;
        string slashTwin = OperatingSystem.IsWindows() ? present.Replace('\\', '/') : present;
        string value = string.Join(sep, present, slashTwin, missing);
        using var env = new EnvVar(UniqueName(), value);

        CliResult json = Run("--json", "--split", env.Name);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("split").GetBoolean());
        Assert.Equal(3, result.GetProperty("count").GetInt32());
        Assert.Equal(1, result.GetProperty("missing").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicates").GetInt32());
        JsonElement entries = result.GetProperty("entries");
        Assert.False(entries[0].GetProperty("missing").GetBoolean());
        Assert.Equal(JsonValueKind.Null, entries[0].GetProperty("duplicate_of").ValueKind);
        Assert.False(entries[1].GetProperty("missing").GetBoolean());
        Assert.Equal(1, entries[1].GetProperty("duplicate_of").GetInt32());
        Assert.True(entries[2].GetProperty("missing").GetBoolean());

        CliResult human = Run("--no-color", "--split", env.Name);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("missing", human.StdOut);
        Assert.Contains("duplicate of [01]", human.StdOut);
        Assert.DoesNotContain("value", human.StdOut);
    }

    [Fact]
    public void Split_Quiet_OneEntryPerLine()
    {
        using var tmp = new TempDir();
        string a = tmp.Dir("a");
        string b = tmp.Dir("b");
        using var env = new EnvVar(UniqueName(), a + Path.PathSeparator + b);
        CliResult r = Run("-q", "--split", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(a + "\n" + b + "\n", r.StdOut);
    }

    [Fact]
    public void Split_Unset_StillExit1()
    {
        string name = UniqueName();
        Environment.SetEnvironmentVariable(name, null);
        CliResult r = Run("--json", "--split", name);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("split").GetBoolean());
        Assert.False(result.GetProperty("exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("entries").ValueKind);
    }

    [Fact]
    public void EqualsInName_Exit3()
    {
        CliResult r = Run("FOO=bar");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("contains '='", r.StdErr);
    }

    [Fact]
    public void EmptyName_Exit3()
    {
        CliResult r = Run("   ");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("name is empty", r.StdErr);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("--", "-")]
    public void DashName_OutsideFileMode_ExplainsRestriction(params string[] args)
    {
        CliResult r = Run(args);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Empty(r.StdOut);
        Assert.Contains("--file", r.StdErr);
        Assert.Contains("-- -", r.StdErr);
    }

    [Theory]
    [InlineData("-", "--")]
    [InlineData("--check", "-", "--", "--demo")]
    public void DashBeforeTerminator_IsRejectedBeforeReadingPipe(params string[] args)
    {
        var r = RunHeld(5_000, null, ["--json", "--file", "-", .. args]);
        Assert.Equal(3, r.Exit);
        var error = Envelope(r.StdOut).GetProperty("error");
        Assert.Equal("invalid_name", error.GetProperty("code").GetString());
        Assert.Contains("-- -", error.GetProperty("message").GetString());
    }

    [Fact]
    public void InvalidName_JsonEnvelope()
    {
        CliResult r = Run("--json", "FOO=bar");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_name", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("envx:", r.StdErr);
    }

    [Fact]
    public void List_NoArgs_IncludesSetVariable()
    {
        using var env = new EnvVar(UniqueName(), "list-me");
        CliResult r = RunExternal(null, true, null, false, 20_000, new Dictionary<string, string> { [env.Name] = "list-me" }, []);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains(env.Name + "\n", r.StdOut);
        Assert.DoesNotContain("list-me", r.StdOut);
    }

    [Fact]
    public void List_Quiet_NamesOnly()
    {
        using var env = new EnvVar(UniqueName(), "secret-value");
        CliResult r = RunExternal(null, true, null, false, 20_000, new Dictionary<string, string> { [env.Name] = "secret-value" }, ["-q"]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains(env.Name + "\n", r.StdOut);
        Assert.DoesNotContain("secret-value", r.StdOut);
        Assert.DoesNotContain(env.Name + "=", r.StdOut);
    }

    [Fact]
    public void List_Json_ListedShape()
    {
        using var env = new EnvVar(UniqueName(), "json-list");
        CliResult r = RunExternal(null, true, null, false, 20_000, new Dictionary<string, string> { [env.Name] = "json-list" }, ["--json"]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement envJson = Envelope(r.StdOut);
        Assert.Equal("envx", envJson.GetProperty("tool").GetString());
        Assert.Equal("0.9.2", envJson.GetProperty("version").GetString());
        Assert.True(envJson.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, envJson.GetProperty("error").ValueKind);
        JsonElement result = envJson.GetProperty("result");
        Assert.True(result.GetProperty("listed").GetBoolean());
        Assert.Equal("process", result.GetProperty("target").GetString());
        Assert.True(result.GetProperty("count").GetInt32() >= 1);
        JsonElement variables = result.GetProperty("variables");
        JsonElement? hit = null;
        foreach (JsonElement item in variables.EnumerateArray())
        {
            if (item.GetProperty("name").GetString() == env.Name)
            {
                hit = item;
                break;
            }
        }

        Assert.True(hit.HasValue);
        Assert.False(hit.Value.TryGetProperty("value", out _));
    }

    [Fact]
    public void Split_NoName_Exit2()
    {
        CliResult r = Run("--split");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--split requires a variable name", r.StdErr);
    }

    [Fact]
    public void Split_NoName_JsonUsage()
    {
        CliResult r = Run("--json", "--split");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void ExtraName_Exit2()
    {
        using var env = new EnvVar(UniqueName(), "x");
        CliResult r = Run(env.Name, "ANOTHER");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    /// <summary>示例即契约：envx --target process PATH（与缺省一致；环境块是 I/O）。</summary>
    [Fact]
    public void Example_TargetProcess_Path()
    {
        // PATH 使用显式合成环境块。
        CliResult def = RunExternal(null, true, null, false, 20_000, null, ["--no-color", "PATH"]);
        CliResult tagged = RunExternal(null, true, null, false, 20_000, null, ["--no-color", "--target", "process", "PATH"]);
        Assert.Equal(ExitCodes.Ok, tagged.Exit);
        Assert.Equal(def.StdOut, tagged.StdOut);
        Assert.Matches(@"name\s+PATH", tagged.StdOut);
        Assert.Matches(@"exists\s+true", tagged.StdOut);
    }

    [Fact]
    public void TargetProcess_Json_IncludesTargetField()
    {
        using var env = new EnvVar(UniqueName(), "from-process");
        CliResult r = Run("--json", "--target", "process", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("process", result.GetProperty("target").GetString());
        Assert.Equal("from-process", result.GetProperty("value").GetString());
    }

    [Fact]
    public void UnknownTarget_Exit3_InvalidTarget()
    {
        CliResult human = Run("--target", "no-such", "PATH");
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Contains("unknown target", human.StdErr);

        CliResult json = Run("--json", "--target", "foo");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_target", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void TargetProcessOnlyVar_NotVisibleOnUserOrMachine()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var env = new EnvVar(UniqueName(), "process-only");
        CliResult process = Run("--json", "--target", "process", env.Name);
        Assert.Equal(ExitCodes.Ok, process.Exit);
        Assert.Equal("process-only", Envelope(process.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult user = Run("--json", "--target", "user", env.Name);
        Assert.Equal(ExitCodes.ResultNo, user.Exit);
        Assert.Equal("not_set", Envelope(user.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("user", Envelope(user.StdOut).GetProperty("result").GetProperty("target").GetString());

        CliResult machine = Run("--json", "--target", "machine", env.Name);
        Assert.Equal(ExitCodes.ResultNo, machine.Exit);
        Assert.Equal("not_set", Envelope(machine.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("machine", Envelope(machine.StdOut).GetProperty("result").GetProperty("target").GetString());
    }

    [Fact]
    public void TargetMachine_ReadsExistingMachineVariable()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string? windir = Environment.GetEnvironmentVariable("windir", EnvironmentVariableTarget.Machine);
        Assert.False(string.IsNullOrEmpty(windir));

        CliResult r = Run("--json", "--target", "machine", "windir");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("machine", result.GetProperty("target").GetString());
        Assert.True(result.GetProperty("exists").GetBoolean());
        Assert.Equal(windir, result.GetProperty("value").GetString());
    }

    [Fact]
    public void TargetUserOrMachine_NonWindows_Exit3_Unsupported()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (string target in new[] { "user", "machine" })
        {
            CliResult r = Run("--json", "--target", target, "PATH");
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            JsonElement env = Envelope(r.StdOut);
            Assert.False(env.GetProperty("ok").GetBoolean());
            Assert.Equal("unsupported_target", env.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        }
    }

    [Fact]
    public void Verbose_SourceFollowsTarget()
    {
        using var env = new EnvVar(UniqueName(), "abcd");
        CliResult r = Run("-v", "--no-color", "--target", "process", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"source\s+process", r.StdOut);
        Assert.Matches(@"length\s+4", r.StdOut);
    }

    [Fact]
    public void List_TargetProcess_JsonTarget()
    {
        using var env = new EnvVar(UniqueName(), "listed-process");
        CliResult r = RunExternal(null, true, null, false, 20_000, new Dictionary<string, string> { [env.Name] = "listed-process" }, ["--json", "--target", "process"]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("process", result.GetProperty("target").GetString());
        Assert.True(result.GetProperty("listed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("file").ValueKind);
    }

    /// <summary>示例即契约：envx --file .env（读文件是 I/O）。</summary>
    [Fact]
    public void Example_File_List()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(".env", "# comment\n\nFOO=bar\nEMPTY=\n");
        CliResult r = RunIn(tmp.Root, "--file", ".env");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("EMPTY\nFOO\n", r.StdOut);
    }

    /// <summary>示例即契约：临时 .env 查存在=0 / 不存在=1。</summary>
    [Fact]
    public void Example_File_Lookup_ExistsAndMissing()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(".env", "FOO=bar\n");
        CliResult exists = RunIn(tmp.Root, "--no-color", "--file", ".env", "FOO");
        Assert.Equal(ExitCodes.Ok, exists.Exit);
        Assert.Matches(@"name\s+FOO", exists.StdOut);
        Assert.Matches(@"exists\s+true", exists.StdOut);
        Assert.Contains("bar", exists.StdOut);

        CliResult missing = RunIn(tmp.Root, "--no-color", "--file", ".env", "NO_SUCH");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Matches(@"exists\s+false", missing.StdOut);
        Assert.DoesNotContain("value", missing.StdOut);
    }

    [Fact]
    public void File_Json_IncludesTargetFileAndPath()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "FOO=bar\n");
        CliResult r = Run("--json", "--file", path, "FOO");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("0.9.2", env.GetProperty("version").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal("file", result.GetProperty("target").GetString());
        Assert.Equal(path, result.GetProperty("file").GetString());
        Assert.Equal("bar", result.GetProperty("value").GetString());
    }

    [Fact]
    public void File_DoesNotReadProcessEnvironment()
    {
        using var tmp = new TempDir();
        string name = UniqueName();
        using var env = new EnvVar(name, "from-process");
        string path = tmp.WriteFile("vars.env", name + "=from-file\nOTHER=only-file\n");

        CliResult fromFile = Run("--json", "--file", path, name);
        Assert.Equal(ExitCodes.Ok, fromFile.Exit);
        Assert.Equal("from-file", Envelope(fromFile.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult fromProcess = Run("--json", name);
        Assert.Equal(ExitCodes.Ok, fromProcess.Exit);
        Assert.Equal("from-process", Envelope(fromProcess.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult listed = Run("--file", path);
        Assert.Equal(ExitCodes.Ok, listed.Exit);
        Assert.Contains(name + "\n", listed.StdOut);
        Assert.DoesNotContain("from-file", listed.StdOut);
        Assert.DoesNotContain("from-process", listed.StdOut);
        Assert.Contains("OTHER\n", listed.StdOut);
    }

    [Fact]
    public void File_AndTarget_Exit2()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "FOO=bar\n");
        CliResult human = Run("--file", path, "--target", "process", "FOO");
        Assert.Equal(ExitCodes.Usage, human.Exit);
        Assert.Contains("cannot be combined", human.StdErr);

        CliResult json = Run("--json", "--file", path, "--target", "process");
        Assert.Equal(ExitCodes.Usage, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void File_Missing_Exit4()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "no-such.env");
        CliResult human = Run("--file", path, "FOO");
        Assert.Equal(ExitCodes.NotFound, human.Exit);
        Assert.Contains("file not found", human.StdErr);

        CliResult json = Run("--json", "--file", path);
        Assert.Equal(ExitCodes.NotFound, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    /// <summary>缺文件时仍先探测。非法名称或无名称的 --split 不能抢在 not_found 前面。</summary>
    [Fact]
    public void File_Missing_KeepsProbeBeforeNameChecks()
    {
        using var tmp = new TempDir();
        string missing = Path.Combine(tmp.Root, "no-such.env");

        CliResult split = Run("--json", "--split", "--file", missing);
        Assert.Equal(ExitCodes.NotFound, split.Exit);
        Assert.Equal("not_found", Envelope(split.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult badName = Run("--json", "--file", missing, "FOO=BAR");
        Assert.Equal(ExitCodes.NotFound, badName.Exit);
        Assert.Equal("not_found", Envelope(badName.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void File_Directory_Exit4()
    {
        using var tmp = new TempDir();
        CliResult r = Run("--json", "--file", tmp.Root, "FOO");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("not_found", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void File_ExportPrefix_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "FOO=bar\nexport BAZ=qux\n");
        CliResult r = Run("--json", "--file", path, "FOO");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_line", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void File_LookupIsCaseSensitive()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "FOO=bar\n");
        CliResult r = Run("--json", "--file", path, "foo");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.False(Envelope(r.StdOut).GetProperty("result").GetProperty("exists").GetBoolean());
    }

    [Fact]
    public void File_Split_WorksOnFileValue()
    {
        using var tmp = new TempDir();
        string present = tmp.Dir("present");
        string missing = Path.Combine(tmp.Root, "no-such-envx-dir");
        char sep = Path.PathSeparator;
        string value = string.Join(sep, present, present, missing);
        string path = tmp.WriteFile("vars.env", "PATH_LIKE=" + value + "\n");
        CliResult r = Run("--json", "--split", "--file", path, "PATH_LIKE");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("file", result.GetProperty("target").GetString());
        Assert.True(result.GetProperty("split").GetBoolean());
        Assert.Equal(3, result.GetProperty("count").GetInt32());
        Assert.Equal(1, result.GetProperty("missing").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicates").GetInt32());
    }

    [Fact]
    public void File_Verbose_SourceIsFile()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "FOO=abcd\n");
        CliResult r = Run("-v", "--no-color", "--file", path, "FOO");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"source\s+file", r.StdOut);
        Assert.Matches(@"length\s+4", r.StdOut);
    }

    [Fact]
    public void File_EmptyValue_ExistsExit0()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "EMPTY=\n");
        CliResult r = Run("--json", "--file", path, "EMPTY");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", Envelope(r.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void File_ListJson_ListedShape()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "B=2\nA=1\n");
        CliResult r = Run("--json", "--file", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("listed").GetBoolean());
        Assert.Equal("file", result.GetProperty("target").GetString());
        Assert.Equal(path, result.GetProperty("file").GetString());
        Assert.Equal(2, result.GetProperty("count").GetInt32());
        Assert.Equal("A", result.GetProperty("variables")[0].GetProperty("name").GetString());
        Assert.Equal("B", result.GetProperty("variables")[1].GetProperty("name").GetString());
    }

    [Fact]
    public void ProcessJson_FileFieldIsNull()
    {
        using var env = new EnvVar(UniqueName(), "v");
        CliResult r = Run("--json", env.Name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").GetProperty("file").ValueKind);
    }

    [Fact]
    public void Process_UnsetEmptyAndWhitespaceStayDistinct()
    {
        string missing = UniqueName();
        Environment.SetEnvironmentVariable(missing, null);
        using var empty = new EnvVar(UniqueName(), value: null, empty: true);
        using var spaces = new EnvVar(UniqueName(), "   ");
        using var words = new EnvVar(UniqueName(), "hello world");
        using var cjk = new EnvVar(UniqueName(), "你好");
        using var equals = new EnvVar(UniqueName(), "a=b=c");

        CliResult missingHuman = Run("--no-color", missing);
        Assert.Equal(ExitCodes.ResultNo, missingHuman.Exit);
        Assert.Matches(@"exists\s+false", missingHuman.StdOut);
        Assert.DoesNotContain("value", missingHuman.StdOut);
        Assert.Equal("", Run("-q", missing).StdOut);

        CliResult emptyJson = Run("--json", empty.Name);
        Assert.Equal(ExitCodes.Ok, emptyJson.Exit);
        Assert.Equal("", Envelope(emptyJson.StdOut).GetProperty("result").GetProperty("value").GetString());
        CliResult emptyHuman = Run("--no-color", empty.Name);
        Assert.Matches(@"exists\s+true", emptyHuman.StdOut);
        Assert.Contains("value", emptyHuman.StdOut);
        Assert.Equal("\n", Run("-q", empty.Name).StdOut);

        Assert.Equal("   ", Envelope(Run("--json", spaces.Name).StdOut).GetProperty("result").GetProperty("value").GetString());
        Assert.Equal("   \n", Run("-q", spaces.Name).StdOut);
        Assert.Equal("hello world", Envelope(Run("--json", words.Name).StdOut).GetProperty("result").GetProperty("value").GetString());
        Assert.Equal("你好", Envelope(Run("--json", cjk.Name).StdOut).GetProperty("result").GetProperty("value").GetString());
        Assert.Equal("a=b=c", Envelope(Run("--json", equals.Name).StdOut).GetProperty("result").GetProperty("value").GetString());
        Assert.Contains("a=b=c", Run("--no-color", equals.Name).StdOut);
    }

    /// <summary>设计文档 §5：设置 EnvxCase 后查 envxcase。Windows 命中，Unix 未设置。报告名保持调用方原文。</summary>
    [Fact]
    public void ProcessLookup_CaseFollowsOs_NameStaysAsGiven()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string stored = "EnvxCase" + suffix;
        string queried = "envxcase" + suffix;
        Environment.SetEnvironmentVariable(stored, "CaseValue");
        try
        {
            CliResult r = Run("--json", queried);
            JsonElement result = Envelope(r.StdOut).GetProperty("result");
            Assert.Equal(queried, result.GetProperty("name").GetString());
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(ExitCodes.Ok, r.Exit);
                Assert.True(result.GetProperty("exists").GetBoolean());
                Assert.Equal("CaseValue", result.GetProperty("value").GetString());
            }
            else
            {
                Assert.Equal(ExitCodes.ResultNo, r.Exit);
                Assert.False(result.GetProperty("exists").GetBoolean());
                Assert.Equal(JsonValueKind.Null, result.GetProperty("value").ValueKind);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(stored, null);
            Environment.SetEnvironmentVariable(queried, null);
        }
    }

    [Fact]
    public void File_Empty_ListExit0()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("empty.env", []);
        CliResult human = Run("--file", path);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal("", human.StdOut);

        CliResult json = Run("--json", "--file", path);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("listed").GetBoolean());
        Assert.Equal(0, result.GetProperty("count").GetInt32());
        Assert.Equal(0, result.GetProperty("variables").GetArrayLength());
    }

    [Fact]
    public void File_Utf8Bom_DoesNotPrefixFirstKey()
    {
        using var tmp = new TempDir();
        byte[] body = "FOO=bar\n"u8.ToArray();
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. body];
        string path = tmp.WriteBytes("bom.env", bytes);
        CliResult r = Run("--json", "--file", path, "FOO");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("bar", result.GetProperty("value").GetString());
        Assert.Equal("FOO", result.GetProperty("name").GetString());

        CliResult listed = Run("--file", path);
        Assert.Equal("FOO\n", listed.StdOut);
        Assert.DoesNotContain("\uFEFF", listed.StdOut);
    }

    [Fact]
    public void File_Utf16Bom_IsNotDecodedAsUnicode()
    {
        using var tmp = new TempDir();
        byte[] utf16 = System.Text.Encoding.Unicode.GetBytes("FOO=1\n");
        byte[] bytes = new byte[utf16.Length + 2];
        bytes[0] = 0xFF;
        bytes[1] = 0xFE;
        utf16.CopyTo(bytes, 2);
        string path = tmp.WriteBytes("utf16.env", bytes);

        CliResult r = Run("--json", "--file", path, "FOO");
        // 严格 UTF-8：UTF-16 BOM 不是合法序列，也不切换编码读成 FOO=1。
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain("FOO=1", r.StdOut);
    }

    [Fact]
    public void File_CrlfAndCr_PreserveValues()
    {
        using var tmp = new TempDir();
        string crlf = tmp.WriteBytes("crlf.env", "A=1\r\nB=你好\r\n"u8.ToArray());
        CliResult crlfResult = Run("--reveal", "--file", crlf);
        Assert.Equal(ExitCodes.Ok, crlfResult.Exit);
        Assert.Equal("A=1\nB=你好\n", crlfResult.StdOut);

        string cr = tmp.WriteBytes("cr.env", "A=1\rB=2\r"u8.ToArray());
        Assert.Equal("A=1\nB=2\n", Run("--reveal", "--file", cr).StdOut);
    }

    [Fact]
    public void File_SpecialValues_AreLiteralAndDistinct()
    {
        using var tmp = new TempDir();
        // 尾随空格放在字符串内部，避免源码行尾空白。
        string text = string.Join('\n',
            "EMPTY=",
            "SPACES=" + new string(' ', 3),
            "WORDS=hello world",
            "ZH=你好",
            "EQ=a=b=c",
            "QUOTED=\"hello world\"",
            "DOLLAR=$HOME",
            "PERCENT=%PATH%",
            "HASH=bar # not comment",
            "DUP=first",
            "foo=lower",
            "FOO=upper",
            "DUP=second",
            "") + "\n";
        string path = tmp.WriteFile("vars.env", text);

        CliResult missing = Run("--json", "--file", path, "NO_SUCH");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Equal(JsonValueKind.Null, Envelope(missing.StdOut).GetProperty("result").GetProperty("value").ValueKind);

        AssertValue(path, "EMPTY", "");
        AssertValue(path, "SPACES", "   ");
        AssertValue(path, "WORDS", "hello world");
        AssertValue(path, "ZH", "你好");
        AssertValue(path, "EQ", "a=b=c");
        AssertValue(path, "QUOTED", "\"hello world\"");
        AssertValue(path, "DOLLAR", "$HOME");
        AssertValue(path, "PERCENT", "%PATH%");
        AssertValue(path, "HASH", "bar # not comment");
        AssertValue(path, "DUP", "second");
        AssertValue(path, "FOO", "upper");
        AssertValue(path, "foo", "lower");

        CliResult foo = Run("--json", "--file", path, "Foo");
        Assert.Equal(ExitCodes.ResultNo, foo.Exit);

        CliResult listed = Run("--json", "--file", path);
        JsonElement variables = Envelope(listed.StdOut).GetProperty("result").GetProperty("variables");
        string[] names = [.. variables.EnumerateArray().Select(v => v.GetProperty("name").GetString()!)];
        string sorted = string.Join("\n", names.Order(StringComparer.Ordinal));
        Assert.Equal(sorted, string.Join("\n", names));
        Assert.Equal(12, names.Length);
        Assert.Contains("FOO", names);
        Assert.Contains("foo", names);

        CliResult human = Run("--file", path, "--reveal");
        Assert.Contains("QUOTED=\"hello world\"\n", human.StdOut);
        Assert.Contains("DUP=second\n", human.StdOut);
        Assert.DoesNotContain("DUP=first", human.StdOut);
        int humanLines = human.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.Equal(names.Length, humanLines);
    }

    private static void AssertValue(string path, string name, string expected)
    {
        CliResult json = Run("--json", "--file", path, name);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal(expected, Envelope(json.StdOut).GetProperty("result").GetProperty("value").GetString());
        CliResult quiet = Run("-q", "--file", path, name);
        Assert.Equal(expected + "\n", quiet.StdOut);
    }

    [Fact]
    public void File_QuotedMultiline_IsInvalidRatherThanJoined()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteFile("vars.env", "FOO=\"hello\nworld\"\n");
        CliResult r = Run("--json", "--file", path, "FOO");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_line", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain("hello", r.StdOut);
        Assert.DoesNotContain("world", r.StdErr);
    }

    [Fact]
    public void File_IllegalLine_DoesNotEchoLineOrEarlierValues()
    {
        using var tmp = new TempDir();
        const string secret = "ENVX_SYNTHETIC_SECRET_VALUE";
        string path = tmp.WriteFile("vars.env", "OK=1\n" + secret + "\nLATER=2\n");
        CliResult r = Run("--json", "--file", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        string message = Envelope(r.StdOut).GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("line 2", message);
        Assert.DoesNotContain(secret, r.StdOut);
        Assert.DoesNotContain(secret, r.StdErr);
        Assert.DoesNotContain("LATER=2", r.StdOut);

        CliResult human = Run("--file", path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.DoesNotContain(secret, human.StdErr);
    }

    [Fact]
    public void File_BlankPath_Exit3()
    {
        CliResult r = Run("--json", "--file", "   ", "FOO");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_path", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void File_MissingOptionValue_Exit2()
    {
        CliResult r = Run("--file");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("envx:", r.StdErr);
    }

    [Fact]
    public void File_EmbeddedNul_Exit3()
    {
        CliResult r = Run("--json", "--file", "bad\0name");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_path", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void File_Locked_Exit5_DoesNotEchoContents()
    {
        using var tmp = new TempDir();
        const string secret = "ENVX_SYNTHETIC_LOCK_MARKER";
        string path = tmp.WriteFile("locked.env", "TOKEN=" + secret + "\n");
        using var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        CliResult r = Run("--json", "--file", path, "TOKEN");
        Assert.Equal(ExitCodes.PermissionDenied, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("permission_denied", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain(secret, r.StdOut);
        Assert.DoesNotContain(secret, r.StdErr);
    }

    [Fact]
    public void File_InvalidUtf8_ReproByte_Exit3_NoPartialValue()
    {
        AssertInvalidUtf8Rejected(
            [0x54, 0x4F, 0x4B, 0x45, 0x4E, 0x3D, 0xFF, 0x0A],
            ["TOKEN", "\uFFFD"]);
    }

    [Fact]
    public void File_InvalidUtf8_FirstByte_Exit3()
    {
        AssertInvalidUtf8Rejected([0xFF, 0x0A], ["\uFFFD"]);
    }

    [Fact]
    public void File_InvalidUtf8_MiddleByte_DoesNotKeepEarlierKeys()
    {
        AssertInvalidUtf8Rejected(
            [0x4F, 0x4B, 0x3D, 0x31, 0x0A, 0xFF, 0x0A, 0x4C, 0x41, 0x54, 0x45, 0x52, 0x3D, 0x32, 0x0A],
            ["OK=1", "LATER=2", "\uFFFD"]);
    }

    [Fact]
    public void File_InvalidUtf8_TruncatedMultibyte_Exit3()
    {
        AssertInvalidUtf8Rejected(
            [0x54, 0x4F, 0x4B, 0x45, 0x4E, 0x3D, 0xE4, 0xBD, 0x0A],
            ["TOKEN", "\u4F60", "\uFFFD"]);
    }

    [Fact]
    public void File_Utf16AndUtf32_AreInvalidEncoding_NotSwitched()
    {
        byte[] utf16Le = [0xFF, 0xFE, 0x46, 0x00, 0x4F, 0x00, 0x4F, 0x00, 0x3D, 0x00, 0x31, 0x00, 0x0A, 0x00];
        byte[] utf16Be = [0xFE, 0xFF, 0x00, 0x46, 0x00, 0x4F, 0x00, 0x4F, 0x00, 0x3D, 0x00, 0x31, 0x00, 0x0A];
        byte[] utf32Le = [0xFF, 0xFE, 0x00, 0x00, 0x46, 0x00, 0x00, 0x00, 0x3D, 0x00, 0x00, 0x00, 0x31, 0x00, 0x00, 0x00];
        byte[] utf32Be = [0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 0x46, 0x00, 0x00, 0x00, 0x3D, 0x00, 0x00, 0x00, 0x31];
        AssertInvalidUtf8Rejected(utf16Le, ["FOO=1", "\uFFFD"]);
        AssertInvalidUtf8Rejected(utf16Be, ["FOO=1", "\uFFFD"]);
        AssertInvalidUtf8Rejected(utf32Le, ["FOO", "\uFFFD"]);
        AssertInvalidUtf8Rejected(utf32Be, ["FOO", "\uFFFD"]);
    }

    [Fact]
    public void File_BomThenInvalidUtf8_Exit3()
    {
        AssertInvalidUtf8Rejected([0xEF, 0xBB, 0xBF, 0xFF], ["\uFFFD", "TOKEN"]);
    }

    [Fact]
    public void File_LegalReplacementChar_IsKept()
    {
        using var tmp = new TempDir();
        byte[] bytes = [0x54, 0x4F, 0x4B, 0x45, 0x4E, 0x3D, 0xEF, 0xBF, 0xBD, 0x0A];
        string path = tmp.WriteBytes("fffd.env", bytes);
        CliResult json = Run("--json", "--file", path, "TOKEN");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("exists").GetBoolean());
        Assert.Equal("\uFFFD", result.GetProperty("value").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("error").ValueKind);
    }

    [Fact]
    public void File_ChineseUtf8_RoundTrips()
    {
        using var tmp = new TempDir();
        byte[] bytes = [0x5A, 0x48, 0x3D, 0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, 0x0A];
        string path = tmp.WriteBytes("zh.env", bytes);
        CliResult json = Run("--json", "--file", path, "ZH");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("\u4F60\u597D", Envelope(json.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    /// <summary>
    /// <c>./-</c> 仍是普通文件。stdin 保持打开也必须按路径探测，不能把 <c>./-</c> 当成原始标准输入。
    /// </summary>
    [Fact]
    public void File_DotSlashDash_IsRegularFile_NotStdin()
    {
        using var tmp = new TempDir();
        string dash = Path.Combine(tmp.Root, "-");
        System.IO.File.WriteAllBytes(dash, "FOO=from-file\n"u8.ToArray());

        CliResult found = RunHeld(2_000, tmp.Root, "--json", "--file", "./-", "FOO");
        Assert.Equal(ExitCodes.Ok, found.Exit);
        JsonElement hit = Envelope(found.StdOut).GetProperty("result");
        Assert.Equal("from-file", hit.GetProperty("value").GetString());
        Assert.Equal("file", hit.GetProperty("target").GetString());
        Assert.Equal("./-", hit.GetProperty("file").GetString());

        System.IO.File.Delete(dash);
        CliResult missing = RunHeld(2_000, tmp.Root, "--json", "--file", "./-");
        Assert.Equal(ExitCodes.NotFound, missing.Exit);
        Assert.Equal("not_found", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(missing.StdOut).GetProperty("result").ValueKind);
    }

    private static void AssertInvalidUtf8Rejected(byte[] bytes, string[] absent)
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("bad.env", bytes);
        CliResult json = Run("--json", "--file", path);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        foreach (string token in absent)
        {
            Assert.DoesNotContain(token, json.StdOut);
        }

        CliResult human = Run("--file", path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid UTF-8", human.StdErr);
        foreach (string token in absent)
        {
            Assert.DoesNotContain(token, human.StdErr);
        }
    }

    /// <summary>
    /// Windows 上 <c>foo|bar.env</c> 是非法文件名（IOException / ERROR_INVALID_NAME）→ 3。
    /// Unix 上竖线合法：缺文件为 4，建出文件后能读到值。
    /// </summary>
    [Fact]
    public void File_PipeName_FollowsPlatform()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "foo|bar.env");
        CliResult r = Run("--json", "--file", path);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            Assert.Equal("invalid_path", env.GetProperty("error").GetProperty("code").GetString());

            CliResult exact = Run("--json", "--file", "foo|bar.env");
            Assert.Equal(ExitCodes.InvalidInput, exact.Exit);
            Assert.Equal("invalid_path", Envelope(exact.StdOut).GetProperty("error").GetProperty("code").GetString());
            return;
        }

        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());

        System.IO.File.WriteAllText(path, "FOO=bar\n");
        CliResult exists = Run("--json", "--file", path, "FOO");
        Assert.Equal(ExitCodes.Ok, exists.Exit);
        Assert.Equal("bar", Envelope(exists.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void File_Missing_StaysNotFound_NotPermission()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "missing.env");
        CliResult r = Run("--json", "--file", path);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("not_found", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void File_AccessDenied_Exit5_DoesNotEchoContents()
    {
        using var tmp = new TempDir();
        const string secret = "ENVX_SYNTHETIC_DENY_MARKER";
        string path = tmp.WriteFile("deny.env", "TOKEN=" + secret + "\n");
        if (OperatingSystem.IsWindows())
        {
            string user = WindowsIdentity.GetCurrent().Name;
            string icacls = Path.Combine(Environment.SystemDirectory, "icacls.exe");
            RunTool(icacls, path, "/deny", user + ":(R)");
            try
            {
                AssertPermissionDenied(path, secret);
            }
            finally
            {
                RunTool(icacls, path, "/remove:d", user);
            }

            return;
        }

        UnixFileMode previous = System.IO.File.GetUnixFileMode(path);
        System.IO.File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            AssertPermissionDenied(path, secret);
        }
        finally
        {
            System.IO.File.SetUnixFileMode(path, previous);
        }
    }

    /// <summary>
    /// 真实进程的 stdout/stderr 字节。不用 StringWriter，也不用父进程代码页解码。
    /// </summary>
    [Fact]
    public void NativeProcess_Utf8Bytes_ForChineseValueAndDiagnostic()
    {
        using var tmp = new TempDir();
        byte[] nihao = [0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD];
        string nihaoText = Utf8NoBom.GetString(nihao);
        byte[] body = [.."ZH="u8, .. nihao, (byte)'\n'];
        string file = tmp.WriteBytes("zh.env", body);

        NativeResult value = RunNative("-q", "--file", file, "ZH");
        Assert.Equal(ExitCodes.Ok, value.Exit);
        Assert.Equal(Convert.ToHexString(nihao) + "0A", Convert.ToHexString(value.StdOut));
        Assert.DoesNotContain("C4E3BAC3", Convert.ToHexString(value.StdOut));
        Assert.Equal(nihaoText + "\n", Utf8NoBom.GetString(value.StdOut));

        string missing = Path.Combine(tmp.Root, nihaoText + ".env");
        NativeResult human = RunNative("--file", missing);
        Assert.Equal(ExitCodes.NotFound, human.Exit);
        Assert.Empty(human.StdOut);
        string err = Utf8NoBom.GetString(human.StdErr);
        Assert.Contains("file not found", err);
        Assert.Contains(nihaoText, err);
        Assert.Contains(Convert.ToHexString(nihao), Convert.ToHexString(human.StdErr));
        Assert.DoesNotContain("C4E3BAC3", Convert.ToHexString(human.StdErr));

        NativeResult json = RunNative("--json", "--file", missing);
        Assert.Equal(ExitCodes.NotFound, json.Exit);
        string jsonText = Utf8NoBom.GetString(json.StdOut);
        using JsonDocument doc = JsonDocument.Parse(jsonText);
        Assert.Equal("not_found", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(nihaoText, doc.RootElement.GetProperty("error").GetProperty("message").GetString());
        Assert.Contains(Convert.ToHexString(nihao), Convert.ToHexString(json.StdOut));
        Assert.DoesNotContain("C4E3BAC3", Convert.ToHexString(json.StdOut));
    }

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static void AssertPermissionDenied(string path, string secret)
    {
        var names = Run("--json", "--check", "--names-from", path);
        Assert.Equal(ExitCodes.PermissionDenied, names.Exit);
        Assert.Equal("permission_denied", Envelope(names.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain(secret, names.StdOut + names.StdErr);

        CliResult r = Run("--json", "--file", path, "TOKEN");
        Assert.Equal(ExitCodes.PermissionDenied, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("permission_denied", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain(secret, r.StdOut);
        Assert.DoesNotContain(secret, r.StdErr);
    }

    private readonly record struct NativeResult(int Exit, byte[] StdOut, byte[] StdErr);

    /// <summary>读子进程原始字节，再用无 BOM 的 UTF-8 解码。不经过父进程控制台代码页。</summary>
    private static NativeResult RunNative(params string[] args)
    {
        string dll = typeof(Program).Assembly.Location;
        string dir = Path.GetDirectoryName(dll)!;
        string exeName = OperatingSystem.IsWindows() ? "envx.exe" : "envx";
        string exe = Path.Combine(dir, exeName);
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (File.Exists(exe))
        {
            psi.FileName = exe;
        }
        else
        {
            psi.FileName = "dotnet";
            psi.ArgumentList.Add("exec");
            psi.ArgumentList.Add(dll);
        }

        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi)!;
        Task<byte[]> stdoutTask = ReadAllBytesAsync(process.StandardOutput.BaseStream);
        Task<byte[]> stderrTask = ReadAllBytesAsync(process.StandardError.BaseStream);
        process.WaitForExit();
        return new NativeResult(process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static void RunTool(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi)!;
        Task<byte[]> stdoutTask = ReadAllBytesAsync(process.StandardOutput.BaseStream);
        Task<byte[]> stderrTask = ReadAllBytesAsync(process.StandardError.BaseStream);
        process.WaitForExit();
        stdoutTask.GetAwaiter().GetResult();
        stderrTask.GetAwaiter().GetResult();
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>
    /// FIFO、指向 FIFO 的符号链接和 /dev/null 必须在打开前退出 4。
    /// 外部进程带时限，超时杀掉进程树。进程内 ReadAllBytes 会卡住测试宿主。
    /// </summary>
    [LinuxOnlyFact]
    public void LinuxNonRegularFile_ReturnsNotFound_DoesNotBlock()
    {
        string root = Directory.CreateTempSubdirectory("envx-fifo-").FullName;
        try
        {
            string fifo = Path.Combine(root, "f");
            CreateFifo(fifo);
            string fifoLink = Path.Combine(root, "lnk");
            File.CreateSymbolicLink(fifoLink, "f");

            string regular = Path.Combine(root, "ok.env");
            File.WriteAllText(regular, "FOO=bar\n");
            string regularLink = Path.Combine(root, "ok.lnk");
            File.CreateSymbolicLink(regularLink, "ok.env");

            AssertNotFoundBounded(fifo);
            AssertNotFoundBounded(fifoLink);
            AssertNotFoundBounded("/dev/null");

            CliResult followed = RunBounded(FifoBoundMs, "--json", "--file", regularLink, "FOO");
            Assert.Equal(ExitCodes.Ok, followed.Exit);
            Assert.Equal("bar", Envelope(followed.StdOut).GetProperty("result").GetProperty("value").GetString());
        }
        finally
        {
            DeleteOwnedFifoFixture(root);
        }
    }

    private const int FifoBoundMs = 5_000;

    private static void AssertNotFoundBounded(string path)
    {
        CliResult result = RunBounded(FifoBoundMs, "--json", "--file", path);
        Assert.Equal(ExitCodes.NotFound, result.Exit);
        JsonElement env = Envelope(result.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal($"file not found: {path}", env.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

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

    /// <summary>外部 envx。先等退出再读完输出；超时则杀掉整个进程树，避免卡在 FIFO 的 open 上。</summary>
    private static CliResult RunBounded(int timeoutMs, params string[] args)
    {
        var start = new ProcessStartInfo(EnvxExe())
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

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 envx");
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
                throw new TimeoutException("envx 输出未在期限内排空");
            }

            if (!exited)
            {
                throw new TimeoutException("envx 在期限内未退出，已终止进程树");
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
        if (!name.StartsWith("envx-fifo-", StringComparison.Ordinal) || !Directory.Exists(root))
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

    /// <summary>示例即契约：envx --file -（原始字节，不经文本重编码）。</summary>
    [Fact]
    public void Example_Stdin_List()
    {
        byte[] body = "# comment\n\nFOO=bar\nEMPTY=\n"u8.ToArray();
        CliResult human = RunPipe(body, "--file", "-");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal("EMPTY\nFOO\n", human.StdOut);
        Assert.DoesNotContain("synthetic-present", human.StdOut);

        CliResult json = RunPipe(body, "--json", "--file", "-");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("0.9.2", env.GetProperty("version").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal("file", result.GetProperty("target").GetString());
        Assert.Equal("-", result.GetProperty("file").GetString());
        Assert.True(result.GetProperty("listed").GetBoolean());
        Assert.Equal(2, result.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
    }

    /// <summary>示例即契约：envx --file - FOO。人类轨与 JSON 同源。</summary>
    [Fact]
    public void Example_Stdin_Lookup_ExistsAndMissing()
    {
        byte[] body = "FOO=bar\n"u8.ToArray();
        CliResult exists = RunPipe(body, "--no-color", "--file", "-", "FOO");
        Assert.Equal(ExitCodes.Ok, exists.Exit);
        Assert.Matches(@"name\s+FOO", exists.StdOut);
        Assert.Matches(@"exists\s+true", exists.StdOut);
        Assert.Contains("bar", exists.StdOut);

        CliResult json = RunPipe(body, "--json", "--file", "-", "FOO");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement hit = Envelope(json.StdOut);
        Assert.Equal("0.9.2", hit.GetProperty("version").GetString());
        Assert.Equal("bar", hit.GetProperty("result").GetProperty("value").GetString());
        Assert.Equal("-", hit.GetProperty("result").GetProperty("file").GetString());
        Assert.Equal("file", hit.GetProperty("result").GetProperty("target").GetString());
        Assert.Equal(JsonValueKind.Null, hit.GetProperty("error").ValueKind);

        CliResult missing = RunPipe(body, "--no-color", "--file", "-", "NO_SUCH");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Matches(@"exists\s+false", missing.StdOut);
        Assert.DoesNotContain("value", missing.StdOut);

        CliResult missingJson = RunPipe(body, "--json", "--file", "-", "NO_SUCH");
        Assert.Equal(ExitCodes.ResultNo, missingJson.Exit);
        JsonElement miss = Envelope(missingJson.StdOut);
        Assert.False(miss.GetProperty("result").GetProperty("exists").GetBoolean());
        Assert.Equal("not_set", miss.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("-", miss.GetProperty("result").GetProperty("file").GetString());
    }

    [Fact]
    public void Stdin_BomAndRawUtf8_RoundTrip()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, .. "FOO=bar\n"u8];
        CliResult withBom = RunPipe(bom, "--json", "--file", "-", "FOO");
        Assert.Equal(ExitCodes.Ok, withBom.Exit);
        Assert.Equal("bar", Envelope(withBom.StdOut).GetProperty("result").GetProperty("value").GetString());

        byte[] zh = [0x5A, 0x48, 0x3D, 0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, 0x0A];
        CliResult chinese = RunPipe(zh, "--json", "--file", "-", "ZH");
        Assert.Equal(ExitCodes.Ok, chinese.Exit);
        Assert.Equal("\u4F60\u597D", Envelope(chinese.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult quiet = RunPipe("FOO=bar\n"u8.ToArray(), "-q", "--file", "-", "FOO");
        Assert.Equal("bar\n", quiet.StdOut);

        CliResult verbose = RunPipe("FOO=bar\n"u8.ToArray(), "-v", "--no-color", "--file", "-", "FOO");
        Assert.Matches(@"source\s+file", verbose.StdOut);
        Assert.Matches(@"length\s+3", verbose.StdOut);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0x46, 0x4F, 0x4F, 0x3D, 0xC3 })]
    public void Stdin_InvalidUtf8_Exit3_NoPartial(byte[] bytes)
    {
        CliResult json = RunPipe(bytes, "--json", "--file", "-");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain("FOO", json.StdOut);
        Assert.DoesNotContain("\uFFFD", json.StdOut);

        CliResult human = RunPipe(bytes, "--file", "-");
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid UTF-8", human.StdErr);
        Assert.DoesNotContain("FOO", human.StdErr);
        Assert.DoesNotContain("\uFFFD", human.StdErr);
    }

    [Fact]
    public void Stdin_Empty_IsEmptyMap()
    {
        CliResult list = RunPipe([], "--json", "--file", "-");
        Assert.Equal(ExitCodes.Ok, list.Exit);
        JsonElement listed = Envelope(list.StdOut).GetProperty("result");
        Assert.Equal(0, listed.GetProperty("count").GetInt32());
        Assert.Equal(0, listed.GetProperty("variables").GetArrayLength());
        Assert.Equal("-", listed.GetProperty("file").GetString());

        CliResult human = RunPipe([], "--file", "-");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal("", human.StdOut);

        CliResult query = RunPipe([], "--json", "--file", "-", "FOO");
        Assert.Equal(ExitCodes.ResultNo, query.Exit);
        JsonElement miss = Envelope(query.StdOut);
        Assert.False(miss.GetProperty("result").GetProperty("exists").GetBoolean());
        Assert.Equal("not_set", miss.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("FOO=1\nBAR=2\n")]
    [InlineData("FOO=1\r\nBAR=2\r\n")]
    [InlineData("FOO=1\rBAR=2\r")]
    public void Stdin_Newlines_ParseBothKeys(string text)
    {
        CliResult r = RunPipe(Utf8NoBom.GetBytes(text), "--json", "--reveal", "--file", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement vars = Envelope(r.StdOut).GetProperty("result").GetProperty("variables");
        Assert.Equal(2, vars.GetArrayLength());
        Assert.Equal("BAR", vars[0].GetProperty("name").GetString());
        Assert.Equal("2", vars[0].GetProperty("value").GetString());
        Assert.Equal("FOO", vars[1].GetProperty("name").GetString());
        Assert.Equal("1", vars[1].GetProperty("value").GetString());
    }

    [Fact]
    public void Stdin_DuplicateKey_LastWins_AndEmptyValueExists()
    {
        CliResult dup = RunPipe("FOO=first\nFOO=second\n"u8.ToArray(), "--json", "--file", "-", "FOO");
        Assert.Equal(ExitCodes.Ok, dup.Exit);
        Assert.Equal("second", Envelope(dup.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult listed = RunPipe("FOO=first\nFOO=second\n"u8.ToArray(), "--json", "--file", "-");
        Assert.Equal(1, Envelope(listed.StdOut).GetProperty("result").GetProperty("count").GetInt32());

        CliResult empty = RunPipe("FOO=\n"u8.ToArray(), "--json", "--file", "-", "FOO");
        Assert.Equal(ExitCodes.Ok, empty.Exit);
        JsonElement result = Envelope(empty.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("exists").GetBoolean());
        Assert.Equal("", result.GetProperty("value").GetString());
    }

    [Fact]
    public void Stdin_Split_UsesParsedValue()
    {
        string entry = OperatingSystem.IsWindows() ? @"X:\envx-stdin-missing" : "/envx-stdin-missing";
        string value = entry + Path.PathSeparator + entry;
        byte[] body = Utf8NoBom.GetBytes("PATH_LIKE=" + value + "\n");

        CliResult json = RunPipe(body, "--json", "--split", "--file", "-", "PATH_LIKE");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("split").GetBoolean());
        Assert.Equal("-", result.GetProperty("file").GetString());
        Assert.Equal(value, result.GetProperty("value").GetString());
        Assert.Equal(2, result.GetProperty("count").GetInt32());
        Assert.Equal(2, result.GetProperty("missing").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicates").GetInt32());
        Assert.Equal(1, result.GetProperty("entries")[1].GetProperty("duplicate_of").GetInt32());

        CliResult human = RunPipe(body, "--no-color", "--split", "--file", "-", "PATH_LIKE");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("missing", human.StdOut);
        Assert.Contains("duplicate", human.StdOut);
        Assert.Contains(entry.Replace("\\", "\\\\"), human.StdOut);
    }

    [Fact]
    public void Stdin_Lookup_IsCaseSensitive()
    {
        byte[] body = "FOO=upper\nfoo=lower\n"u8.ToArray();
        CliResult upper = RunPipe(body, "--json", "--file", "-", "FOO");
        Assert.Equal(ExitCodes.Ok, upper.Exit);
        Assert.Equal("upper", Envelope(upper.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult lower = RunPipe(body, "--json", "--file", "-", "foo");
        Assert.Equal(ExitCodes.Ok, lower.Exit);
        Assert.Equal("lower", Envelope(lower.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void Stdin_DoesNotFallBackToProcessEnvironment()
    {
        var extra = new Dictionary<string, string> { ["ENVX_ONLY_PROCESS"] = "synthetic-process" };

        CliResult list = RunPipe([], extra, "--json", "--file", "-");
        Assert.Equal(ExitCodes.Ok, list.Exit);
        Assert.Equal(0, Envelope(list.StdOut).GetProperty("result").GetProperty("count").GetInt32());
        Assert.DoesNotContain("synthetic-process", list.StdOut);
        Assert.DoesNotContain("ENVX_ONLY_PROCESS", list.StdOut);
        Assert.DoesNotContain("synthetic-present", list.StdOut);

        CliResult missing = RunPipe([], extra, "--json", "--file", "-", "ENVX_ONLY_PROCESS");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.False(Envelope(missing.StdOut).GetProperty("result").GetProperty("exists").GetBoolean());
        Assert.Equal("not_set", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("synthetic-process", missing.StdOut);

        CliResult hit = RunPipe(
            "ENVX_ONLY_PROCESS=from-stdin\n"u8.ToArray(),
            extra,
            "--json",
            "--file",
            "-",
            "ENVX_ONLY_PROCESS");
        Assert.Equal(ExitCodes.Ok, hit.Exit);
        Assert.Equal("from-stdin", Envelope(hit.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void Stdin_InvalidLine_DoesNotLeakBody()
    {
        const string marker = "ENVX_SYNTHETIC_LEAK_MARKER";
        byte[] body = Utf8NoBom.GetBytes("not-a-pair " + marker + "\n");

        CliResult json = RunPipe(body, "--json", "--file", "-");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("invalid_line", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain(marker, json.StdOut);
        Assert.DoesNotContain(marker, json.StdErr);

        CliResult human = RunPipe(body, "--file", "-");
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("missing '='", human.StdErr);
        Assert.DoesNotContain(marker, human.StdErr);

        CliResult exportLine = RunPipe("export FOO=synthetic-export\n"u8.ToArray(), "--json", "--file", "-");
        Assert.Equal(ExitCodes.InvalidInput, exportLine.Exit);
        Assert.Equal("invalid_line", Envelope(exportLine.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("synthetic-export", exportLine.StdOut);
        Assert.DoesNotContain("synthetic-export", exportLine.StdErr);
    }

    /// <summary>stdin 保持打开时，用法错误和非法名称必须在读取前退出。</summary>
    [Fact]
    public void Stdin_ArgumentErrors_ExitWhileStdinStaysOpen()
    {
        CliResult target = RunHeld(2_000, null, "--json", "--file", "-", "--target", "process", "FOO");
        Assert.Equal(ExitCodes.Usage, target.Exit);
        Assert.Equal("usage", Envelope(target.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(target.StdOut).GetProperty("result").ValueKind);

        CliResult split = RunHeld(2_000, null, "--json", "--split", "--file", "-");
        Assert.Equal(ExitCodes.Usage, split.Exit);
        Assert.Equal("usage", Envelope(split.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult name = RunHeld(2_000, null, "--json", "--file", "-", "A=B");
        Assert.Equal(ExitCodes.InvalidInput, name.Exit);
        Assert.Equal("invalid_name", Envelope(name.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult dashName = RunHeld(2_000, null, "--json", "--file", "-", "-");
        Assert.Equal(ExitCodes.InvalidInput, dashName.Exit);
        Assert.Equal("invalid_name", Envelope(dashName.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Stdin_ReadFailure_IsIoError_AndDropsPartialBytes()
    {
        EnvxException ex = Assert.Throws<EnvxException>(() => CommandRuntime.ParseStdin(new PartialThenIoStream()));
        Assert.Equal("io_error", ex.Code);
        Assert.Equal(ExitCodes.ResultNo, ex.ExitCode);
        Assert.Equal("failed to read stdin", ex.Message);
        Assert.DoesNotContain("ENVX_SYNTHETIC_IO", ex.Message);
        Assert.DoesNotContain("ENVX_PARTIAL_KEY", ex.Message);
        Assert.DoesNotContain("synthetic-secret", ex.Message);
    }

    /// <summary>外部 envx：原始 stdin，或在 stdin 保持打开时证明调用没有去读它。</summary>
    private static CliResult RunPipe(byte[] stdin, params string[] args)
        => RunExternal(stdin, isolate: true, cwd: null, holdStdin: false, timeoutMs: 20_000, extra: null, args);

    private static CliResult RunPipe(byte[] stdin, IReadOnlyDictionary<string, string> extra, params string[] args)
        => RunExternal(stdin, isolate: true, cwd: null, holdStdin: false, timeoutMs: 20_000, extra, args);

    private static CliResult RunHeld(int timeoutMs, string? cwd, params string[] args)
        => RunExternal(stdin: null, isolate: false, cwd, holdStdin: true, timeoutMs, extra: null, args);

    private static CliResult RunExternal(
        byte[]? stdin,
        bool isolate,
        string? cwd,
        bool holdStdin,
        int timeoutMs,
        IReadOnlyDictionary<string, string>? extra,
        string[] args)
    {
        var start = new ProcessStartInfo(EnvxExe())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        if (cwd is not null)
        {
            start.WorkingDirectory = cwd;
        }

        if (isolate)
        {
            // 只放合成变量，不继承测试宿主里的用户环境。
            // Linux 上框架依赖的 apphost 靠 DOTNET_ROOT 找到运行时；这是启动引导，不是被测数据。
            start.Environment.Clear();
            start.Environment["PATH"] = OperatingSystem.IsWindows() ? @"X:\envx-smoke-stub" : "/envx-smoke-stub";
            start.Environment["ENVX_SMOKE_PRESENT"] = "synthetic-present";
            AddRuntimeRoot(start);

            if (extra is not null)
            {
                foreach (KeyValuePair<string, string> pair in extra)
                {
                    start.Environment[pair.Key] = pair.Value;
                }
            }
        }

        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 envx");
        if (!holdStdin)
        {
            try
            {
                if (stdin is { Length: > 0 })
                {
                    process.StandardInput.BaseStream.Write(stdin, 0, stdin.Length);
                    process.StandardInput.BaseStream.Flush();
                }

                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // 子进程已退出时写入会断开。后面仍读取它的退出码和输出。
            }
        }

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
                throw new TimeoutException("envx 输出未在期限内排空");
            }

            if (!exited)
            {
                throw new TimeoutException("envx 在期限内未退出，已终止进程树");
            }

            return new CliResult(
                process.ExitCode,
                stdout.Result.ReplaceLineEndings("\n"),
                stderr.Result.ReplaceLineEndings("\n"));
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
        }
    }

    /// <summary>
    /// 框架依赖的测试可执行文件需要找到运行时。优先用已有 DOTNET_ROOT，否则从当前 CoreLib 位置回推安装根。
    /// 只写给子进程，不改当前进程环境。
    /// </summary>
    private static void AddRuntimeRoot(ProcessStartInfo start)
    {
        string? root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (string.IsNullOrEmpty(root))
        {
            string? corelib = typeof(object).Assembly.Location;
            DirectoryInfo? dir = string.IsNullOrEmpty(corelib)
                ? null
                : new DirectoryInfo(Path.GetDirectoryName(corelib)!);
            for (int i = 0; i < 3 && dir is not null; i++)
            {
                dir = dir.Parent;
            }

            root = dir?.FullName;
        }

        if (!string.IsNullOrEmpty(root))
        {
            start.Environment["DOTNET_ROOT"] = root;
        }
    }

    private static string EnvxExe()
    {
        string dll = typeof(Program).Assembly.Location;
        string dir = Path.GetDirectoryName(dll)!;
        string file = OperatingSystem.IsWindows() ? "envx.exe" : "envx";
        string exe = Path.Combine(dir, file);
        Assert.True(File.Exists(exe), $"找不到 envx 可执行文件：{exe}");
        return exe;
    }

    /// <summary>先交出一段合法正文，再抛 I/O 错误。用来确认失败路径不解析这部分字节。</summary>
    private sealed class PartialThenIoStream : Stream
    {
        private int _offset;
        private static readonly byte[] Payload = "ENVX_PARTIAL_KEY=synthetic-secret\n"u8.ToArray();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_offset < Payload.Length)
            {
                int n = Math.Min(buffer.Length, Payload.Length - _offset);
                Payload.AsSpan(_offset, n).CopyTo(buffer);
                _offset += n;
                return n;
            }

            throw new IOException("ENVX_SYNTHETIC_IO");
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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
