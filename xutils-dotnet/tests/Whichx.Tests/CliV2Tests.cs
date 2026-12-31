using System.Text;
using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// v0.2 命令级测试：--env 环境快照替换、--trace 解析链判定、--probe-version 只读版本探测
/// （设计文档 §2.3 / §4.2；golden 断言覆盖人类轨与 --json 轨，--help 每条示例即契约）。
/// 共享骨架（Run / TempPath / 夹具辅助）见 CliRunner.cs，所有用例经全局锁串行执行。
/// </summary>
public class CliV2Tests
{
    // ---- --env 环境快照替换（设计文档 §2.3，v0.2） ----

    /// <summary>在临时目录写入快照文件，返回全路径。</summary>
    private static string Snapshot(TempPath temp, string json)
    {
        string file = Path.Combine(temp.Root, "snapshot.json");
        File.WriteAllText(file, json);
        return file;
    }

    [Fact]
    public void ResolveEnv_SnapshotReplacesCurrentPath()
    {
        // 快照的 path 替代当前环境：命中快照目录而非进程 PATH 目录
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        TempPath.Exe(current, ExeName("tool"));
        string p2 = TempPath.Exe(snapDir, ExeName("tool"));
        string file = Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }""");
        CliResult r = Run(null, JoinPath(current), TestPathExt, "resolve", "tool", "-q", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p2}\n", r.StdOut);
    }

    [Theory]
    [InlineData("private-first", "private-second")]
    [InlineData("private-second", "private-first")]
    public void Env_DuplicatePathNeverSelectsEitherCandidate(string first, string second)
    {
        using var temp = new TempPath();
        string selected = TempPath.Exe(temp.Dir(first), ExeName("pick"));
        TempPath.Exe(temp.Dir(second), ExeName("pick"));
        string file = Snapshot(temp, $$"""{"PATH":"{{first}}","metadata":true}""");
        var single = RunInCwd(temp.Root, null, second, TestPathExt, "--env", file, "pick");
        Assert.Equal(0, single.Exit);
        Assert.Equal($"{selected}\n", single.StdOut);
        Assert.Empty(single.StdErr);

        file = Snapshot(temp, $$"""{"PATH":"{{first}}","path":"{{second}}"}""");
        var machine = RunInCwd(temp.Root, null, second, TestPathExt, "--json", "--env", file, "pick");
        Assert.Equal(ExitCodes.InvalidInput, machine.Exit);
        Assert.Empty(machine.StdErr);
        Assert.DoesNotContain("private-", machine.StdOut);
        using var doc = System.Text.Json.JsonDocument.Parse(machine.StdOut);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, doc.RootElement.GetProperty("result").ValueKind);
        Assert.Equal("invalid_env_file", doc.RootElement.GetProperty("error").GetProperty("code").GetString());

        var human = RunInCwd(temp.Root, null, second, TestPathExt, "path", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Empty(human.StdOut);
        Assert.Contains("一次", human.StdErr);
        Assert.DoesNotContain("private-", human.StdErr);
    }

    [Fact]
    public void PathEnv_DiagnosesSnapshotEntries()
    {
        // path --env：诊断快照中的 PATH 而非当前环境（设计文档 §2.3：两子命令均接受）
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        CliResult r = Run(null, JoinPath(current), TestPathExt, "path", "-q", "--env",
            Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }"""));
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{snapDir}\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveEnv_SnapshotPathextReplacesCurrent()
    {
        // 快照的 pathext 同样替代：进程 PATHEXT 为 .exe，快照声明 .cmd → 命中 tool.cmd
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, "tool.cmd");
        string file = Snapshot(temp, $$"""{ "path": "{{J(d1)}}", "pathext": ".cmd" }""");
        CliResult r = Run(null, JoinPath(d1), ".exe", "resolve", "tool", "-q", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    [Fact]
    public void ResolveEnv_FileNotFound_Exit4_JsonGolden()
    {
        // 快照文件不存在 → env_file_not_found，退出码 4（设计文档 §2.3 / §3）
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--json", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.7.8","command":"resolve","ok":false,"result":null,"error":{"code":"env_file_not_found","message":"env snapshot file not found: '{{{J(missing)}}}'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveEnv_FileNotFound_HumanTrack_StderrExit4()
    {
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--no-color", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("env snapshot file not found", r.StdErr);
    }

    [Theory]
    [InlineData("path")]
    [InlineData("PATH")]
    public void DirectoryArray_ExplainsRequiredStringWithoutEchoingTheArray(string key)
    {
        using var temp = new TempPath();
        string file = Snapshot(temp, "{\"" + key + "\":[\"private-directory\"]}");
        var human = Run(null, null, TestPathExt, "path", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Empty(human.StdOut);
        Assert.Contains("PATH 原始字符串", human.StdErr);
        Assert.DoesNotContain("private-directory", human.StdErr);
        var machine = Run(null, null, TestPathExt, "resolve", "tool", "--env", file, "--json");
        Assert.Equal(ExitCodes.InvalidInput, machine.Exit);
        Assert.Contains("invalid_env_file", machine.StdOut);
        Assert.DoesNotContain("private-directory", machine.StdOut);
        Assert.DoesNotContain("private-directory", machine.StdErr);
        using var doc = System.Text.Json.JsonDocument.Parse(machine.StdOut);
        Assert.Contains("目录数组", doc.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void ResolveEnv_InvalidJson_Exit3()
    {
        // 快照非 JSON → invalid_env_file，退出码 3
        using var temp = new TempPath();
        string file = Snapshot(temp, "not json");
        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--json", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("\"code\":\"invalid_env_file\"", r.StdOut);
        Assert.Contains("not valid JSON", r.StdOut);
    }

    [Fact]
    public void PathEnv_MissingPathField_Exit3()
    {
        // 缺 path 字段 → invalid_env_file，退出码 3（path 子命令同样生效）
        using var temp = new TempPath();
        string file = Snapshot(temp, """{ "pathext": ".EXE" }""");
        CliResult r = Run(null, null, TestPathExt, "path", "--no-color", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("missing 'path' field", r.StdErr);
    }

    [Fact]
    public void PathEnv_FileNotFound_Exit4_JsonGolden()
    {
        // path --env 快照文件不存在 → env_file_not_found，退出码 4（与 resolve 同一错误出口，设计文档 §2.3 / §3）
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "path", "--json", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.7.8","command":"path","ok":false,"result":null,"error":{"code":"env_file_not_found","message":"env snapshot file not found: '{{{J(missing)}}}'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void PathEnv_FileNotFound_HumanTrack_StderrExit4()
    {
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "path", "--no-color", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("env snapshot file not found", r.StdErr);
    }

    [Fact]
    public void Help_ContainsEnvExampleAndExitCode4()
    {
        // 示例即契约：--env 示例与退出码 4 行（conventions §1.3 / §2）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains("whichx resolve dotnet --env terminal-a.json", r.StdOut);
        Assert.Contains("--env <file>", r.StdOut);
        Assert.Contains("whichx man", r.StdOut);
    }

    [Fact]
    public void ResolveEnv_IllegalUtf8_Exit3_DoesNotSubstitute()
    {
        // 非法 UTF-8 不得换成 U+FFFD 后继续解析。
        using var temp = new TempPath();
        byte[] head = Encoding.UTF8.GetBytes("{\"path\":\"a");
        byte[] tail = Encoding.UTF8.GetBytes("b\"}");
        byte[] bytes = new byte[head.Length + 1 + tail.Length];
        head.CopyTo(bytes, 0);
        bytes[head.Length] = 0xFF;
        tail.CopyTo(bytes, head.Length + 1);
        string file = WriteBytes(temp, bytes);

        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--json", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("\"code\":\"invalid_env_file\"", r.StdOut);
        Assert.Contains("invalid encoding", r.StdOut);
        Assert.DoesNotContain("\uFFFD", r.StdOut);
        Assert.DoesNotContain("\uFFFD", r.StdErr);
    }

    [Fact]
    public void ResolveEnv_TruncatedUtf16_Exit3()
    {
        using var temp = new TempPath();
        byte[] body = Encoding.Unicode.GetBytes("{\"path\":\"/usr/bin\"}");
        byte[] bytes = new byte[2 + body.Length - 1];
        bytes[0] = 0xFF;
        bytes[1] = 0xFE;
        body.AsSpan(0, body.Length - 1).CopyTo(bytes.AsSpan(2));
        string file = WriteBytes(temp, bytes);

        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--no-color", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("invalid encoding", r.StdErr);
        Assert.DoesNotContain("\uFFFD", r.StdErr);
    }

    [Fact]
    public void ResolveEnv_Utf8Bom_ResolvesSnapshotPath()
    {
        using var temp = new TempPath();
        string snapDir = temp.Dir("snapshot");
        string selected = TempPath.Exe(snapDir, ExeName("tool"));
        byte[] json = Encoding.UTF8.GetBytes($$"""{ "path": "{{J(snapDir)}}" }""");
        byte[] bytes = new byte[3 + json.Length];
        bytes[0] = 0xEF;
        bytes[1] = 0xBB;
        bytes[2] = 0xBF;
        json.CopyTo(bytes, 3);

        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "-q", "--env", WriteBytes(temp, bytes));
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{selected}\n", r.StdOut);
    }

    [Fact]
    public void ResolveEnv_PowerShellUtf16LeBom_ResolvesSnapshotPath()
    {
        // 合成带 BOM 的 UTF-16 LE 快照，形状对齐 Windows PowerShell 5.1 的重定向，不读真实环境。
        using var temp = new TempPath();
        string snapDir = temp.Dir("snapshot");
        string selected = TempPath.Exe(snapDir, ExeName("tool"));
        string json = "{\r\n    \"path\":  \"" + J(snapDir) + "\"\r\n}\r\n";
        byte[] body = Encoding.Unicode.GetBytes(json);
        byte[] bytes = new byte[2 + body.Length];
        bytes[0] = 0xFF;
        bytes[1] = 0xFE;
        body.CopyTo(bytes, 2);

        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "-q", "--env", WriteBytes(temp, bytes));
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{selected}\n", r.StdOut);
        Assert.DoesNotContain("\uFFFD", r.StdOut);
    }

    private static string WriteBytes(TempPath temp, byte[] bytes)
    {
        string file = Path.Combine(temp.Root, "snapshot.bin.json");
        File.WriteAllBytes(file, bytes);
        return file;
    }

    // ---- --env 与 stdin 批处理组合（设计文档 §2.3：快照加载失败直接结束，不读 stdin） ----

    [Fact]
    public void StdinBatchEnv_ResolvesAgainstSnapshotPath_JsonlGolden()
    {
        // 成功路径：批处理在快照 PATH 下解析——命中快照目录而非进程 PATH 目录（同名工具两处都有）
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        TempPath.Exe(current, ExeName("alfa"));
        string p2 = TempPath.Exe(snapDir, ExeName("alfa"));
        string file = Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }""");
        CliResult r = Run("alfa\n", JoinPath(current), TestPathExt, "resolve", "-", "--json", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(p2)}}","candidates":[{"path":"{{J(p2)}}","directory":"{{J(snapDir)}}","path_index":1}]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchEnv_HumanTrack_ResolvesAgainstSnapshotPath()
    {
        // 人类轨同样生效：紧凑单行形态给出快照 PATH 下的解析结果
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        TempPath.Exe(current, ExeName("alfa"));
        string p2 = TempPath.Exe(snapDir, ExeName("alfa"));
        string file = Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }""");
        CliResult r = Run("alfa\n", JoinPath(current), TestPathExt, "resolve", "-", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal($"alfa -> {p2}\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void StdinBatchEnv_FileNotFound_Exit4_SingleEnvelopeNoJsonlLines()
    {
        // 失败路径 A：快照文件不存在 → 直接结束不读 stdin——stdout 仅一行 envelope，无任何 JSONL 结果行
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run("alfa\nbravo\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.7.8","command":"resolve","ok":false,"result":null,"error":{"code":"env_file_not_found","message":"env snapshot file not found: '{{{J(missing)}}}'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchEnv_InvalidJson_Exit3_DoesNotConsumeStdin()
    {
        // 失败路径 B：快照非 JSON → invalid_env_file 退出码 3，同样不消费 stdin（不输出任何结果行）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        string file = Snapshot(temp, "not json");
        CliResult r = Run("alfa\nbravo\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("\"code\":\"invalid_env_file\"", r.StdOut);
        Assert.Single(r.StdOut.TrimEnd('\n').Split('\n'));
        Assert.DoesNotContain("\"command\":\"alfa\"", r.StdOut);
    }

    // ---- --trace 解析链判定（设计文档 §2.3，v0.2） ----

    /// <summary>为假可执行文件写入平台对应的可执行魔数（Windows：MZ；Unix：ELF）。</summary>
    private static void WriteMagic(string path)
        => File.WriteAllBytes(path, OperatingSystem.IsWindows()
            ? "MZ"u8.ToArray()
            : [0x7F, (byte)'E', (byte)'L', (byte)'F']);

    /// <summary>尝试创建文件符号链接；无权限（Windows 非开发者模式/非管理员）时返回 false。</summary>
    private static bool TryCreateSymlink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    [Fact]
    public void ResolveTrace_PlainEmptyFile_HumanShowsUnknown()
    {
        // 0 字节普通文件：无任何特征 → unknown，不视为错误（设计文档 §2.3）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"  1. {p1}\n     trace: unknown\n", r.StdOut);
    }

    [Fact]
    public void ResolveTrace_Binary_JsonGolden()
    {
        // 可执行魔数 → binary；JSON 轨 candidates 元素追加 trace 对象（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        WriteMagic(p1);
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--trace");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.7.8","command":"resolve","ok":true,"result":{"command":"tool","selected":"{{{J(p1)}}}","candidates":[{"path":"{{{J(p1)}}}","directory":"{{{J(d1)}}}","path_index":1,"trace":{"type":"binary","target":null,"chain":[]}}]},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveTrace_WithoutFlag_JsonUnchanged()
    {
        // 未请求 --trace 时输出与 v0.1 字节级一致：不出现 trace 字段
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json");
        Assert.Equal(0, r.Exit);
        Assert.DoesNotContain("\"trace\"", r.StdOut);
    }

    [Fact]
    public void ResolveTrace_Symlink_HumanShowsChain()
    {
        // 符号链接：人类轨候选行下展示解析链（FileSystemInfo.LinkTarget，禁反射）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string real = TempPath.Exe(temp.Dir("real"), ExeName("tool"));
        string link = Path.Combine(d1, ExeName("tool"));
        if (!TryCreateSymlink(link, real))
        {
            return; // 无符号链接创建权限（Windows 非开发者模式）：跳过
        }
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"trace: symlink -> {real}", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveTrace_ScoopShim_HumanShowsTarget()
    {
        // Scoop shim：旁置 .shim 文件声明真实目标 → shim + 目标路径
        using var temp = new TempPath();
        string d1 = temp.Dir("shims");
        string target = Path.Combine(temp.Root, "apps", "tool.exe");
        TempPath.Exe(d1, "tool.exe");
        File.WriteAllText(Path.Combine(d1, "tool.shim"), $"path = \"{target}\"\r\nargs = \r\n");
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"trace: shim -> {target}", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveTrace_CmdScript_HumanShowsForwardTarget()
    {
        // .cmd 脚本转发：含 %* 的转发行启发式提取目标
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string real = Path.Combine(temp.Root, "real", "node.exe");
        File.WriteAllText(Path.Combine(d1, "tool.cmd"), $"@echo off\r\n\"{real}\" %*\r\n");
        CliResult r = Run(null, JoinPath(d1), ".cmd", "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"trace: script -> {real}", r.StdOut);
    }

    [Fact]
    public void Help_ContainsTraceExample()
    {
        // 示例即契约：--trace 示例（conventions §1.3）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains("whichx resolve python --trace", r.StdOut);
    }

    // ---- --probe-version 只读版本探测（设计文档 §2.3，v0.2） ----

    [Fact]
    public void ResolveProbeVersion_NoVersionFile_JsonGolden()
    {
        // 无版本信息的文件：file_version 输出显式 null（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.7.8","command":"resolve","ok":true,"result":{"command":"tool","selected":"{{{J(p1)}}}","candidates":[{"path":"{{{J(p1)}}}","directory":"{{{J(d1)}}}","path_index":1,"file_version":null}]},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveProbeVersion_NoVersionFile_HumanShowsNone()
    {
        // 人类轨：探测无结果展示 (none)，不视为错误
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--probe-version", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"  1. {p1}\n     version: (none)\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveProbeVersion_RealPeFile_VersionNonNull()
    {
        // 真实 PE 版本资源：cmd.exe 恒携带 VERSIONINFO → file_version 非 null（只读，不执行）
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        CliResult r = Run(null, system32, ".exe", "resolve", "cmd", "--json", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"file_version\":\"", r.StdOut);
        Assert.DoesNotContain("\"file_version\":null", r.StdOut);
    }

    [Fact]
    public void ResolveProbeVersion_WithoutFlag_JsonUnchanged()
    {
        // 未请求 --probe-version 时不出现 file_version 字段（与 v0.1 字节级一致）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--trace");
        Assert.Equal(0, r.Exit);
        Assert.DoesNotContain("file_version", r.StdOut);
    }

    [Fact]
    public void ResolveTraceAndProbeVersion_BothFieldsPresent()
    {
        // 两 flag 可组合：trace 与 file_version 同时输出
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--trace", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"trace\":{\"type\":\"unknown\"", r.StdOut);
        Assert.Contains("\"file_version\":null", r.StdOut);
    }

    [Fact]
    public void Help_ContainsProbeVersionExample()
    {
        // 示例即契约：--probe-version 示例（conventions §1.3）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains("whichx resolve dotnet --probe-version", r.StdOut);
    }

    // ---- 批处理 JSONL 扩展字段形态（设计文档 §2.3 / §2.4：扩展字段仅 JSONL 行携带） ----

    [Fact]
    public void StdinBatchTrace_JsonlLineCarriesTraceObjectGolden()
    {
        // resolve - --json --trace：JSONL 行的 candidates 元素携带 trace 对象（binary 夹具）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        WriteMagic(p1);
        CliResult r = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--trace");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$$"""{"command":"tool","selected":"{{{J(p1)}}}","candidates":[{"path":"{{{J(p1)}}}","directory":"{{{J(d1)}}}","path_index":1,"trace":{"type":"binary","target":null,"chain":[]}}]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchProbeVersion_JsonlLineHasNullFileVersionGolden()
    {
        // resolve - --json --probe-version：无版本夹具 → JSONL 行含显式 "file_version":null
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"command":"tool","selected":"{{J(p1)}}","candidates":[{"path":"{{J(p1)}}","directory":"{{J(d1)}}","path_index":1,"file_version":null}]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchTraceAndProbeVersion_JsonlLineCarriesBothFields()
    {
        // 两 flag 组合：JSONL 行同时携带 trace 与 file_version（0 字节夹具 → unknown + null）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--trace", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"trace\":{\"type\":\"unknown\",\"target\":null,\"chain\":[]}", r.StdOut);
        Assert.Contains("\"file_version\":null", r.StdOut);
    }
}
