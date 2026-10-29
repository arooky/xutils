using System.CommandLine;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Linex;

namespace Linex.Tests;

/// <summary>man 模板含 USAGE、真实选项、退出码和可运行示例。</summary>
public class ManGuardTests
{
    private static readonly string Plain = ManPage.Text.Replace(@"\-", "-", StringComparison.Ordinal);
    private static readonly Regex GuardedAlias = new("^-{1,2}[A-Za-z0-9][A-Za-z0-9-]*$", RegexOptions.Compiled);

    [Fact]
    public void Page_ContainsUsageOptionsExitCodesAndExamples()
    {
        Assert.Contains(".SH USAGE", ManPage.Text, StringComparison.Ordinal);
        Assert.Contains(".SH OPTIONS", ManPage.Text, StringComparison.Ordinal);
        Assert.Contains(".SH EXIT STATUS", ManPage.Text, StringComparison.Ordinal);
        Assert.Contains(".SH EXAMPLES", ManPage.Text, StringComparison.Ordinal);
        Assert.Contains($"\"linex {JsonOut.ToolVersion}\"", ManPage.Text.Split('\n')[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\r", ManPage.Text);

        System.CommandLine.RootCommand root = RootCommand.Build(out _);
        foreach (Option option in root.Options)
        {
            foreach (string alias in option.Aliases.Prepend(option.Name))
            {
                if (!GuardedAlias.IsMatch(alias))
                {
                    continue;
                }

                Assert.True(Plain.Contains(alias, StringComparison.Ordinal), $"man 缺少 {alias}");
            }
        }

        foreach (string code in new[] { "0", "1", "2", "3", "4", "5", "124" })
        {
            Assert.Contains($".B {code}\n", ManPage.Text, StringComparison.Ordinal);
        }

        Assert.Contains(@".B 10\-63", ManPage.Text, StringComparison.Ordinal);
        Assert.Contains("linex samples/fixtures/tree/src/main.cpp", Plain, StringComparison.Ordinal);
        Assert.Contains("linex completion bash", Plain, StringComparison.Ordinal);
        Assert.Contains("linex man", Plain, StringComparison.Ordinal);
        Assert.Contains("linex --histogram samples/fixtures/tree/src/main.cpp", Plain, StringComparison.Ordinal);
        Assert.Contains("linex --text-metrics samples/fixtures/tree/src/main.cpp", Plain, StringComparison.Ordinal);
        Assert.Contains("linex -q --text-metrics samples/fixtures/tree/src/main.cpp", Plain, StringComparison.Ordinal);
        Assert.Contains("metrics_overflow", ManPage.Text, StringComparison.Ordinal);
    }

    [ToolFact("groff", "nroff", "mandoc")]
    public void Roff_LintsWhenALocalToolExists()
    {
        string tool = ToolLocator.Find("groff") ?? ToolLocator.Find("nroff") ?? ToolLocator.Find("mandoc")
            ?? throw new InvalidOperationException("roff 工具在发现阶段存在，运行时消失");

        string path = Path.Combine(Path.GetTempPath(), $"linex-{Guid.NewGuid():N}.1");
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(ManPage.Text));
        try
        {
            string file = Path.GetFileName(tool);
            var start = new ProcessStartInfo(tool)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (file.Contains("mandoc", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add("-Tlint");
                start.ArgumentList.Add(path);
            }
            else if (file.Contains("groff", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add("-man");
                start.ArgumentList.Add("-z");
                start.ArgumentList.Add("-ww");
                start.ArgumentList.Add(path);
            }
            else
            {
                start.ArgumentList.Add("-man");
                start.ArgumentList.Add(path);
            }

            using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 roff 工具");
            // groff -ww 会把每个非 ASCII 字节写成警告。先只读一路会把管道写满，roff 停住，测试也停住。
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            bool exited = process.WaitForExit(20_000);
            if (!exited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }

            string stdout = stdoutTask.GetAwaiter().GetResult();
            string stderr = stderrTask.GetAwaiter().GetResult();
            Assert.True(exited, $"{file} 在 20 秒内没有结束");
            Assert.True(process.ExitCode == 0, $"{file} 退出 {process.ExitCode}\n{stdout}\n{stderr}");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
