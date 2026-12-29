using System.Text;

namespace Whichx.Tests;

/// <summary>
/// TraceClassifier 纯逻辑单测（假探针注入，不触真实文件系统）：
/// 覆盖 Windows 判定序（symlink → App Execution Alias → Scoop shim → .cmd/.bat → MZ 魔数）
/// 与 Unix 判定序（symlink → shebang → ELF/Mach-O），以及各文本解析启发式。
/// </summary>
public class TraceClassifierTests
{
    /// <summary>假文件探针：全部判定材料由测试用例显式注入。</summary>
    private sealed class FakeInspector : IFileInspector
    {
        public Dictionary<string, string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, byte[]> Heads { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ReparsePoints { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, long> Lengths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void AddText(string path, string content) => Heads[path] = Encoding.UTF8.GetBytes(content);

        public bool FileExists(string path) => Heads.ContainsKey(path) || Lengths.ContainsKey(path);

        public long FileLength(string path)
            => Lengths.TryGetValue(path, out long length) ? length
                : Heads.TryGetValue(path, out byte[]? bytes) ? bytes.Length : -1;

        public bool IsReparsePoint(string path) => ReparsePoints.Contains(path);

        public string? GetLinkTarget(string path) => Links.TryGetValue(path, out string? target) ? target : null;

        public byte[] ReadHead(string path, int maxBytes)
            => Heads.TryGetValue(path, out byte[]? bytes) ? bytes[..Math.Min(bytes.Length, maxBytes)] : [];

        public string? FileVersion(string path) => null; // 版本探测不在 TraceClassifier 判定路径上

        public (long Size, DateTimeOffset ModifiedUtc)? Stat(string path) => null; // Stat 不在 TraceClassifier 判定路径上

        public string? ContentHash(string path) => null; // ContentHash 不在 TraceClassifier 判定路径上
    }

    /// <summary>当前平台风格的绝对路径（symlink 追踪走 Path.GetFullPath，需平台合法的基路径）。</summary>
    private static string Abs(params string[] parts)
        => Path.Combine(OperatingSystem.IsWindows() ? @"C:\fake" : "/fake", Path.Combine(parts));

    // ---- Windows 判定序 ----

    [Fact]
    public void EmptyExe_Unknown()
    {
        // 0 字节普通文件：无任何特征 → unknown（不视为错误，设计文档 §2.3）
        var fs = new FakeInspector();
        fs.Lengths[@"C:\bin\tool.exe"] = 0;
        TraceDto trace = TraceClassifier.Classify(@"C:\bin\tool.exe", isWindows: true, fs);
        Assert.Equal("unknown", trace.Type);
        Assert.Null(trace.Target);
        Assert.Empty(trace.Chain);
    }

    [Fact]
    public void MzMagic_Binary()
    {
        var fs = new FakeInspector();
        fs.AddText(@"C:\bin\tool.exe", "MZ\u0090\0");
        TraceDto trace = TraceClassifier.Classify(@"C:\bin\tool.exe", isWindows: true, fs);
        Assert.Equal("binary", trace.Type);
        Assert.Null(trace.Target);
        Assert.Empty(trace.Chain);
    }

    [Fact]
    public void ZeroByteReparsePoint_AppExecutionAlias_ShimWithNullTarget()
    {
        // App Execution Alias：0 字节重解析点，目标无法只读解析 → shim / target=null
        var fs = new FakeInspector();
        fs.ReparsePoints.Add(@"C:\WindowsApps\python.exe");
        fs.Lengths[@"C:\WindowsApps\python.exe"] = 0;
        TraceDto trace = TraceClassifier.Classify(@"C:\WindowsApps\python.exe", isWindows: true, fs);
        Assert.Equal("shim", trace.Type);
        Assert.Null(trace.Target);
        Assert.Empty(trace.Chain);
    }

    [Fact]
    public void ScoopShim_SidecarDeclaresTarget()
    {
        // Scoop shim：旁置 .shim 文件的 path = 行声明真实目标（值可被双引号包裹）
        var fs = new FakeInspector();
        fs.AddText(@"C:\scoop\shims\python.exe", "MZ");
        fs.AddText(@"C:\scoop\shims\python.shim", "path = \"C:\\scoop\\apps\\python\\python.exe\"\r\nargs = \r\n");
        TraceDto trace = TraceClassifier.Classify(@"C:\scoop\shims\python.exe", isWindows: true, fs);
        Assert.Equal("shim", trace.Type);
        Assert.Equal(@"C:\scoop\apps\python\python.exe", trace.Target);
        Assert.Equal(new[] { @"C:\scoop\shims\python.exe", @"C:\scoop\apps\python\python.exe" }, trace.Chain);
    }

    [Fact]
    public void CmdScript_QuotedAbsoluteTarget()
    {
        var fs = new FakeInspector();
        fs.AddText(@"C:\bin\wrap.cmd", "@echo off\r\n@\"C:\\real\\tool.exe\" %*\r\n");
        TraceDto trace = TraceClassifier.Classify(@"C:\bin\wrap.cmd", isWindows: true, fs);
        Assert.Equal("script", trace.Type);
        Assert.Equal(@"C:\real\tool.exe", trace.Target);
        Assert.Equal(new[] { @"C:\bin\wrap.cmd", @"C:\real\tool.exe" }, trace.Chain);
    }

    [Fact]
    public void CmdScript_NoForwardLine_TargetNull()
    {
        // 无含 %* 的转发行：仍判定为 script，target=null（无法识别目标不视为错误）
        var fs = new FakeInspector();
        fs.AddText(@"C:\bin\hello.bat", "@echo off\r\necho hello\r\n");
        TraceDto trace = TraceClassifier.Classify(@"C:\bin\hello.bat", isWindows: true, fs);
        Assert.Equal("script", trace.Type);
        Assert.Null(trace.Target);
        Assert.Empty(trace.Chain);
    }

    [WindowsOnlyFact]
    public void CmdScript_Dp0ExpandedToScriptDirectory()
    {
        // %~dp0（脚本所在目录，含尾分隔符）按候选目录展开——依赖 Windows 路径语义，条件跳过
        var fs = new FakeInspector();
        fs.AddText(@"C:\shims\node.cmd", "@\"%~dp0node.exe\" %*\r\n");
        TraceDto trace = TraceClassifier.Classify(@"C:\shims\node.cmd", isWindows: true, fs);
        Assert.Equal("script", trace.Type);
        Assert.Equal(@"C:\shims\node.exe", trace.Target);
    }

    // ---- 符号链接（平台通用分支；路径按当前平台风格构造） ----

    [Fact]
    public void Symlink_SingleHop_ChainContainsSelfAndTarget()
    {
        var fs = new FakeInspector();
        string link = Abs("bin", "tool");
        string target = Abs("real", "tool");
        fs.Links[link] = target;
        TraceDto trace = TraceClassifier.Classify(link, OperatingSystem.IsWindows(), fs);
        Assert.Equal("symlink", trace.Type);
        Assert.Equal(target, trace.Target);
        Assert.Equal(new[] { link, target }, trace.Chain);
    }

    [Fact]
    public void Symlink_RelativeTarget_ResolvedAgainstLinkDirectory()
    {
        // 相对目标按链接所在目录解析为绝对路径
        var fs = new FakeInspector();
        string link = Abs("bin", "tool");
        fs.Links[link] = Path.Combine("..", "real", "tool");
        TraceDto trace = TraceClassifier.Classify(link, OperatingSystem.IsWindows(), fs);
        Assert.Equal("symlink", trace.Type);
        Assert.Equal(Abs("real", "tool"), trace.Target);
    }

    [Fact]
    public void Symlink_MultiHop_FullChain_TargetIsFirstHop()
    {
        var fs = new FakeInspector();
        string a = Abs("a");
        string b = Abs("b");
        string c = Abs("c");
        fs.Links[a] = b;
        fs.Links[b] = c;
        TraceDto trace = TraceClassifier.Classify(a, OperatingSystem.IsWindows(), fs);
        Assert.Equal("symlink", trace.Type);
        Assert.Equal(b, trace.Target);   // target 为直接目标（第一跳）
        Assert.Equal(new[] { a, b, c }, trace.Chain);
    }

    [Fact]
    public void Symlink_Loop_TerminatesWithPartialChain()
    {
        // a → b → a 环：visited 集命中即终止，已走过的链原样输出
        var fs = new FakeInspector();
        string a = Abs("a");
        string b = Abs("b");
        fs.Links[a] = b;
        fs.Links[b] = a;
        TraceDto trace = TraceClassifier.Classify(a, OperatingSystem.IsWindows(), fs);
        Assert.Equal("symlink", trace.Type);
        Assert.Equal(new[] { a, b }, trace.Chain);
    }

    // ---- Unix 判定序 ----

    [Fact]
    public void ElfMagic_Binary()
    {
        var fs = new FakeInspector();
        fs.Heads["/usr/bin/tool"] = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1];
        TraceDto trace = TraceClassifier.Classify("/usr/bin/tool", isWindows: false, fs);
        Assert.Equal("binary", trace.Type);
    }

