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
    foreach($kind in @('same','small','high','shared','repeated','crossing','moved')) {
        if($count -gt 2000 -and $kind -notin @('high','shared','repeated','crossing','moved')){continue}
        if($count -eq 8000 -and $kind -ne 'high'){continue}
        $left=Join-Path $run "left-$kind-$count.txt"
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
        if($kind -eq 'crossing') {
            $b=0..($count-1)|ForEach-Object {"R$_"}
            $first=[int]($count/4); $last=$count-$first
            $b[$first]=$a[$last]; $b[$last]=$a[$first]
        }
        if($kind -eq 'moved') {
            $half=[int]($count/2)
            $b=$a[$half..($count-1)] + $a[0..($half-1)]
        }
        [IO.File]::WriteAllText($left,($a -join "`n"),$utf8)
        [IO.File]::WriteAllText($right,($b -join "`n"),$utf8)
        $expectedResult=$null
        foreach($variant in @('baseline','fixed')) {
            if($variant -eq 'baseline' -and (-not $BaselineExecutable -or $count -gt 4000)){continue}
            $exe=($variant -eq 'fixed' ? $Executable : $BaselineExecutable)
            $peakFile=Join-Path $run "$variant-$kind-$count.peak-kib"
            $start=[Diagnostics.ProcessStartInfo]::new(($IsWindows ? [IO.Path]::GetFullPath($exe) : '/usr/bin/time'))
            $start.UseShellExecute=$false; $start.CreateNoWindow=$true
            $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
            if(-not $IsWindows) {
                # GNU time 对直接子进程保留 wait4 的最大RSS；短命进程退出后 /proc 不再可轮询。
                foreach($arg in @('-q','-f','%M','-o',$peakFile,'--',[IO.Path]::GetFullPath($exe))){[void]$start.ArgumentList.Add($arg)}
            }
            foreach($arg in @('--json',$left,$right)){[void]$start.ArgumentList.Add($arg)}
            $watch=[Diagnostics.Stopwatch]::StartNew()
            $process=[Diagnostics.Process]::Start($start)
            $handle=$IsWindows ? $process.Handle : [IntPtr]::Zero
            $outTask=$process.StandardOutput.ReadToEndAsync(); $errTask=$process.StandardError.ReadToEndAsync()
            $peak=0L
            while(-not $process.WaitForExit(5)) {
                if($IsWindows){$process.Refresh(); $peak=[Math]::Max($peak,$process.PeakWorkingSet64)}
                if($watch.Elapsed.TotalSeconds -gt 60){$process.Kill($true); if(-not $process.WaitForExit(5000)){throw '资源样本进程树终止超时'}; throw "资源样本超时：$variant/$count/$kind"}
            }
            if(-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($outTask,$errTask),[Math]::Max(0,60000-[int]$watch.Elapsed.TotalMilliseconds))){if(-not $process.HasExited){$process.Kill($true); [void]$process.WaitForExit(5000)}; throw '资源样本双流收集超时'}
            $watch.Stop()
            if($IsWindows){$process.Refresh(); $peak=[Math]::Max($peak,$process.PeakWorkingSet64); $peak=[Math]::Max($peak,[ResourcePeak]::Read($handle))}
            else {
                $peakKiB=0L
                if(-not [IO.File]::Exists($peakFile) -or -not [long]::TryParse([IO.File]::ReadAllText($peakFile).Trim(),[Globalization.NumberStyles]::None,[Globalization.CultureInfo]::InvariantCulture,[ref]$peakKiB) -or $peakKiB -le 0 -or $peakKiB -gt ([long]::MaxValue / 1024)){throw '未取得有效的GNU time子进程最大RSS（KiB）'}
                $peak=$peakKiB * 1024L
            }
            if($peak -le 0){throw '未取得有效峰值内存，不能把0当作实测'}
            $out=$outTask.GetAwaiter().GetResult(); $err=$errTask.GetAwaiter().GetResult()
            $prefix=Join-Path $run "$variant-$kind-$count"
            [IO.File]::WriteAllText("$prefix.stdout",$out,$utf8);[IO.File]::WriteAllText("$prefix.stderr",$err,$utf8)
            $json=$out|ConvertFrom-Json
            if($process.ExitCode -ne ($kind -eq 'same' ? 0 : 1) -or $err -ne '' -or $json.result.identical -ne ($kind -eq 'same')) {throw '样本输出/退出码错误'}
            if($kind -ne 'same' -and ($null -eq $json.result -or $json.error.code -cne 'different')){throw '差异必须有完整结果'}
            if($kind -eq 'moved' -and ($json.result.added -ne 1 -or $json.result.deleted -ne 1 -or $json.result.changed -ne 0)){throw '大段移动块错误'}
            $result=$json.result|ConvertTo-Json -Depth 12 -Compress
            if($variant -eq 'baseline'){$expectedResult=$result}
            if($expectedResult -and $expectedResult -cne $result){throw '前后摘要不一致'}
            if($variant -eq 'fixed' -and $peak -gt 64MB){throw "修复版峰值超过64MiB样本预算：$peak"}
            $rows.Add([ordered]@{variant=$variant;countPerSide=$count;kind=$kind;executable=$exe;sha256=(Get-FileHash $exe -Algorithm SHA256).Hash;inputBytes=((Get-Item $left).Length+(Get-Item $right).Length);exit=$process.ExitCode;peakWorkingSetBytes=$peak;peakMethod=($IsWindows ? 'GetProcessMemoryInfo.PeakWorkingSetSize' : 'GNU time %M：直接子进程最大RSS，KiB×1024');peakEvidence=($IsWindows ? $null : $peakFile);elapsedMs=$watch.Elapsed.TotalMilliseconds;passed=$true})
            $process.Dispose()
        }
    }
}
$rows|ConvertTo-Json -Depth 8|Set-Content (Join-Path $run 'summary.json') -Encoding utf8
$rows|ForEach-Object {[pscustomobject]$_}|Format-Table variant,countPerSide,kind,peakWorkingSetBytes,elapsedMs
