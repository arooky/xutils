# ---------------------------------------------------------------- exitx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 exitx 最小用例，不改已发布工具行为。

if ($needExitx) {
    Write-Section 'exitx'

    Invoke-Case -Name '--version 输出' -Exe $Exitx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'exitx 0.4.3' }

    Invoke-Case -Name '--help 含示例' -Exe $Exitx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'exitx 127' -and $r.StdOut -match 'exitx --json 0xC0000005' -and $r.StdOut -match 'exitx --domain posix 1' -and $r.StdOut -match 'LASTEXITCODE=1 exitx last' -and $r.StdOut -match 'exitx last' -and $r.StdOut -match 'exitx run -- cmd /c exit 1' -and $r.StdOut -match 'exitx --json run -- cmd /c exit 1' }

    Invoke-Case -Name '解释 127 退出 0' -Exe $Exitx -Expect 0 `
        -CliArgs @('127') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'command_not_found' }

    Invoke-Case -Name '--json 0xC0000005 ok=true' -Exe $Exitx -Expect 0 `
        -CliArgs @('--json', '0xC0000005') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'exitx' -and $o.command -eq 'exitx' -and
                $o.version -eq '0.4.3' -and $null -eq $o.error -and
                $o.result.value.hex -eq '0xC0000005' -and
                (@($o.result.matches) | Where-Object { $_.name -eq 'STATUS_ACCESS_VIOLATION' }).Count -ge 1
        }

    Invoke-Case -Name '--domain posix 1 只列 posix' -Exe $Exitx -Expect 0 `
        -CliArgs @('--json', '--domain', 'posix', '1') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.4.3' -and $null -eq $o.error -and
                (@($o.result.matches).Count -eq 1) -and
                (@($o.result.matches)[0].domain -eq 'posix') -and
                (@($o.result.matches)[0].name -eq 'general_error')
        }

    Invoke-Case -Name '无法解析退出 3' -Exe $Exitx -Expect 3 `
        -CliArgs @('not-a-code') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason

    $prevLastExit = $env:LASTEXITCODE
    try {
        $env:LASTEXITCODE = '1'
        Invoke-Case -Name 'last 读 LASTEXITCODE=1' -Exe $Exitx -Expect 0 `
            -CliArgs @('--json', 'last') `
            -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'last' -and $o.version -eq '0.4.3' -and
                    $null -eq $o.error -and $o.result.input -eq '1' -and
                    (@($o.result.matches) | Where-Object { $_.name -eq 'general_error' }).Count -ge 1
            }
    } finally {
        if ($null -eq $prevLastExit) {
            Remove-Item Env:LASTEXITCODE -ErrorAction SilentlyContinue
        } else {
            $env:LASTEXITCODE = $prevLastExit
        }
    }

    $prevLastExit = $env:LASTEXITCODE
    try {
        Remove-Item Env:LASTEXITCODE -ErrorAction SilentlyContinue
        Invoke-Case -Name 'last 未设置退出 3' -Exe $Exitx -Expect 3 `
            -CliArgs @('--json', 'last') `
            -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'last' -and $null -eq $o.result -and
                    $o.error.code -eq 'no_last'
            }
    } finally {
        if ($null -eq $prevLastExit) {
            Remove-Item Env:LASTEXITCODE -ErrorAction SilentlyContinue
        } else {
            $env:LASTEXITCODE = $prevLastExit
        }
    }

    # 使用真实平台命令；Linux 不把未执行的 Windows cmd 记成通过。
    $exitxRunArgv = if ($IsWindows) { @('cmd', '/c', 'exit', '1') } else { @('sh', '-c', 'exit 1') }
    $exitxRunText = $exitxRunArgv -join ' '
    Invoke-Case -Name "run -- $exitxRunText 解释成功退出 0" -Exe $Exitx -Expect 0 `
        -CliArgs (@('--json', 'run', '--') + $exitxRunArgv) `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.command -eq 'run' -and $o.version -eq '0.4.3' -and
                $null -eq $o.error -and $o.result.code -eq 1 -and $o.result.input -eq '1' -and
                (@($o.result.argv) -join ' ') -eq $exitxRunText -and
                (@($o.result.matches) | Where-Object { $_.name -eq 'general_error' }).Count -ge 1
        }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
