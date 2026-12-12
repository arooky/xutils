# ---------------------------------------------------------------- proctree 用例

if ($needProctree) {
    Write-Section 'proctree'

    Invoke-Case -Name '-V 输出版本' -Exe $Proctree -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut -match 'proctree 0\.7\.0' }

    Invoke-Case -Name '精简 JSONL 只附内存与字段状态' -Exe $Proctree -Expect 0 `
        -CliArgs @('--name', 'proctree', '--json', '--minimal', '--show', 'memory', '--diagnostics', '--watch', '--once') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $line = $r.StdOut.Trim()
            $o = $line | ConvertFrom-Json
            $n = $o.result.roots[0]
            $line -notmatch '\n' -and $r.StdErr.Length -eq 0 -and $o.ok -and $o.result.query.minimal -and
                'dot' -notin $o.result.PSObject.Properties.Name -and 'cmdline' -notin $n.PSObject.Properties.Name -and
                'memory' -in $n.PSObject.Properties.Name -and $n.field_status.user -ceq 'not_requested' -and
                $n.field_status.cmdline -ceq $(if ($IsWindows) { 'not_applicable' } else { 'not_requested' })
        }

    Invoke-Case -Name '无参数退出 0' -Exe $Proctree -Expect 0 `
        -CliArgs @() `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json envelope' -Exe $Proctree -Expect 0 `
        -CliArgs @('--json') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'proctree' -and $o.command -eq 'proctree' -and
                $o.result.platform -eq $(if ($IsWindows) { 'windows' } else { 'linux' }) -and $o.result.process_count -ge 1
        }

    Invoke-Case -Name '--name proctree --ancestors 退出 0' -Exe $Proctree -Expect 0 `
        -CliArgs @('--name', 'proctree', '--ancestors') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json --name proctree --ancestors' -Exe $Proctree -Expect 0 `
        -CliArgs @('--json', '--name', 'proctree', '--ancestors') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.query.ancestors -eq $true -and
                $o.result.query.kind -eq 'name' -and $o.result.process_count -ge 1
        }

    Invoke-Case -Name '--pid 自身 --show path 退出 0' -Exe $Proctree -Expect 0 `
        -CliArgs @('--pid', "$PID", '--show', 'path') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--pid 自身 --format dot 含 digraph' -Exe $Proctree -Expect 0 `
        -CliArgs @('--pid', "$PID", '--format', 'dot') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $r.StdOut -match 'digraph' -and $r.StdOut -match [regex]::Escape("$PID")
        }

    Invoke-Case -Name '--watch --once 能结束' -Exe $Proctree -Expect 0 `
        -CliArgs @('--watch', '--once') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json --watch --once JSONL' -Exe $Proctree -Expect 0 `
        -CliArgs @('--json', '--watch', '--once') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $line = $r.StdOut.Trim()
            if ($line.StartsWith('[')) { return $false }
            $o = $line | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'proctree' -and $o.result.query.watch -eq $true
        }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
