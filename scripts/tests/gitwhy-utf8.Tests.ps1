param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$RunDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw '此门禁仅用于 Windows 私有控制台' }
$exe = [IO.Path]::GetFullPath($Executable)
$run = [IO.Path]::GetFullPath($RunDirectory)
if (-not [IO.File]::Exists($exe) -or (Test-Path -LiteralPath $run)) { throw '必须指定实际产物及不存在的证据目录' }
[void][IO.Directory]::CreateDirectory($run)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$path = Join-Path $run ('中文-' + [char]::ConvertFromUtf32(0x1F680))
[void][IO.Directory]::CreateDirectory($path)
$empty = Join-Path $run 'empty'
[void][IO.Directory]::CreateDirectory($empty)
$filePath = Join-Path $path '中文.md'
$config = Join-Path $run 'gitconfig'
[IO.File]::WriteAllText($config, '')
foreach ($item in @(Get-ChildItem Env: | Where-Object Name -Like 'GIT_*')) { Remove-Item -LiteralPath ('Env:'+$item.Name) }
$env:GIT_CONFIG_GLOBAL=$config; $env:GIT_CONFIG_SYSTEM=$config; $env:GIT_CONFIG_NOSYSTEM='1'
$env:HOME=$empty; $env:XDG_CONFIG_HOME=$empty
& git -C $path init -b master "--template=$empty" *> (Join-Path $run 'git-init.log')
if ($LASTEXITCODE -ne 0) { throw '隔离仓库初始化失败' }
[IO.File]::WriteAllText((Join-Path $path '中文.md'), "内容`n", $utf8)
& git -C $path add -- '中文.md'
if ($LASTEXITCODE -ne 0) { throw '隔离仓库暂存失败' }
& git -C $path -c "core.hooksPath=$empty" -c user.name=中文作者 -c user.email=test@example.invalid -c commit.gpgsign=false commit -m '中文主题' *> (Join-Path $run 'git-commit.log')
if ($LASTEXITCODE -ne 0) { throw '隔离仓库提交失败' }
$driver = Join-Path $run 'private-console.ps1'
@'
param([string]$Exe, [string]$Path, [string]$Root)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class PrivateConsole {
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
"@
[void][PrivateConsole]::FreeConsole()
$options = [PrivateConsole+ConsoleOptions]::new()
$options.Mode = 2; $options.UseShowWindow = $true; $options.ShowWindow = 0
$allocated = 0
if ([PrivateConsole]::AllocConsoleWithOptions([ref]$options, [ref]$allocated) -ne 0 -or $allocated -ne 1) { throw '隐藏私有控制台创建失败' }
try {
    if (-not [PrivateConsole]::SetConsoleCP(936) -or -not [PrivateConsole]::SetConsoleOutputCP(936)) { throw '私有代码页设置失败' }
    $cases = @(
        @{name='json'; argv=@('--json',(Join-Path $Path '中文.md')); exit=0; needle='中文主题'},
        @{name='verbose'; argv=@('-v','--no-color',(Join-Path $Path '中文.md')); exit=0; needle='中文主题'},
        @{name='missing'; argv=@('--no-color',(Join-Path $Path '缺失.md')); exit=4; needle=(Join-Path $Path '缺失.md').Replace('\','\\')},
        @{name='invalid-json'; argv=@('--json',(Join-Path $Path '缺失.md')); exit=4; needle=(Join-Path $Path '缺失.md')},
        @{name='help'; argv=@('--help'); exit=0; needle='示例'}
    )
    foreach ($case in $cases) {
        $start = [Diagnostics.ProcessStartInfo]::new($Exe)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $false
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.Environment['NO_COLOR'] = '1'
        foreach ($arg in $case.argv) { [void]$start.ArgumentList.Add($arg) }
        $process = [Diagnostics.Process]::Start($start)
        $out = [IO.MemoryStream]::new(); $err = [IO.MemoryStream]::new()
        try {
            $outTask = $process.StandardOutput.BaseStream.CopyToAsync($out)
            $errTask = $process.StandardError.BaseStream.CopyToAsync($err)
            if ($case.name -eq 'stdin') { $process.StandardInput.BaseStream.Write([IO.File]::ReadAllBytes($Path)) }
            $process.StandardInput.Close()
            $timedOut = -not $process.WaitForExit(10000)
            if ($timedOut) { $process.Kill($true); $process.WaitForExit() }
            $actual = $process.ExitCode
            [Threading.Tasks.Task]::WaitAll(@($outTask,$errTask))
            [IO.File]::WriteAllBytes((Join-Path $Root ($case.name+'.stdout')), $out.ToArray())
            [IO.File]::WriteAllBytes((Join-Path $Root ($case.name+'.stderr')), $err.ToArray())
            @{name=$case.name;argv=$case.argv;exitCode=$actual;expectedExit=$case.exit;needle=$case.needle;timedOut=$timedOut;inputCP=[PrivateConsole]::GetConsoleCP();outputCP=[PrivateConsole]::GetConsoleOutputCP()} |
                ConvertTo-Json -Depth 8 | Set-Content (Join-Path $Root ($case.name+'.json')) -Encoding utf8
        }
        finally { $process.Dispose(); $out.Dispose(); $err.Dispose() }
    }
}
finally { [void][PrivateConsole]::FreeConsole() }
'@ | Set-Content -LiteralPath $driver -Encoding utf8
$pwsh = (Get-Command pwsh -CommandType Application | Select-Object -First 1).Source
$start = [Diagnostics.ProcessStartInfo]::new($pwsh)
$start.UseShellExecute = $false; $start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
foreach ($arg in @('-NoProfile','-NonInteractive','-File',$driver,$exe,$path,$run)) { [void]$start.ArgumentList.Add($arg) }
$process = [Diagnostics.Process]::Start($start)
try {
    $outTask = $process.StandardOutput.ReadToEndAsync(); $errTask = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit(90000)) { $process.Kill($true); throw '私有控制台驱动超时' }
    [IO.File]::WriteAllText((Join-Path $run 'driver.stdout'),$outTask.GetAwaiter().GetResult(),$utf8)
    [IO.File]::WriteAllText((Join-Path $run 'driver.stderr'),$errTask.GetAwaiter().GetResult(),$utf8)
    if ($process.ExitCode -ne 0) { throw '私有控制台驱动失败，查看原始双流' }
}
finally { $process.Dispose() }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$sha = & git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw '无法读取SHA' }
$results = [Collections.Generic.List[object]]::new()
foreach ($name in @('json','verbose','missing','invalid-json','help')) {
    $row = Get-Content (Join-Path $run ($name+'.json')) -Raw | ConvertFrom-Json -AsHashtable
    $row.sha=[string]$sha; $row.executable=$exe; $row.executableSha256=(Get-FileHash $exe -Algorithm SHA256).Hash
    $row.platform='win-x64'; $row.shell="pwsh $($PSVersionTable.PSVersion)"; $row.cwd=[string](Get-Location)
    $row.passed=$false
    try {
        if ($row.timedOut -or $row.exitCode -ne $row.expectedExit -or $row.inputCP -ne 936 -or $row.outputCP -ne 936) { throw '退出码、超时或代码页不符' }
        $texts = @()
        foreach ($stream in @('stdout','stderr')) {
            $file = Join-Path $run ($name+'.'+$stream)
            $row[$stream+'Sha256']=(Get-FileHash $file -Algorithm SHA256).Hash
            $bytes = [IO.File]::ReadAllBytes($file)
            if ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) { throw '输出不能含BOM' }
            $texts += $utf8.GetString($bytes)
        }
        if ($name -in @('json','invalid-json')) {
            if ($texts[1] -ne '') { throw 'JSON stderr非空' }
            $j = $texts[0] | ConvertFrom-Json -AsHashtable
            if ($j.tool -ne 'gitwhy' -or $j.command -ne 'gitwhy') { throw 'JSON身份错误' }
            if ($name -eq 'invalid-json') {
                if ($j.ok -or $null -ne $j.result -or $j.error.code -ne 'no_history' -or -not $j.error.message.Contains($row.needle)) { throw '错误JSON内容损坏' }
            }
            else {
                if ([IO.Path]::GetFullPath($j.result.repo) -cne [IO.Path]::GetFullPath($path)) { throw 'Unicode仓库路径损坏' }
                if (-not $j.ok -or $null -ne $j.error -or $j.result.path -cne $filePath -or $j.result.author_name -cne '中文作者' -or $j.result.subject -cne '中文主题') { throw 'Unicode结果损坏' }
            }
        }
        else {
            if (-not ($texts -join '').Contains($row.needle)) { throw 'Unicode输出损坏' }
            if ($name -eq 'missing') { if ($texts[0] -ne '' -or $texts[1] -eq '') { throw '错误流分离失败' } }
            elseif ($texts[1] -ne '') { throw '成功stderr非空' }
        }
        $row.passed=$true
    }
    catch { $row.failure=$_.Exception.Message }
    $results.Add($row)
}
$passed = @($results | Where-Object passed).Count
@{sha=[string]$sha;binary=$exe;platform='win-x64';passed=$passed;total=$results.Count;cases=$results.ToArray()} | ConvertTo-Json -Depth 12 | Set-Content (Join-Path $run 'summary.json') -Encoding utf8
if ($passed -ne $results.Count) { throw "CP936 UTF8门禁失败：$passed/$($results.Count)，原始双流已保留" }
Write-Output "CP936私有控制台五项通过，代码页未改变，SHA=$sha"