    [Fact]
    public void MachOMagic_Binary()
    {
        var fs = new FakeInspector();
        fs.Heads["/usr/bin/tool"] = [0xCF, 0xFA, 0xED, 0xFE, 0x07];
        TraceDto trace = TraceClassifier.Classify("/usr/bin/tool", isWindows: false, fs);
        Assert.Equal("binary", trace.Type);
    }

    [Fact]
    public void ShebangScript_ExecLine_TargetExtracted()
    {
        var fs = new FakeInspector();
        fs.AddText("/usr/local/bin/tool", "#!/bin/sh\nexec /usr/libexec/real-tool \"$@\"\n");
        TraceDto trace = TraceClassifier.Classify("/usr/local/bin/tool", isWindows: false, fs);
        Assert.Equal("script", trace.Type);
        Assert.Equal("/usr/libexec/real-tool", trace.Target);
        Assert.Equal(new[] { "/usr/local/bin/tool", "/usr/libexec/real-tool" }, trace.Chain);
    }

    [Fact]
    public void ShebangScript_NoExecLine_TargetNull()
    {
        var fs = new FakeInspector();
        fs.AddText("/usr/local/bin/tool", "#!/usr/bin/env bash\necho hi\n");
        TraceDto trace = TraceClassifier.Classify("/usr/local/bin/tool", isWindows: false, fs);
        Assert.Equal("script", trace.Type);
        Assert.Null(trace.Target);
    }

