param([Parameter(Mandatory)][string]$Executable, [string]$BaselineExecutable,
      [Parameter(Mandatory)][string]$RunDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$run=[IO.Path]::GetFullPath($RunDirectory)
if(Test-Path -LiteralPath $run){throw '证据目录必须不存在'}
[void][IO.Directory]::CreateDirectory($run)
$utf8=[Text.UTF8Encoding]::new($false,$true)
if($IsWindows) {
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ResourcePeak {
 [StructLayout(LayoutKind.Sequential)] struct Counters {
  public uint cb, faults;
  public UIntPtr peak, working, peakPaged, paged, peakNonpaged, nonpaged, pagefile, peakPagefile;
 }
 [DllImport("psapi.dll", SetLastError=true)] static extern bool GetProcessMemoryInfo(IntPtr process, out Counters counters, uint size);
 public static long Read(IntPtr process) {
  Counters counters;
  if(!GetProcessMemoryInfo(process, out counters, (uint)Marshal.SizeOf<Counters>())) throw new System.ComponentModel.Win32Exception();
  return (long)counters.peak.ToUInt64();
 }
}
"@
}
$rows=[Collections.Generic.List[object]]::new()
foreach($count in @(2000,4000,8000)) {
    foreach($kind in @('same','small','high','shared','repeated')) {
        if($count -gt 2000 -and $kind -notin @('high','shared')){continue}
        if($count -eq 8000 -and $kind -eq 'shared'){continue}
        $left=Join-Path $run "left-$count.txt"
        $right=Join-Path $run "right-$kind-$count.txt"
        $a=0..($count-1)|ForEach-Object {"L$_"}
        $b=@($a)
        if($kind -eq 'small'){$b[[int]($count/2)]='CHANGED'}
        if($kind -eq 'high'){$b=0..($count-1)|ForEach-Object {"R$_"}}
        if($kind -in @('shared','repeated')) {
            $b=0..($count-1)|ForEach-Object {"R$_"}
            $b[[int]($count/2)]=$a[[int]($count/2)]
            if($kind -eq 'repeated') {
                $a[[int]($count/3)]='COMMON'; $a[[int](2*$count/3)]='COMMON'
                $b[[int]($count/3)]='COMMON'; $b[[int](2*$count/3)]='COMMON'
            }
        }
        [IO.File]::WriteAllText($left,($a -join "`n"),$utf8)
        [IO.File]::WriteAllText($right,($b -join "`n"),$utf8)
        $expectedResult=$null
        foreach($variant in @('baseline','fixed')) {
            if($variant -eq 'baseline' -and (-not $BaselineExecutable -or $count -gt 2000)){continue}
            $exe=($variant -eq 'fixed' ? $Executable : $BaselineExecutable)
            $start=[Diagnostics.ProcessStartInfo]::new([IO.Path]::GetFullPath($exe))
            $start.UseShellExecute=$false; $start.CreateNoWindow=$true
            $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
            foreach($arg in @('--json',$left,$right)){[void]$start.ArgumentList.Add($arg)}
            $watch=[Diagnostics.Stopwatch]::StartNew()
            $process=[Diagnostics.Process]::Start($start)
            $handle=$IsWindows ? $process.Handle : [IntPtr]::Zero
            $outTask=$process.StandardOutput.ReadToEndAsync(); $errTask=$process.StandardError.ReadToEndAsync()
            $peak=0L
            while(-not $process.WaitForExit(5)) {
                $process.Refresh(); $peak=[Math]::Max($peak,$process.PeakWorkingSet64)
                if($watch.Elapsed.TotalSeconds -gt 60){$process.Kill($true);throw "资源样本超时：$variant/$count/$kind"}
            }
            $watch.Stop(); $process.Refresh(); $peak=[Math]::Max($peak,$process.PeakWorkingSet64)
            if($IsWindows){$peak=[Math]::Max($peak,[ResourcePeak]::Read($handle))}
            if($peak -le 0){throw '未取得有效峰值内存，不能把0当作实测'}
            $out=$outTask.GetAwaiter().GetResult(); $err=$errTask.GetAwaiter().GetResult()
            $prefix=Join-Path $run "$variant-$kind-$count"
            [IO.File]::WriteAllText("$prefix.stdout",$out,$utf8);[IO.File]::WriteAllText("$prefix.stderr",$err,$utf8)
            $json=$out|ConvertFrom-Json
            if($process.ExitCode -ne ($kind -eq 'same' ? 0 : 1) -or $err -ne '' -or $json.result.identical -ne ($kind -eq 'same')) {throw '样本输出/退出码错误'}
            $result=$json.result|ConvertTo-Json -Depth 12 -Compress
            if($variant -eq 'baseline'){$expectedResult=$result}
            if($expectedResult -and $expectedResult -cne $result){throw '前后摘要不一致'}
            if($variant -eq 'fixed' -and $peak -gt 64MB){throw "修复版峰值超过64MiB样本预算：$peak"}
            $rows.Add([ordered]@{variant=$variant;countPerSide=$count;kind=$kind;executable=$exe;sha256=(Get-FileHash $exe -Algorithm SHA256).Hash;inputBytes=((Get-Item $left).Length+(Get-Item $right).Length);exit=$process.ExitCode;peakWorkingSetBytes=$peak;elapsedMs=$watch.Elapsed.TotalMilliseconds;passed=$true})
            $process.Dispose()
        }
    }
}
$rows|ConvertTo-Json -Depth 8|Set-Content (Join-Path $run 'summary.json') -Encoding utf8
$rows|ForEach-Object {[pscustomobject]$_}|Format-Table variant,countPerSide,kind,peakWorkingSetBytes,elapsedMs
