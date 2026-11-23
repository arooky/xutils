using System.Diagnostics;
using System.Text.Json;

namespace Diffline.Tests;

public partial class CliTests
{
    [WindowsConsoleFact]
    public async Task Process_PrivateCp936_PreservesUnicodeAndDoesNotChangeCodePage()
    {
        using var temp = new TempDir();
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "scripts", "tests", "diffline-utf8.Tests.ps1")))
            repo = repo.Parent;
        Assert.NotNull(repo);
        string evidence = Path.Combine(temp.Root, "cp936");
        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = repo.FullName,
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(repo.FullName, "scripts", "tests", "diffline-utf8.Tests.ps1"),
            "-Executable", DifflineExe(), "-RunDirectory", evidence })
            start.ArgumentList.Add(arg);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动私有控制台测试");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
        using JsonDocument summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "summary.json")));
        Assert.Equal(6, summary.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(6, summary.RootElement.GetProperty("passed").GetInt32());
    }
}

internal sealed class WindowsConsoleFactAttribute : FactAttribute
{
    public WindowsConsoleFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "仅 Windows 私有控制台代码页回归";
    }
}