    // ---- 文本解析启发式（纯函数直测） ----

    [Theory]
    [InlineData("path = \"C:\\apps\\t.exe\"", "C:\\apps\\t.exe")]
    [InlineData("path = C:\\apps\\t.exe", "C:\\apps\\t.exe")]
    [InlineData("PATH=C:\\apps\\t.exe", "C:\\apps\\t.exe")]
    [InlineData("args = -x", null)]
    [InlineData("", null)]
    public void ParseScoopShim_PathLine(string text, string? expected)
        => Assert.Equal(expected, TraceClassifier.ParseScoopShim(text));

    [Theory]
    [InlineData("C:\\tools\\run.exe %*", "C:\\shims", "C:\\tools\\run.exe")]
    [InlineData("@\"%~dp0..\\node.exe\" %*", "C:\\shims", "C:\\shims\\..\\node.exe")]
    [InlineData("@rem %*\n:: %*\n@echo %*\n@CaLL\t\"%~dp0old release\\git.cmd\" %*", "C:\\shims", "C:\\shims\\old release\\git.cmd")]
    [InlineData("REM old %*\r\necho %*", "C:\\shims", null)]
    [InlineData("call :launch %*", "C:\\shims", null)]
    [InlineData("call %*", "C:\\shims", null)]
    [InlineData("caller.exe %*", "C:\\shims", "caller.exe")]
    [InlineData("echo-tool.cmd %*", "C:\\shims", "echo-tool.cmd")]
    [InlineData("call \"incomplete %*", "C:\\shims", null)]
    [InlineData("@echo off", "C:\\shims", null)]
    public void ParseCmdForward_Heuristics(string text, string dir, string? expected)
        => Assert.Equal(expected, TraceClassifier.ParseCmdForward(text, dir));

    [Theory]
    [InlineData("#!/bin/sh\nexec /bin/real \"$@\"", "/bin/real")]
    [InlineData("#!/bin/sh\nexec \"/opt/my tool/bin/real\" \"$@\"", "/opt/my tool/bin/real")]
    [InlineData("#!/bin/sh\nexec\t'/opt/old tool/bin/real' \"$@\"", "/opt/old tool/bin/real")]
    [InlineData("#!/bin/sh\nexec '/opt/old tool/bin/real", null)]
    [InlineData("#!/bin/sh\nexec '/opt/old tool'/bin/real \"$@\"", null)]
    [InlineData("#!/bin/sh\nexec /opt/'old tool'/bin/real \"$@\"", null)]
    [InlineData("#!/bin/sh\nexec -a alias /bin/real", null)]
    [InlineData("#!/bin/sh\necho hi", null)]
    public void ParseShebangForward_ExecLine(string text, string? expected)
        => Assert.Equal(expected, TraceClassifier.ParseShebangForward(text));
}
