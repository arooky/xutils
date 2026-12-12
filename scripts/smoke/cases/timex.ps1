# ---------------------------------------------------------------- timex 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 timex 用例，不改其他工具。
# Windows 上 echo 是 cmd 内建，UseShellExecute=false 找不到 echo.exe；与 Timex.Tests Fixtures.Echo 同构。
# 被计时命令 stdout 继承 timex 句柄，故 --json 从首个 '{' 起解析 envelope。
# v0.4.1：单段超大与累计溢出的 --timeout 在启动命令前失败，stdout 即 envelope。
# v0.5.1：--min-time/--max-runs 成对自动采样；未开启时 JSON 不写 sampling。

if ($needTimex) {
    Write-Section 'timex'

    $timexEcho = if ($IsWindows) { @('--', 'cmd', '/c', 'echo', 'hello') } else { @('--', 'echo', 'hello') }

    Invoke-Case -Name '--version 输出' -Exe $Timex -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'timex 0.7.0' }

    Invoke-Case -Name '丢弃子进程输出后只显示 JSON' -Exe $Timex -Expect 0 `
        -CliArgs (@('--json', '--discard-child-output') + $timexEcho) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $r.StdErr.Length -eq 0 -and $o.ok -eq $true -and $o.result.timings[0].exit_code -eq 0
        }

    Invoke-Case -Name '拒绝同时丢弃和保存子进程输出' -Exe $Timex -Expect 2 `
        -CliArgs (@('--json', '--discard-child-output', '--child-output-dir', '.') + $timexEcho) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $r.StdErr.Length -eq 0 -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }

    Invoke-Case -Name '单次 -- echo' -Exe $Timex -Expect 0 `
        -CliArgs $timexEcho `
        -Validate { param($r) $r.StdOut -match 'Duration:' -and $r.StdOut -match 'Exit code:' }

    Invoke-Case -Name '--json envelope' -Exe $Timex -Expect 0 `
        -CliArgs (@('--json') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'timex' -and $o.version -eq '0.7.0' -and
                $o.command -eq 'timex' -and $null -eq $o.error -and
                $o.result.runs -eq 1 -and @($o.result.timings).Count -eq 1 -and
                ($o.result.PSObject.Properties.Name -notcontains 'sampling')
        }

    Invoke-Case -Name '自动采样达到轮次上限' -Exe $Timex -Expect 0 `
        -CliArgs (@('--json', '--min-time', '30m', '--max-runs', '2') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.runs -eq 2 -and
                $o.result.sampling.max_runs -eq 2 -and
                $o.result.sampling.stop_reason -eq 'max_runs' -and
                $o.result.sampling.target_met -eq $false
        }

    Invoke-Case -Name '采样选项缺项' -Exe $Timex -Expect 2 `
        -CliArgs (@('--min-time', '1s') + $timexEcho) `
        -Validate { param($r) $r.StdErr -match '必须同时指定' }

    Invoke-Case -Name '非法 --max-runs' -Exe $Timex -Expect 3 `
        -CliArgs (@('--json', '--min-time', '1s', '--max-runs', '0') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_max_runs' -and $null -eq $o.result
        }

    Invoke-Case -Name '单段超大 duration' -Exe $Timex -Expect 3 `
        -CliArgs (@('--json', '--timeout', ('9' * 300 + 's')) + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '累计溢出 duration' -Exe $Timex -Expect 3 `
        -CliArgs (@('--json', '--timeout', '600000000000s600000000000s') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
