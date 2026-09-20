using System.Runtime.InteropServices;
using System.Text.Json;

namespace Envx.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向与进程环境块均为 I/O，全部用例经全局锁串行执行；
/// 测试变量用 SetEnvironmentVariable 实写，禁止把查找当成纯计算。
/// </summary>
public class CliTests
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
                int exit = Program.Main(args);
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
        Assert.Equal("envx 0.4.0\n", r.StdOut);
    }

    [Fact]
    public void Help_ContainsExamples()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("示例:", r.StdOut);
        Assert.Matches(@"(?m)^\s+envx\s*$", r.StdOut);
        Assert.Contains("envx PATH", r.StdOut);
        Assert.Contains("envx --target process PATH", r.StdOut);
        Assert.Contains("envx --file .env", r.StdOut);
        Assert.Contains("envx --file .env FOO", r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("0    变量已设置（含空值）；无参数时列出完成", r.StdOut);
        Assert.Contains("1    变量未设置", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("3    输入无效（空名称 / 含 '=' / 未知或不受支持的 --target / 非法文件行）", r.StdOut);
        Assert.Contains("4    --file 指定的文件不存在", r.StdOut);
        Assert.Contains("5    --file 无权读取", r.StdOut);
    }

    /// <summary>示例即契约：envx（无参数列出；环境块是 I/O）。</summary>
    [Fact]
    public void Example_List_NoArgs()
    {
        Assert.False(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATH")));
        CliResult r = Run();
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"(?im)^PATH=", r.StdOut);
        Assert.DoesNotMatch(@"name\s+PATH", r.StdOut);
    }

    /// <summary>示例即契约：envx PATH（环境块是 I/O）。</summary>
    [Fact]
    public void Example_Path_ExistsExit0()
    {
        Assert.False(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATH")));
        CliResult r = Run("--no-color", "PATH");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"name\s+PATH", r.StdOut);
        Assert.Matches(@"exists\s+true", r.StdOut);
        Assert.Contains("value", r.StdOut);
    }

    /// <summary>示例即契约：envx --json PATH。</summary>
    [Fact]
    public void Example_Path_JsonShape()
    {
        Assert.False(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATH")));
        CliResult r = Run("--json", "PATH");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("envx", env.GetProperty("tool").GetString());
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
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

    [Fact]
    public void DashName_Exit3()
    {
        CliResult r = Run("-");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("name is empty", r.StdErr);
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
        CliResult r = Run();
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains(env.Name + "=list-me\n", r.StdOut);
    }

    [Fact]
    public void List_Quiet_NamesOnly()
    {
        using var env = new EnvVar(UniqueName(), "secret-value");
        CliResult r = Run("-q");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains(env.Name + "\n", r.StdOut);
        Assert.DoesNotContain("secret-value", r.StdOut);
        Assert.DoesNotContain(env.Name + "=", r.StdOut);
    }

    [Fact]
    public void List_Json_ListedShape()
    {
        using var env = new EnvVar(UniqueName(), "json-list");
        CliResult r = Run("--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement envJson = Envelope(r.StdOut);
        Assert.Equal("envx", envJson.GetProperty("tool").GetString());
        Assert.Equal("0.4.0", envJson.GetProperty("version").GetString());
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
        Assert.Equal("json-list", hit.Value.GetProperty("value").GetString());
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
        Assert.False(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATH")));
        CliResult def = Run("--no-color", "PATH");
        CliResult tagged = Run("--no-color", "--target", "process", "PATH");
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
        CliResult r = Run("--json", "--target", "process");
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
        Assert.Equal("EMPTY=\nFOO=bar\n", r.StdOut);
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
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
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
        Assert.Contains(name + "=from-file\n", listed.StdOut);
        Assert.DoesNotContain("from-process", listed.StdOut);
        Assert.Contains("OTHER=only-file\n", listed.StdOut);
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
}
