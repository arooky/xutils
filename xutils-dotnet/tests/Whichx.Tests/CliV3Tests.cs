using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// v0.3 呈现层命令级测试：path 分组报告（设计文档 §2.5）与 resolve --all / -a 全部命中展示。
/// 呈现层重排不触碰 --json 轨：两处均以字节级 golden 锁定 JSON 输出不变。
/// 共享骨架（Run / TempPath / 夹具辅助）见 CliRunner.cs，所有用例经全局锁串行执行。
/// </summary>
public class CliV3Tests
{
    // ---- path 分组报告补充场景（设计文档 §2.5，v0.3） ----

    [Fact]
    public void PathGrouped_MixedWithRelativeEntry_FullGolden()
    {
        // missing + duplicate + 相对项混合：四组全呈现，组内 PATH 原序，对齐宽度按全部条目统一
        using var temp = new TempPath();
        string d1 = temp.Dir("sys");
        string gone = Path.Combine(temp.Root, "old-tools");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup, "."), TestPathExt, "path", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        int width = Math.Max(d1.Length, Math.Max(gone.Length, dup.Length));
        Assert.Equal(
            $"Missing:\n[02] {gone.PadRight(width + 2)}missing\n\n" +
            $"Duplicates:\n[03] {dup.PadRight(width + 2)}duplicate of [01]\n\n" +
            $"Notes:\n[04] {".".PadRight(width + 2)}relative entry\n\n" +
            $"OK:\n[01] {d1}\n",
            r.StdOut);
        // 相对项不计入 problems 统计与退出码
        Assert.Equal("2 problems: 1 missing, 1 duplicate\n", r.StdErr);
    }

    [Fact]
    public void PathGrouped_MissingAndDuplicateSameEntry_HighestSeverityGroupKeepsFullAnnotation()
    {
        // 同时 missing + duplicate 的条目归最高严重性组（Missing:），行内保留完整逗号并列标注
        using var temp = new TempPath();
        string gone = Path.Combine(temp.Root, "gone");
        CliResult r = Run(null, JoinPath(gone, gone), TestPathExt, "path", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        int width = gone.Length;
        Assert.Equal(
            $"Missing:\n[01] {gone.PadRight(width + 2)}missing\n" +
            $"[02] {gone.PadRight(width + 2)}missing, duplicate of [01]\n",
            r.StdOut);
        Assert.Equal("3 problems: 2 missing, 1 duplicate\n", r.StdErr);
    }

    [Fact]
    public void PathGrouped_RelativeEntryOnly_NoProblem_KeepsFlatForm()
    {
        // 仅相对项、无 missing/duplicate：不分组，保持 v0.1/v0.2 平铺形态零变化
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        CliResult r = Run(null, JoinPath(d1, "."), TestPathExt, "path", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"[01] {d1}\n[02] .\n", r.StdOut);
        Assert.Equal("no problems\n", r.StdErr);
    }

    [Fact]
    public void PathGrouped_Json_EntriesKeepPathOrderGolden()
    {
        // --json 轨字节级不变锁定：分组只是渲染层重排，entries 恒为 PATH 原序（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("sys");
        string gone = Path.Combine(temp.Root, "old-tools");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt, "path", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        string sep = OperatingSystem.IsWindows() ? ";" : ":";
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.4.0","command":"path","ok":true,"result":{"separator":"{{sep}}","entries":[{"index":1,"directory":"{{J(d1)}}","exists":true,"duplicate_of":null},{"index":2,"directory":"{{J(gone)}}","exists":false,"duplicate_of":null},{"index":3,"directory":"{{J(dup)}}","exists":true,"duplicate_of":1}],"missing_count":1,"duplicate_count":1},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- --all / -a 人类轨全部命中展示（设计文档 §2.5，v0.3） ----

    [Fact]
    public void ResolveAllExample_MultiHit_HumanGoldenWithAnnotations()
    {
        // "whichx resolve python --all"：候选行尾对齐标注 selected / shadowed by 1
        using var temp = new TempPath();
        string d1 = temp.Dir("dotnet-home");
        string d2 = temp.Dir("shims");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "--all");
        Assert.Equal(0, r.Exit);
        int width = Math.Max(p1.Length, p2.Length);
        Assert.Equal(
            $"Command: dotnet\n\nSelected:\n  {p1}\n\nCandidates:\n" +
            $"  1. {p1.PadRight(width + 2)}selected\n  2. {p2.PadRight(width + 2)}shadowed by 1\n\n" +
            $"PATH precedence:\n  [01] {d1}\n  [02] {d2}\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveAll_SingleHit_HumanGoldenSelectedOnly()
    {
        // 单命中：仅一行标注 selected，无 shadowed 行
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "dotnet", "--all");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $"Command: dotnet\n\nSelected:\n  {p1}\n\nCandidates:\n" +
            $"  1. {p1.PadRight(p1.Length + 2)}selected\n\n" +
            $"PATH precedence:\n  [01] {d1}\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveAll_NotFound_BehaviorUnchanged_Exit1()
    {
        // 未命中：--all 不改变行为（stdout 空、stderr 消息、退出码 1）
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("empty")), TestPathExt,
            "resolve", "nosuchtool", "--all", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Equal("whichx: command 'nosuchtool' not found in PATH\n", r.StdErr);
    }

    [Fact]
    public void ResolveAllExample_Quiet_AllHitsOnePerLine()
    {
        // "whichx resolve python --all -q"：全部命中每行一个（GNU which -a 形态）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "--all", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n{p2}\n", r.StdOut);
    }

    [Fact]
    public void ResolveAll_ShortForm_A_SameAsLongForm()
    {
        // -a 短形式与 --all 等价
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult shortForm = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "-a", "-q");
        CliResult longForm = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "--all", "-q");
        Assert.Equal(0, shortForm.Exit);
        Assert.Equal($"{p1}\n{p2}\n", shortForm.StdOut);
        Assert.Equal(longForm.StdOut, shortForm.StdOut);
    }

    [Fact]
    public void ResolveAll_Batch_HumanOneLinePerHit()
    {
        // stdin 批处理 + --all：每个命中一行 <command> -> <path>（首行即 selected），错误行为不变
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("alfa"));
        string p2 = TempPath.Exe(d2, ExeName("alfa"));
        CliResult r = Run("alfa\nnosuch\n", JoinPath(d1, d2), TestPathExt,
            "resolve", "-", "--all", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"alfa -> {p1}\nalfa -> {p2}\n", r.StdOut);
        Assert.Equal("whichx: nosuch: command 'nosuch' not found in PATH\n", r.StdErr);
    }

    [Fact]
    public void ResolveAll_Batch_Quiet_AllHitsOnePerLine()
    {
        // stdin 批处理 + --all -q：全部命中每行一个路径
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("alfa"));
        string p2 = TempPath.Exe(d2, ExeName("alfa"));
        CliResult r = Run("alfa\n", JoinPath(d1, d2), TestPathExt, "resolve", "-", "--all", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n{p2}\n", r.StdOut);
    }

    [Fact]
    public void ResolveAll_Json_ByteIdenticalToWithoutAll()
    {
        // --json 轨字节级不变锁定：--all 不影响 envelope 与 JSONL 输出（设计文档 §2.5 / §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        TempPath.Exe(d1, ExeName("dotnet"));
        TempPath.Exe(d2, ExeName("dotnet"));
        string path = JoinPath(d1, d2);
        CliResult withAll = Run(null, path, TestPathExt, "resolve", "dotnet", "--json", "--all");
        CliResult without = Run(null, path, TestPathExt, "resolve", "dotnet", "--json");
        Assert.Equal(0, withAll.Exit);
        Assert.Equal(without.StdOut, withAll.StdOut);

        CliResult batchWithAll = Run("dotnet\n", path, TestPathExt, "resolve", "-", "--json", "--all");
        CliResult batchWithout = Run("dotnet\n", path, TestPathExt, "resolve", "-", "--json");
        Assert.Equal(batchWithout.StdOut, batchWithAll.StdOut);
    }

    [Fact]
    public void ResolveAll_WithTrace_AnnotationAndTraceLineCoexist()
    {
        // --all 与 --trace 正交：候选行尾标注 + 下一行 trace 注解同时呈现
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        string p2 = TempPath.Exe(d2, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt,
            "resolve", "tool", "--all", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        int width = Math.Max(p1.Length, p2.Length);
        Assert.Contains($"  1. {p1.PadRight(width + 2)}selected\n     trace: unknown\n", r.StdOut);
        Assert.Contains($"  2. {p2.PadRight(width + 2)}shadowed by 1\n     trace: unknown\n", r.StdOut);
    }

    [Fact]
    public void ResolveAll_WithProbeVersion_AnnotationAndVersionLineCoexist()
    {
        // --all 与 --probe-version 正交：候选行尾标注 + 下一行 version 注解同时呈现
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        string p2 = TempPath.Exe(d2, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt,
            "resolve", "tool", "--all", "--probe-version", "--no-color");
        Assert.Equal(0, r.Exit);
        int width = Math.Max(p1.Length, p2.Length);
        Assert.Contains($"  1. {p1.PadRight(width + 2)}selected\n     version: (none)\n", r.StdOut);
        Assert.Contains($"  2. {p2.PadRight(width + 2)}shadowed by 1\n     version: (none)\n", r.StdOut);
    }

    [Theory]
    [InlineData("whichx resolve python --all           # → Candidates 每行标注 selected / shadowed by 1")]
    [InlineData("whichx resolve python --all -q        # → 全部命中每行一个（GNU which -a 形态）")]
    public void Help_ContainsAllExample(string expectedExample)
    {
        // 示例即契约：--all 两条示例（conventions §1.3，设计文档 §2.5）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains(expectedExample, r.StdOut);
    }
}
