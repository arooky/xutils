param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][string]$RunDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$run=[IO.Path]::GetFullPath($RunDirectory)
if(Test-Path -LiteralPath $run){throw '证据目录必须不存在'}
[void][IO.Directory]::CreateDirectory($run)
if(-not $IsWindows){throw '本脚本验证Windows私有控制台；Linux用产物SIGINT复验'}
$driver=Join-Path $run 'driver.ps1'
@'
param([string]$Exe,[string]$Root)
$ErrorActionPreference='Stop'
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class CancelConsole {
 [DllImport("kernel32.dll")] public static extern bool FreeConsole();
 [StructLayout(LayoutKind.Sequential)] public struct ConsoleOptions {
  public uint Mode;
  [MarshalAs(UnmanagedType.Bool)] public bool UseShowWindow;
  public ushort ShowWindow;
 }
 [DllImport("kernel32.dll")] public static extern int AllocConsoleWithOptions(ref ConsoleOptions options,out int result);
 [DllImport("kernel32.dll")] public static extern bool GenerateConsoleCtrlEvent(uint evt,uint group);
 public delegate bool Handler(uint evt);
 [DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(Handler routine,bool add);
 public static Handler Ignore = evt => true;
}
"@
[void][CancelConsole]::FreeConsole()
$options=[CancelConsole+ConsoleOptions]::new()
$options.Mode=2; $options.UseShowWindow=$true; $options.ShowWindow=0
$allocated=0
if([CancelConsole]::AllocConsoleWithOptions([ref]$options,[ref]$allocated) -ne 0 -or $allocated -ne 1){throw '隐藏私有控制台创建失败'}
if(-not [CancelConsole]::SetConsoleCtrlHandler($null,$false)){throw '清除继承的Ctrl+C忽略标志失败'}
if(-not [CancelConsole]::SetConsoleCtrlHandler([CancelConsole]::Ignore,$true)){throw '私有控制台处理器注册失败'}
try {
 $utf8=[Text.UTF8Encoding]::new($false,$true)
 $left=Join-Path $Root 'left.txt';$right=Join-Path $Root 'right.txt'
 [IO.File]::WriteAllText($left,((0..19999|ForEach-Object {"L$_"}) -join "`n"),$utf8)
 # 让公共行在右侧重复，确保触发需要取消的精确搜索。单个唯一公共行会在发信号前走完稀疏路径。
 [IO.File]::WriteAllText($right,(((0..19997|ForEach-Object {"R$_"}) + 'L19999' + 'L19999') -join "`n"),$utf8)
 foreach($mode in @('compute','stdin')) {
  $start=[Diagnostics.ProcessStartInfo]::new($Exe)
  $start.UseShellExecute=$false;$start.CreateNoWindow=$false
  $start.RedirectStandardInput=$true;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
  foreach($arg in @('--json',($mode -eq 'stdin' ? '-' : $left),$right)){[void]$start.ArgumentList.Add($arg)}
  $p=[Diagnostics.Process]::Start($start)
  try {
   $out=$p.StandardOutput.ReadToEndAsync();$err=$p.StandardError.ReadToEndAsync()
   Start-Sleep -Milliseconds 150
   $watch=[Diagnostics.Stopwatch]::StartNew()
   if(-not [CancelConsole]::GenerateConsoleCtrlEvent(0,0)){throw '取消信号发送失败'}
   $timeout=-not $p.WaitForExit(2000)
   if($timeout){$p.Kill($true);$p.WaitForExit()}
   $watch.Stop()
   $o=$out.GetAwaiter().GetResult();$e=$err.GetAwaiter().GetResult()
   [IO.File]::WriteAllText((Join-Path $Root "$mode.stdout"),$o,$utf8)
   [IO.File]::WriteAllText((Join-Path $Root "$mode.stderr"),$e,$utf8)
   @{mode=$mode;exit=$p.ExitCode;timeout=$timeout;responseMs=$watch.Elapsed.TotalMilliseconds;argv=@('--json',($mode -eq 'stdin' ? '-' : $left),$right)}|ConvertTo-Json|Set-Content (Join-Path $Root "$mode.json") -Encoding utf8
  } finally {$p.Dispose()}
 }
} finally {[void][CancelConsole]::FreeConsole()}
'@ | Set-Content $driver -Encoding utf8
$start=[Diagnostics.ProcessStartInfo]::new((Get-Command pwsh -CommandType Application|Select-Object -First 1).Source)
$start.UseShellExecute=$false;$start.CreateNoWindow=$true
$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
foreach($arg in @('-NoProfile','-NonInteractive','-File',$driver,[IO.Path]::GetFullPath($Executable),$run)){[void]$start.ArgumentList.Add($arg)}
$p=[Diagnostics.Process]::Start($start)
try {
 $out=$p.StandardOutput.ReadToEndAsync();$err=$p.StandardError.ReadToEndAsync()
 if(-not $p.WaitForExit(30000)){$p.Kill($true);throw '取消驱动超时'}
 $out.GetAwaiter().GetResult()|Set-Content (Join-Path $run 'driver.stdout') -Encoding utf8
 $err.GetAwaiter().GetResult()|Set-Content (Join-Path $run 'driver.stderr') -Encoding utf8
 if($p.ExitCode -ne 0){throw '取消驱动失败'}
} finally {$p.Dispose()}
$results=@()
foreach($mode in @('compute','stdin')) {
 $row=Get-Content (Join-Path $run "$mode.json") -Raw|ConvertFrom-Json
 $j=Get-Content (Join-Path $run "$mode.stdout") -Raw|ConvertFrom-Json
 if($row.timeout -or $row.exit -ne 1 -or $row.responseMs -ge 2000 -or $j.ok -or $null -ne $j.result -or $j.error.code -ne 'cancelled' -or (Get-Item (Join-Path $run "$mode.stderr")).Length -ne 0){throw "取消验收失败：$mode"}
 $results+=$row
}
@{executable=$Executable;sha256=(Get-FileHash $Executable -Algorithm SHA256).Hash;cases=$results;passed=$true}|ConvertTo-Json -Depth 8|Set-Content (Join-Path $run 'summary.json') -Encoding utf8
$results|Format-Table
