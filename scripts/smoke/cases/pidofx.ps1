# ---------------------------------------------------------------- pidofx 用例

if ($needPidofx) {
    Write-Section 'pidofx'

    Invoke-Case -Name '-V 输出版本' -Exe $Pidofx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r) $r.StdOut -match 'pidofx 0\.8\.0' }

    Invoke-Case -Name '按名自发现退出 0' -Exe $Pidofx -Expect 0 `
        -CliArgs @('pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'pidofx' -and $o.command -eq 'pidofx' -and
                $o.result.platform -eq $(if ($IsWindows) { 'windows' } else { 'linux' }) -and $o.result.match_count -ge 1 -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'command_line') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'ppid') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'exe_path') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'started_at') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'rss_bytes')
        }

    Invoke-Case -Name '零匹配退出 1' -Exe $Pidofx -Expect 1 `
        -CliArgs @('no-such-pidofx-name-xyz') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason

    Invoke-Case -Name '--json --command-line envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--command-line', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                $null -eq $o.result.queries -and $o.result.command_line_unavailable -ge 0 -and
                'command_line' -notin $o.result.processes[0].PSObject.Properties.Name
        }

    Invoke-Case -Name '--show-command-line 才显示原文' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--show-command-line', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -and @($o.result.processes | Where-Object { $_.command_line -like '*--show-command-line*' }).Count -ge 1
        }

    Invoke-Case -Name '--json --parent envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--parent', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                $null -ne $o.result.processes[0].ppid -and
                $o.result.processes[0].PSObject.Properties.Name -notcontains 'ppid_status'
        }

    Invoke-Case -Name '--parent --diagnostics 标明读取状态' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--parent', '--diagnostics', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -ceq '0.8.0' -and $o.result.match_count -ge 1 -and
                @($o.result.processes | Where-Object { $_.ppid_status -ceq 'available' }).Count -ge 1 -and
                @($o.result.processes | Where-Object {
                    ($_.ppid -isnot [long] -and $_.ppid -isnot [int]) -or
                    $_.ppid_status -cnotin 'available', 'unavailable' -or
                    ($_.ppid_status -ceq 'unavailable' -and $_.ppid -ne 0)
                }).Count -eq 0
        }

    Invoke-Case -Name '--diagnostics 缺少 --parent 退出 2' -Exe $Pidofx -Expect 2 `
        -CliArgs @('--json', '--diagnostics', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }

    Invoke-Case -Name '--json --paths envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--paths', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                ($o.result.processes[0].PSObject.Properties.Name -contains 'exe_path') -and
                @($o.result.processes | Where-Object {
                    $_.exe_path -is [string] -and $_.exe_path -match '(?i)pidofx'
                }).Count -ge 1
        }

    Invoke-Case -Name '--json --started envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--started', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                ($o.result.processes[0].PSObject.Properties.Name -contains 'started_at') -and
                @($o.result.processes | Where-Object {
                    $v = $_.started_at
                    if ($null -eq $v) { return $false }
                    # ConvertFrom-Json 会把 RFC3339 收成 DateTime，须同时认字符串与日期。
                    if ($v -is [datetime]) { return $true }
                    $v -is [string] -and $v -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$'
                }).Count -ge 1
        }

    Invoke-Case -Name '--json --memory envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--memory', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                ($o.result.processes[0].PSObject.Properties.Name -contains 'rss_bytes') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'started_at') -and
                @($o.result.processes | Where-Object {
                    $null -ne $_.rss_bytes -and [uint64]$_.rss_bytes -gt 0
                }).Count -ge 1
        }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
