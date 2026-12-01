# ---------------------------------------------------------------- retryx 用例

if ($needRetryx) {
    Write-Section 'retryx'

    $okCmd = if ($IsWindows) { @('cmd', '/C', 'exit', '0') } else { @('true') }
    $failCmd = if ($IsWindows) { @('cmd', '/C', 'exit', '1') } else { @('false') }

    Invoke-Case -Name '--version 输出' -Exe $Retryx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'retryx 0.4.0' }

    Invoke-Case -Name '--help 含示例' -Exe $Retryx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'retryx -- hostname' }

    Invoke-Case -Name '首次成功' -Exe $Retryx -Expect 0 `
        -CliArgs (@('--max-attempts', '2', '--') + $okCmd) `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '--json 耗尽透传退出码' -Exe $Retryx -Expect 1 `
        -CliArgs (@('--json', '--max-attempts', '2', '--delay', '10ms', '--') + $failCmd) `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'retryx' -and $o.command -eq 'retryx' -and
                $o.error.code -eq 'retries_exhausted' -and $o.result.attempts_used -eq 2
        }

    Invoke-Case -Name '缺少 --（用法错误）' -Exe $Retryx -Expect 2 `
        -CliArgs @('--max-attempts', '1', 'true') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '命令未找到' -Exe $Retryx -Expect 127 `
        -CliArgs @('--', 'nonexist-retryx-cmd-xyz') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '非法 duration（输入无效）' -Exe $Retryx -Expect 3 `
        -CliArgs @('--delay', 'notaduration', '--', 'true') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '--seed 未启用 jitter' -Exe $Retryx -Expect 2 `
        -CliArgs @('--seed', '1', '--max-attempts', '1', '--', 'nonexist-retryx-seed-cmd') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '--seed 溢出' -Exe $Retryx -Expect 2 `
        -CliArgs @('--jitter', '--seed', '18446744073709551616', '--', 'nonexist-retryx-seed-cmd') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    $helperName = if ($IsWindows) { 'retryx-helper.exe' } else { 'retryx-helper' }
    $helperOut = Join-Path $GoRoot "dist/$helperName"
    if ($Retryx -and (Test-Path -LiteralPath $Retryx) -and (Get-Command go -ErrorAction SilentlyContinue)) {
        Write-Note "构建：go -C `"$GoRoot`" build -o dist/$helperName ./internal/retryx/testdata/helper"
        go -C $GoRoot build -o "dist/$helperName" ./internal/retryx/testdata/helper 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "go build retryx-helper 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
            exit 1
        }
    }
    $script:RetryxSeedDelays = $null
    $seedArgs = @('--json', '--jitter', '--seed', '1', '--max-attempts', '3', '--delay', '10ms', '--backoff', 'exponential', '--max-delay', '50ms', '--', $helperOut, '-exit', '1')
    Invoke-Case -Name '固定种子计划延迟' -Exe $Retryx -Expect 1 `
        -CliArgs $seedArgs `
        -RequiresPath $helperOut -SkipReason $RetryxSkipReason `
        -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            if ($o.version -ne '0.4.0' -or $null -eq $o.result) { return $false }
            if ($o.PSObject.Properties.Name -contains 'seed') { return $false }
            if ($o.result.PSObject.Properties.Name -contains 'seed') { return $false }
            $script:RetryxSeedDelays = @($o.result.history | ForEach-Object { [string]$_.delay_before_ms })
            return ($script:RetryxSeedDelays.Count -eq 3 -and $script:RetryxSeedDelays[0] -eq '0')
        }
    Invoke-Case -Name '相同种子计划延迟一致' -Exe $Retryx -Expect 1 `
        -CliArgs $seedArgs `
        -RequiresPath $helperOut -SkipReason $RetryxSkipReason `
        -Validate {
            param($r)
            if (-not $script:RetryxSeedDelays) { return $false }
            $o = $r.StdOut | ConvertFrom-Json
            $again = @($o.result.history | ForEach-Object { [string]$_.delay_before_ms })
            return (($again -join ',') -eq ($script:RetryxSeedDelays -join ','))
        }

    $treePidFile = Join-Path ([System.IO.Path]::GetTempPath()) ("retryx-tree-" + [guid]::NewGuid().ToString('n') + '.txt')
    try {
    Invoke-Case -Name '超时终止进程树（含孙子进程）' -Exe $Retryx -Expect 124 `
        -CliArgs @('-n', '1', '--timeout', '400ms', '--', $helperOut, '-spawn-hang', '-pidfile', $treePidFile) `
        -RequiresPath $helperOut -SkipReason $RetryxSkipReason `
        -Validate {
            param($r)
            Start-Sleep -Milliseconds 250
            if (-not (Test-Path -LiteralPath $treePidFile)) { return $false }
            $line = Get-Content -LiteralPath $treePidFile -TotalCount 1
            $fields = @($line -split '\s+' | Where-Object { $_ -ne '' })
            if ($fields.Count -lt 2) { return $false }
            $parentAlive = $null -ne (Get-Process -Id ([int]$fields[0]) -ErrorAction SilentlyContinue)
            $childAlive = $null -ne (Get-Process -Id ([int]$fields[1]) -ErrorAction SilentlyContinue)
            -not $parentAlive -and -not $childAlive
        }
    } finally {
        # 仅删除本例自建的原子 pidfile；不触碰其他进程或目录。
        Remove-Item -LiteralPath $treePidFile -Force -ErrorAction SilentlyContinue
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
