using System.CommandLine;

namespace Pathx.Tests;

public class DailyTaskTests
{
    [Fact]
    public void RootHelp_ListsTasksWithoutImplementationTerms()
    {
        CliResult r = CliRunner.Run(null, "--help");
        Assert.Equal(0, r.Exit);
        Assert.Equal("", r.StdErr);
        Assert.Contains("整理路径", r.StdOut);
        Assert.Contains("用法:", r.StdOut);
        Assert.Contains("无需准备文件", r.StdOut);
        Assert.Contains("pathx normalize", string.Join('\n', r.StdOut.Split('\n').Take(15)));
        string firstScreen = string.Join('\n', r.StdOut.Split('\n').Take(20));
        Assert.Contains("只整理路径文字", firstScreen);
        Assert.Contains("same --physical 比较文件身份", firstScreen);
        Assert.Contains("找到路径实际指向的位置", firstScreen);
        Assert.True(r.StdOut.IndexOf("pathx split", StringComparison.Ordinal) < r.StdOut.IndexOf("全局选项:", StringComparison.Ordinal));
        Assert.DoesNotContain("Usage:", r.StdOut);
        Assert.DoesNotContain("Description:", r.StdOut);
        foreach (Option option in Program.BuildRootCommand().Options.Where(o => !o.Hidden))
        {
            Assert.Contains(option.Name, r.StdOut);
            foreach (string alias in option.Aliases) Assert.Contains(alias, r.StdOut);
        }
        Assert.Contains("整理路径、拆分文件名、比较或转换路径。默认不访问文件系统。", r.StdOut);
        Assert.DoesNotContain("整理路径：", r.StdOut);
        Assert.DoesNotContain("kind / root", r.StdOut);
        Assert.Contains("不与 --json 同用", r.StdOut);
        Assert.Contains("查看用法和示例", r.StdOut);
        Assert.Contains("查看版本", r.StdOut);
        foreach (Command command in Program.BuildRootCommand().Subcommands)
        {
            Assert.InRange(command.Description?.Length ?? 0, 1, 30);
            Assert.Contains($"'{command.Name}:{command.Description}'", CompletionScripts.Zsh);
            foreach (string term in new[] { "词法", "物理", "RFC", "kind", "components", "静态", "模板", "stdout", "内嵌", "Show help", "Show version", "退出码" })
                Assert.DoesNotContain(term, command.Description ?? "");
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(r.StdOut, @"(?m)^  " + System.Text.RegularExpressions.Regex.Escape(command.Name) + @"(?: |$)").Cast<System.Text.RegularExpressions.Match>());
        }
        foreach (string term in new[] { "envelope", "机器轨", "人类轨", "v0.", "补丁", "用法错误", "输入无效", "权限不足", "标准流读写失败", "静态模板", "stdout", "内嵌", "Show help", "Show version" }) Assert.DoesNotContain(term, r.StdOut);
    }

    [Fact]
    public void FullManual_KeepsCompleteErrorAndStreamContract()
    {
        CliResult r = CliRunner.Run(null, "man");
        Assert.Equal(0, r.Exit);
        foreach (string value in new[] { ".B 0", ".B 1", ".B 2", ".B 3", ".B 4", ".B 5", "用法错误", "输入无效", "权限不足", "标准流读写失败" }) Assert.Contains(value, r.StdOut);
    }

    public static IEnumerable<object[]> HelpCommands() => Program.BuildRootCommand().Subcommands.Select(c => new object[] { c.Name });

    [Theory]
    [MemberData(nameof(HelpCommands))]
    public void EverySubHelp_ExplainsCurrentTaskWithoutImplementationHistory(string command)
    {
        CliResult r = CliRunner.Run(null, command, "--help");
        Assert.Equal(0, r.Exit);
        Assert.Equal("", r.StdErr);
        Assert.Contains("Usage:", r.StdOut);
        Assert.Contains("pathx " + command, r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
        Assert.True(r.StdOut.Split('\n').Count(line => line.TrimStart().StartsWith("pathx ")) >= 2);
        foreach (string term in new[] { "envelope", "机器轨", "人类轨", "v0.", "补丁", "用法错误", "输入无效", "权限不足", "标准流读写失败", "静态模板", "stdout", "内嵌", "Show help", "Show version" }) Assert.DoesNotContain(term, r.StdOut);
        if (command is "same" or "isabs" or "is-under" or "relative" or "commonpath")
        {
            Assert.Contains("结果：0 ", r.StdOut);
            Assert.Contains("1 ", r.StdOut);
        }
        else Assert.DoesNotContain("结果：0 ", r.StdOut);
        if (command is "completion" or "man")
            foreach (string option in new[] { "--json", "--as", "--zero", "--read0", "--quiet", "--verbose" }) Assert.DoesNotContain(option, r.StdOut);
        else if (command is "relative" or "same" or "join") Assert.DoesNotContain("--read0", r.StdOut);
    }

    [Fact]
    public void NormalizeBatch_ContinuesAfterInvalidEmptyRecord_AndKeepsUnicode()
    {
        CliResult r = CliRunner.Run("中文/./文件\n\n😀/a/../b\n", "normalize", "-", "--as", "unix");
        Assert.Equal(3, r.Exit); Assert.Equal("中文/文件\n😀/b\n", r.StdOut); Assert.Equal("pathx: 第 2 条记录：路径为空\n", r.StdErr);
    }

    [Fact]
    public void NulBatch_CountsRecordsRatherThanLines_AndKeepsSuccessfulJson()
    {
        CliResult r = CliRunner.Run("a\nb\0\0c\0\0", "normalize", "-", "--read0", "--json");
        Assert.Equal(3, r.Exit);
        Assert.Equal("{\"input\":\"a\\nb\",\"normalized\":\"a\\nb\"}\n{\"input\":\"c\",\"normalized\":\"c\"}\n", r.StdOut);
        Assert.Equal("pathx: 第 2 条记录：路径为空\npathx: 第 4 条记录：路径为空\n", r.StdErr);
    }

    [Fact]
    public void NormalizeNulBatch_PreservesEmbeddedNewlineAndCtrlZ()
    {
        CliResult r = CliRunner.Run("中文\n名称/./😀\0控制\u001a/./项\0", "normalize", "-", "--read0", "-0", "--as", "unix");
        Assert.Equal(0, r.Exit); Assert.Equal("中文\n名称/😀\0控制\u001a/项\0", r.StdOut); Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void RelativeTask_ReportsCrossRootAndBaseFallback()
    {
        CliResult relative = CliRunner.Run(null,"relative","/项目/src","/项目/docs","--as","unix");
        Assert.Equal(0, relative.Exit); Assert.Equal("../docs\n", relative.StdOut);
        CliResult cross = CliRunner.Run(null,"relative",@"C:\a",@"D:\b","--as","windows");
        Assert.Equal(1, cross.Exit);
        CliResult fallback = CliRunner.Run(null,"relative",@"C:\项目\src",@"C:\其他\doc","--base",@"C:\项目","--as","windows");
        Assert.Equal(0, fallback.Exit); Assert.Equal("C:\\其他\\doc\n", fallback.StdOut);
    }
}
