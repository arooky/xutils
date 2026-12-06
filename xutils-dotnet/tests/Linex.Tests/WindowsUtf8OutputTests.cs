using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Linex.Tests;

public partial class CliTests
{
    [WindowsConsoleFact]
    public async Task Process_PrivateCp936_PreservesUnicodeAndDoesNotChangeCodePage()
    {
        using var temp = new TempDir();
        string path = temp.Write("中文-\U0001F680.txt", "你\n");
        string script = temp.Write("driver.ps1", """
            param([string]$Exe, [string]$Path, [string]$Root)
            $ErrorActionPreference = 'Stop'
            Add-Type -TypeDefinition @'
            using System;
            using System.Runtime.InteropServices;
            public static class TestConsole {
                [DllImport("kernel32.dll")] public static extern bool FreeConsole();
                [StructLayout(LayoutKind.Sequential)] public struct ConsoleOptions {
                    public uint Mode;
                    [MarshalAs(UnmanagedType.Bool)] public bool UseShowWindow;
                    public ushort ShowWindow;
                }
                [DllImport("kernel32.dll")] public static extern int AllocConsoleWithOptions(ref ConsoleOptions options, out int result);
                [DllImport("kernel32.dll")] public static extern bool SetConsoleCP(uint page);
                [DllImport("kernel32.dll")] public static extern bool SetConsoleOutputCP(uint page);
                [DllImport("kernel32.dll")] public static extern uint GetConsoleCP();
                [DllImport("kernel32.dll")] public static extern uint GetConsoleOutputCP();
            }
            '@
            [void][TestConsole]::FreeConsole()
            $options = [TestConsole+ConsoleOptions]::new()
            $options.Mode = 2; $options.UseShowWindow = $true; $options.ShowWindow = 0
            $allocated = 0
            if ([TestConsole]::AllocConsoleWithOptions([ref]$options, [ref]$allocated) -ne 0 -or $allocated -ne 1) { throw '隐藏私有控制台创建失败' }
            try {
                if (-not [TestConsole]::SetConsoleCP(936) -or -not [TestConsole]::SetConsoleOutputCP(936)) { throw '私有代码页设置失败' }
                $cases = @(
                    @{ name='json'; argv=@('--json', '--text-metrics', $Path); exit=0; needle=$Path },
                    @{ name='verbose'; argv=@('-v', '--no-color', $Path); exit=0; needle=$Path },
                    @{ name='missing'; argv=@('--no-color', ($Path + '.missing')); exit=4; needle=$Path + '.missing' },
                    @{ name='artifact-error'; argv=@('--json', 'man'); exit=2; needle='不接受' },
                    @{ name='help'; argv=@('--help'); exit=0; needle='示例' },
                    @{ name='man'; argv=@('man'); exit=0; needle='统计' }
                )
                foreach ($case in $cases) {
                    $start = [Diagnostics.ProcessStartInfo]::new($Exe)
                    $start.UseShellExecute = $false
                    $start.CreateNoWindow = $false
                    $start.RedirectStandardInput = $true
                    $start.RedirectStandardOutput = $true
                    $start.RedirectStandardError = $true
                    foreach ($arg in $case.argv) { [void]$start.ArgumentList.Add($arg) }
                    $process = [Diagnostics.Process]::Start($start)
                    $out = [IO.MemoryStream]::new(); $err = [IO.MemoryStream]::new()
                    try {
                        $outTask = $process.StandardOutput.BaseStream.CopyToAsync($out)
                        $errTask = $process.StandardError.BaseStream.CopyToAsync($err)
                        $process.StandardInput.Close()
                        if (-not $process.WaitForExit(10000)) { $process.Kill($true); throw 'linex 超时' }
                        $exitCode = $process.ExitCode
                        [Threading.Tasks.Task]::WaitAll(@($outTask,$errTask))
                        [IO.File]::WriteAllBytes((Join-Path $Root ($case.name + '.stdout')), $out.ToArray())
                        [IO.File]::WriteAllBytes((Join-Path $Root ($case.name + '.stderr')), $err.ToArray())
                        @{ exitCode=$exitCode; expectedExit=$case.exit; needle=$case.needle; inputCP=[TestConsole]::GetConsoleCP(); outputCP=[TestConsole]::GetConsoleOutputCP() } |
                            ConvertTo-Json | Set-Content (Join-Path $Root ($case.name + '.json')) -Encoding utf8
                    }
                    finally { $process.Dispose(); $out.Dispose(); $err.Dispose() }
                }
            }
            finally { [void][TestConsole]::FreeConsole() }
            """);
        var start = new ProcessStartInfo(ToolLocator.Find("pwsh")!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-File", script, LinexExe(), path, temp.Root })
            start.ArgumentList.Add(arg);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动私有控制台测试");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
        var utf8 = new UTF8Encoding(false, true);
        foreach (string name in new[] { "json", "verbose", "missing", "artifact-error", "help", "man" })
        {
            using JsonDocument record = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Root, name + ".json")));
            JsonElement row = record.RootElement;
            Assert.Equal(row.GetProperty("expectedExit").GetInt32(), row.GetProperty("exitCode").GetInt32());
            Assert.Equal(936, row.GetProperty("inputCP").GetInt32());
            Assert.Equal(936, row.GetProperty("outputCP").GetInt32());
            byte[] output = File.ReadAllBytes(Path.Combine(temp.Root, name + ".stdout"));
            byte[] error = File.ReadAllBytes(Path.Combine(temp.Root, name + ".stderr"));
            Assert.False(output.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
            Assert.False(error.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
            string text = utf8.GetString(output) + utf8.GetString(error);
            if (name == "json")
            {
                using JsonDocument json = JsonDocument.Parse(text);
                JsonElement result = json.RootElement.GetProperty("result");
                Assert.Equal(path, result.GetProperty("items")[0].GetProperty("path").GetString());
                Assert.Equal(4, result.GetProperty("metrics").GetProperty("bytes").GetInt64());
                Assert.Equal(2, result.GetProperty("metrics").GetProperty("scalars").GetInt64());
                Assert.Equal(1, result.GetProperty("metrics").GetProperty("words").GetInt64());
            }
            else Assert.Contains(row.GetProperty("needle").GetString()!, text);
        }
    }
}

internal sealed class WindowsConsoleFactAttribute : FactAttribute
{
    public WindowsConsoleFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "仅 Windows 私有控制台代码页回归";
        else if (ToolLocator.Find("pwsh") is null) Skip = "未找到 pwsh，私有控制台回归未加载";
    }
}
