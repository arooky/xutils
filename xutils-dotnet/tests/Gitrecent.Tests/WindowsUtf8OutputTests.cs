using System.Diagnostics;
using System.Text.Json;

namespace Gitrecent.Tests;

public partial class CliTests
{
    [WindowsConsoleFact]
    public async Task Process_PrivateCp936_PreservesUnicodeAndDoesNotChangeCodePage()
    {
        string temporary = Directory.CreateTempSubdirectory("gitrecent-cp936-").FullName;
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "scripts", "tests", "gitrecent-utf8.Tests.ps1")))
            repo = repo.Parent;
        Assert.NotNull(repo);
        string evidence = Path.Combine(temporary, "cp936");
        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = repo.FullName,
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(repo.FullName, "scripts", "tests", "gitrecent-utf8.Tests.ps1"),
            "-Executable", Path.Combine(repo.FullName, "xutils-dotnet", "src", "Gitrecent", "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net10.0", "gitrecent.exe"), "-RunDirectory", evidence })
            start.ArgumentList.Add(arg);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动私有控制台测试");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
        using JsonDocument summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "summary.json")));
        Assert.Equal(5, summary.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(5, summary.RootElement.GetProperty("passed").GetInt32());
        // Git对象在Windows上带只读属性；只清理本测试创建且未含重解析点的普通文件。
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string file in Directory.EnumerateFiles(temporary, "*", options))
            File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        Directory.Delete(temporary, recursive: true);
    }
}

internal sealed class WindowsConsoleFactAttribute : FactAttribute
{
    public WindowsConsoleFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "仅 Windows 私有控制台代码页回归";
    }
}
