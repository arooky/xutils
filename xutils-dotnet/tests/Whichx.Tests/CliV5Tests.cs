using System.Security.Cryptography;
using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// v0.5 enrichment 扩展的命令级测试（设计文档 §2.7）：
/// --stat / --hash / --relative / -0/--zero。
/// 共享骨架（Run / TempPath / 夹具辅助）见 CliRunner.cs，所有用例经全局锁串行执行。
/// </summary>
public class CliV5Tests
{
    // ---- --stat（设计文档 §2.7.1） ----

    /// <summary>--stat 人类轨：候选行下追加 "stat: N bytes, modified ..." 注解行。</summary>
    [Fact]
    public void Resolve_Stat_HumanTrack()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--stat");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("     stat: ", r.StdOut);
        Assert.Contains(" bytes, modified ", r.StdOut);
        // 空文件大小为 0
        Assert.Contains("     stat: 0 bytes, modified ", r.StdOut);
    }

    /// <summary>--stat JSON 轨：candidates 中含 size_bytes 与 modified_utc 字段。</summary>
    [Fact]
    public void Resolve_Stat_Json()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--stat", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("\"size_bytes\":0", r.StdOut);
        Assert.Contains("\"modified_utc\":\"", r.StdOut);
        // modified_utc 格式为 yyyy-MM-ddTHH:mm:ssZ
        Assert.Matches(@"""modified_utc"":""\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z""", r.StdOut);
    }

    /// <summary>无 --stat 时 JSON 不含 size_bytes / modified_utc 字段（v0.1-v0.4 golden 字节级兼容）。</summary>
    [Fact]
    public void Resolve_WithoutStat_JsonUnchanged()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.DoesNotContain("size_bytes", r.StdOut);
        Assert.DoesNotContain("modified_utc", r.StdOut);
    }

    /// <summary>
    /// POSIX 去掉读权限不影响 stat（whichx.md §2.7.1：不可访问才是 null）。
    /// 人类轨与 JSON 轨都断言 size 仍可用，而不是 (inaccessible)。
    /// </summary>
    [UnixOnlyFact]
    public void Resolve_Stat_WithoutReadPermission_StillAvailable()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        // UnixOnlyFact 在 Windows 上跳过；运行时守卫满足 CA1416。
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(p1, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--stat", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("\"size_bytes\":0", r.StdOut);
        Assert.DoesNotContain("\"size_bytes\":null", r.StdOut);
        Assert.Matches(@"""modified_utc"":""\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z""", r.StdOut);
        CliResult human = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--stat", "--no-color");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("     stat: 0 bytes, modified ", human.StdOut);
        Assert.DoesNotContain("stat: (inaccessible)", human.StdOut);
    }

    /// <summary>--stat 示例即契约：resolve --help 含 --stat 示例行。</summary>
    [Fact]
    public void Resolve_Help_ContainsStatExample()
    {
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("whichx resolve dotnet --stat", r.StdOut);
    }

    // ---- --hash（设计文档 §2.7.2） ----

    /// <summary>--hash 已知内容：写入固定字节的临时文件，预计算 SHA-256 前 8 字节 hex，断言匹配。</summary>
    [Fact]
    public void Resolve_Hash_KnownContent()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        // 写入已知内容的文件
        string fileName = ExeName("tool");
        string p1 = Path.Combine(d1, fileName);
        byte[] content = "hello"u8.ToArray();
        File.WriteAllBytes(p1, content);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(p1,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        // 预计算期望値：SHA-256 前 8 字节 hex
        string expected = Convert.ToHexStringLower(SHA256.HashData(content)[..8]);
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--hash", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains($"\"content_hash\":\"{expected}\"", r.StdOut);
    }

    /// <summary>无 --hash 时 JSON 不含 content_hash 字段（v0.1-v0.4 golden 字节级兼容）。</summary>
    [Fact]
    public void Resolve_Hash_WithoutFlag_Unchanged()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.DoesNotContain("content_hash", r.StdOut);
    }

    /// <summary>--hash 对不可读文件：JSON 输出 null。</summary>
    [UnixOnlyFact]
    public void Resolve_Hash_Inaccessible()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(p1, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--hash", "--json");
        Assert.Contains("\"content_hash\":null", r.StdOut);
        CliResult human = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--hash", "--no-color");
        Assert.Contains("hash: (inaccessible)", human.StdOut);
    }

    /// <summary>--hash 示例即契约：resolve --help 含 --hash 示例行。</summary>
    [Fact]
    public void Resolve_Help_ContainsHashExample()
    {
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("whichx resolve dotnet --hash", r.StdOut);
    }

    // ---- --relative（设计文档 §2.7.3） ----

    /// <summary>--relative 同父目录：cwd 为候选所在目录，相对路径为文件名本身。</summary>
    [Fact]
    public void Resolve_Relative_SameParent()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        // cwd 切换在 CliRunner 全局锁内完成，避免进程级状态泄漏到其他串行用例（Fix 5）
        CliResult r = RunInCwd(d1, null, JoinPath(d1), TestPathExt, "resolve", "tool", "--relative", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        // cwd == d1，候选就在 d1 内，相对路径就是文件名
        string expected = ExeName("tool");
        Assert.Contains($"\"relative\":\"{expected}\"", r.StdOut);
    }

    /// <summary>--relative Windows 跨盘符：无公共根时 relative 为 null（设计文档 §2.7.3）。</summary>
    [WindowsCrossVolumeFact]
    public void Resolve_Relative_CrossDrive_Null()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        // 发现后若设备消失，执行阶段必须失败，不将其记为成功。
        string? otherRoot = CrossDrive.Find(d1);
        Assert.NotNull(otherRoot);
        // cwd 切换在 CliRunner 全局锁内完成，避免进程级状态泄漏（Fix 5）
        CliResult r = RunInCwd(otherRoot, null, JoinPath(d1), TestPathExt, "resolve", "tool", "--relative", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("\"relative\":null", r.StdOut);
        CliResult human = RunInCwd(otherRoot, null, JoinPath(d1), TestPathExt, "resolve", "tool", "--relative", "--no-color");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Empty(human.StdErr);
        Assert.Contains("tool", human.StdOut);
        Assert.DoesNotContain("relative:", human.StdOut);
    }

    [Fact]
    public void CrossDrive_SkipsUnavailableAndAliasedRoots()
    {
        string? Volume(string root) => root switch
        {
            @"C:\" or @"H:\" => "vol1",
            @"I:\" => "vol2",
            _ => null
        };
        Assert.Equal(@"I:\", CrossDrive.Select(@"C:\", [@"C:\", @"D:\", @"H:\", @"I:\"], Volume));
        Assert.Null(CrossDrive.Select(@"C:\", [@"D:\", @"H:\"], Volume));
        Assert.Null(CrossDrive.Select(@"D:\", [@"I:\"], Volume));
    }

    /// <summary>--relative PATH 含相对目录项：候选路径为相对路径时 relative 字段正确输出，不误判为跨根（Fix 1 回归）。</summary>
    [Fact]
    public void Resolve_Relative_RelativePathEntry()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin");
        TempPath.Exe(bin, ExeName("tool"));
        // cwd = temp.Root，PATH = "bin"（相对目录项）→ 候选路径为相对路径 "bin\tool.exe"。
        // 旧实现用 string.Equals(relative, path) 判跨根：GetRelativePath 对相对参数按 cwd 展开后原样返回，
        // 等值命中 → 误判跨根 → relative 误为 null；新实现用 Path.IsPathRooted 判据，相对路径非 rooted → 正确输出。
        CliResult r = RunInCwd(temp.Root, null, "bin", TestPathExt, "resolve", "tool", "--relative", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        string absolute = Path.Combine(temp.Root, "bin", ExeName("tool"));
        string relative = Path.Combine("bin", ExeName("tool"));
        Assert.Contains($"\"selected\":\"{J(absolute)}\"", r.StdOut);
        Assert.Contains($"\"relative\":\"{J(relative)}\"", r.StdOut);
        Assert.DoesNotContain($"\"selected\":\"{J(relative)}\"", r.StdOut);
    }

    /// <summary>无 --relative 时 JSON 不含 relative 字段（v0.1-v0.4 golden 字节级兼容）。</summary>
    [Fact]
    public void Resolve_Relative_WithoutFlag_Unchanged()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.DoesNotContain("\"relative\"", r.StdOut);
    }

    /// <summary>--relative 示例即契约：resolve --help 含 --relative 示例行。</summary>
    [Fact]
    public void Resolve_Help_ContainsRelativeExample()
    {
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("whichx resolve dotnet --relative", r.StdOut);
    }

    // ---- -0/--zero（设计文档 §2.7.4） ----

    /// <summary>resolve -q -0：stdout 为 {path}\0（NUL 结尾，无换行）。</summary>
    [Fact]
    public void Resolve_Quiet_Zero()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "-q", "-0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal($"{p1}\0", r.StdOut);
    }

    /// <summary>resolve --all -q -0：多候选逐记录 NUL 终止（设计文档 §2.7.4：{p1}\0{p2}\0）。</summary>
    [Fact]
    public void Resolve_All_Quiet_Zero()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        string p2 = TempPath.Exe(d2, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "tool", "--all", "-q", "-0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        // 多候选：逐记录 NUL 终止，不含换行（xargs -0 主管道用例）
        Assert.Equal($"{p1}\0{p2}\0", r.StdOut);
    }

    /// <summary>-0 与 --json 互斥：退出码 2。</summary>
    [Fact]
    public void Zero_Json_MutualExclusion()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "-0", "--json");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("-0/--zero 与 --json 互斥", r.StdErr);
    }

    /// <summary>man -0：拒绝，退出码 2。</summary>
    [Fact]
    public void Man_Zero_Rejected()
    {
        CliResult r = Run(null, null, null, "man", "-0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("man: 不接受 -0/--zero", r.StdErr);
    }

    /// <summary>completion bash -0：拒绝，退出码 2。</summary>
    [Fact]
    public void Completion_Zero_Rejected()
    {
        CliResult r = Run(null, null, null, "completion", "bash", "-0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("completion: 不接受 -0/--zero", r.StdErr);
    }

    /// <summary>path -q -0：每目录逐记录 NUL 终止（设计文档 §2.7.4：{d1}\0{d2}\0）。</summary>
    [Fact]
    public void Path_Quiet_Zero()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "path", "-q", "-0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        // -q 形态：目录路径本身，逐记录 NUL 终止，不含换行
        Assert.Equal($"{d1}\0{d2}\0", r.StdOut);
    }
}
