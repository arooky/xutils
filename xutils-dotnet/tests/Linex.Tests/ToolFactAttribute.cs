using System.Diagnostics;

namespace Linex.Tests;

/// <summary>
/// 发现阶段探测本机工具。缺失时设置 <see cref="FactAttribute.Skip"/>，
/// xUnit 2 把用例报成跳过，而不是失败或静默通过。
/// </summary>
internal sealed class ToolFactAttribute : FactAttribute
{
    public ToolFactAttribute(params string[] tools)
    {
        if (tools.All(tool => ToolLocator.Find(tool) is null))
        {
            Skip = "未找到 " + string.Join("、", tools) + "，对应用例未在本机加载";
        }
    }
}

internal static class ToolLocator
{
    internal static string? Find(string name)
    {
        List<string> hits = All(name);
        if (OperatingSystem.IsWindows() && name.Equals("bash", StringComparison.OrdinalIgnoreCase))
        {
            string? git = hits.FirstOrDefault(path => path.Contains($"{Path.DirectorySeparatorChar}Git{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));
            if (git is not null)
            {
                return git;
            }

            string? real = hits.FirstOrDefault(path => !path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase));
            if (real is not null)
            {
                return real;
            }
        }

        return hits.FirstOrDefault();
    }

    private static List<string> All(string name)
    {
        string locator = OperatingSystem.IsWindows() ? "where.exe" : "which";
        var start = new ProcessStartInfo(locator, name)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process? process = Process.Start(start);
        if (process is null)
        {
            return [];
        }

        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(5_000);
        if (process.ExitCode != 0)
        {
            return [];
        }

        return output
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
    }
}
