param([Parameter(Mandatory)][string]$Executable,[string]$BaselineExecutable,[Parameter(Mandatory)][string]$RunDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$run=[IO.Path]::GetFullPath($RunDirectory)
if(Test-Path -LiteralPath $run){throw '证据目录必须不存在'}
[void][IO.Directory]::CreateDirectory($run)
$utf8=[Text.UTF8Encoding]::new($false,$true)
if($IsWindows){
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class LogxPeak {
 [StructLayout(LayoutKind.Sequential)] struct Counters {
  public uint cb,faults; public UIntPtr peak,working,peakPaged,paged,peakNonpaged,nonpaged,pagefile,peakPagefile;
 }
 [DllImport("psapi.dll",SetLastError=true)] static extern bool GetProcessMemoryInfo(IntPtr process,out Counters counters,uint size);
 public static long Read(IntPtr handle) { Counters c; if(!GetProcessMemoryInfo(handle,out c,(uint)Marshal.SizeOf<Counters>()))throw new System.ComponentModel.Win32Exception();return (long)c.peak.ToUInt64(); }
}
"@
}
$line='INFO '+('x'*122)+"`n"
$block=$utf8.GetBytes($line*8192)
foreach($size in @(16,64)) {
 $file=[IO.File]::Create((Join-Path $run "input-$size.log"))
 try {for($i=0;$i -lt $size;$i++){$file.Write($block)}}finally{$file.Dispose()}
}
$cases=@(
 @{name='no-match-16';argv=@('--json','--contains','__missing__',(Join-Path $run 'input-16.log'));count=131072;baseline=$true},
 @{name='no-match-64';argv=@('--json','--contains','__missing__',(Join-Path $run 'input-64.log'));count=524288;baseline=$false},
 @{name='all-selected-16';argv=@('-q',(Join-Path $run 'input-16.log'));baseline=$true}
)
$rows=[Collections.Generic.List[object]]::new()
foreach($case in $cases) {
 $baselineHash=$null
 foreach($variant in @('baseline','fixed')) {
  if($variant -eq 'baseline' -and (-not $BaselineExecutable -or -not $case.baseline)){continue}
  $exe=$variant -eq 'fixed' ? $Executable : $BaselineExecutable
  $prefix=Join-Path $run ($variant+'-'+$case.name)
  $start=[Diagnostics.ProcessStartInfo]::new([IO.Path]::GetFullPath($exe))
  $start.UseShellExecute=$false;$start.CreateNoWindow=$true
  $start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
  foreach($arg in $case.argv){[void]$start.ArgumentList.Add($arg)}
  $watch=[Diagnostics.Stopwatch]::StartNew();$process=[Diagnostics.Process]::Start($start)
  $handle=$IsWindows ? $process.Handle : [IntPtr]::Zero
  $out=[IO.File]::Create("$prefix.stdout");$err=[IO.File]::Create("$prefix.stderr")
  try {
   $outTask=$process.StandardOutput.BaseStream.CopyToAsync($out);$errTask=$process.StandardError.BaseStream.CopyToAsync($err)
   $peak=0L
   while(-not $process.WaitForExit(5)){
    $process.Refresh();$peak=[Math]::Max($peak,$process.PeakWorkingSet64)
    if($watch.Elapsed.TotalSeconds -gt 90){$process.Kill($true);throw '资源样本超时'}
   }
   [Threading.Tasks.Task]::WaitAll(@($outTask,$errTask));$watch.Stop()
   $process.Refresh();$peak=[Math]::Max($peak,$process.PeakWorkingSet64)
   if($IsWindows){$peak=[Math]::Max($peak,[LogxPeak]::Read($handle))}
   $exit=$process.ExitCode
  }finally{$out.Dispose();$err.Dispose();$process.Dispose()}
  if($exit -ne 0 -or (Get-Item "$prefix.stderr").Length -ne 0 -or $peak -le 0){throw '样本退出码、错误流或峰值无效'}
  if($case.name.StartsWith('no-match')){
   $j=Get-Content "$prefix.stdout" -Raw|ConvertFrom-Json
   if(-not $j.ok -or $j.result.scanned -ne $case.count -or $j.result.matched -ne 0 -or @($j.result.events).Count -ne 0){throw '无命中计数错误'}
  }else{
   $hash=(Get-FileHash "$prefix.stdout" -Algorithm SHA256).Hash
   if($variant -eq 'baseline'){$baselineHash=$hash}
   if($baselineHash -and $hash -ne $baselineHash){throw '前后人读结果不一致'}
  }
  if($variant -eq 'fixed' -and $peak -gt 64MB){throw "修复产物峰值超过64MiB样本预算：$peak"}
  $rows.Add([pscustomobject]@{variant=$variant;case=$case.name;argv=$case.argv;executable=$exe;sha256=(Get-FileHash $exe -Algorithm SHA256).Hash;peakWorkingSetBytes=$peak;elapsedMs=$watch.Elapsed.TotalMilliseconds;exit=$exit;stdoutBytes=(Get-Item "$prefix.stdout").Length;passed=$true})
 }
}
$rows|ConvertTo-Json -Depth 8|Set-Content (Join-Path $run 'summary.json') -Encoding utf8
$rows|Format-Table variant,case,peakWorkingSetBytes,elapsedMs,stdoutBytes
