# ---------------------------------------------------------------- runx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 runx 最小用例，不改已发布工具行为。
# 子进程是 I/O：用本机 dotnet --version（真实可执行文件，不是 shell 内建）。

if ($needRunx) {
    Write-Section 'runx'

    Invoke-Case -Name '--version 输出' -Exe $Runx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'runx 0.13.0' }

    Invoke-Case -Name 'dotnet --version 报告' -Exe $Runx -Expect 0 `
        -CliArgs @('--', 'dotnet', '--version') `
        -Validate { param($r) $r.StdOut -match 'exit' -and $r.StdOut -match 'duration' -and $r.StdOut -match 'stdout' }

    Invoke-Case -Name '--json envelope' -Exe $Runx -Expect 0 `
        -CliArgs @('--json', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hasEnv = $null -ne $o.result.PSObject.Properties['env']
            $hasTail = $null -ne $o.result.PSObject.Properties['tail_bytes']
            $hasStdoutTail = $null -ne $o.result.PSObject.Properties['stdout_tail']
            $hasStderrTail = $null -ne $o.result.PSObject.Properties['stderr_tail']
            $o.ok -eq $true -and $o.tool -eq 'runx' -and $o.version -eq '0.13.0' -and
                $o.command -eq 'runx' -and $null -eq $o.error -and
                $o.result.exit_code -eq 0 -and $o.result.stdout_bytes -gt 0 -and
                -not $hasEnv -and -not $hasTail -and -not $hasStdoutTail -and -not $hasStderrTail
        }

    Invoke-Case -Name '--tail-bytes 尾段' -Exe $Runx -Expect 0 `
        -CliArgs @('--tail-bytes', '256', '--json', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $tail = $o.result.stdout_tail
            $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                $o.result.tail_bytes -eq 256 -and $null -ne $tail -and
                $tail.bytes -gt 0 -and -not [string]::IsNullOrEmpty($tail.base64) -and
                -not [string]::IsNullOrEmpty($tail.text) -and
                $o.result.stdout_bytes -ge $tail.bytes -and
                $null -ne $o.result.stderr_tail
        }

    Invoke-Case -Name '--tee 转发到 stderr' -Exe $Runx -Expect 0 `
        -CliArgs @('--tee', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $r.StdOut -match 'exit' -and -not [string]::IsNullOrWhiteSpace($r.StdErr)
        }

    Invoke-Case -Name '--env --json 含 PATH 类键' -Exe $Runx -Expect 0 `
        -CliArgs @('--env', '--json', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $envObj = $o.result.env
            if ($null -eq $envObj) { return $false }
            $names = @($envObj.PSObject.Properties.Name)
            $hasPath = $false
            foreach ($n in $names) {
                if ([string]::Equals($n, 'PATH', [System.StringComparison]::OrdinalIgnoreCase)) { $hasPath = $true; break }
            }
            $o.ok -eq $true -and $o.version -eq '0.13.0' -and $names.Count -gt 0 -and $hasPath
        }

    Invoke-Case -Name '单段超大 --timeout' -Exe $Runx -Expect 3 `
        -CliArgs @('--json', '--timeout', ('9' * 300 + 's'), '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'runx' -and $o.version -eq '0.13.0' -and
                $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '累计溢出 --timeout' -Exe $Runx -Expect 3 `
        -CliArgs @('--json', '--timeout', '600000000000s600000000000s', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'runx' -and $o.version -eq '0.13.0' -and
                $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '缺少 --（用法错误）' -Exe $Runx -Expect 2 `
        -CliArgs @()

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Runx -Expect 2 `
        -CliArgs @('--no-such-flag')

    $runxRecord = Join-Path ([System.IO.Path]::GetTempPath()) ('runx-smoke-' + [guid]::NewGuid().ToString('n'))
    $runxBad = Join-Path ([System.IO.Path]::GetTempPath()) ('runx-smoke-bad-' + [guid]::NewGuid().ToString('n'))
    try {
        Invoke-Case -Name '--out 写入 run.json' -Exe $Runx -Expect 0 `
            -CliArgs @('--json', '--context', '--out', $runxRecord, '--', 'dotnet', '--version') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $recordPath = Join-Path $runxRecord 'run.json'
                if (-not (Test-Path -LiteralPath $recordPath)) { return $false }
                $file = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
                $hasRecordVersion = $null -ne $o.PSObject.Properties['record_version']
                $fileHasEnv = $null -ne $file.result.PSObject.Properties['env']
                -not $hasRecordVersion -and $o.command -eq 'runx' -and $o.version -eq '0.13.0' -and
                    $file.tool -eq 'runx' -and $file.record_version -eq 2 -and $file.stdout_sha256 -cmatch '^[a-f0-9]{64}$' -and $file.stderr_sha256 -cmatch '^[a-f0-9]{64}$' -and $file.command -eq 'runx' -and
                    -not $fileHasEnv -and $file.result.context.platform -eq $o.result.context.platform -and
                    $o.result.context.path_source -in @('process_image','unavailable') -and $file.result.exit_code -eq 0 -and
                    $file.result.stdout_bytes -eq $o.result.stdout_bytes
            }

        Invoke-Case -Name 'show 往返' -Exe $Runx -Expect 0 `
            -CliArgs @('show', '--json', $runxRecord) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'show' -and $o.version -eq '0.13.0' -and
                    $null -eq $o.error -and $o.result.exit_code -eq 0 -and $o.result.stdout_bytes -gt 0 -and
                    $null -eq $o.PSObject.Properties['record_version']
            }

        Invoke-Case -Name 'output 字节预览' -Exe $Runx -Expect 0 `
            -CliArgs @('output', $runxRecord, '--offset', '0', '--limit', '1', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.command -eq 'output' -and $o.result.bytes -eq 1 -and $o.result.truncated
            }

        Invoke-Case -Name 'compare 同一记录' -Exe $Runx -Expect 0 `
            -CliArgs @('compare', $runxRecord, $runxRecord, '--text-diff', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.command -eq 'compare' -and $o.result.equal -and $o.result.context.platform_changed -eq $false -and
                    $o.result.stdout.text_diff.status -eq 'equal' -and $o.result.before.record_version -eq 2 -and
                    $null -ne $o.result.stdout.byte_diff -and $null -eq $o.result.stdout.byte_diff.first_changed_offset -and
                    $null -ne $o.result.stderr.byte_diff -and $null -eq $o.result.stderr.byte_diff.first_changed_offset
            }

        $runxDelta = Join-Path $runxRecord 'delta.json'
        $runxLookup = Join-Path $runxRecord 'lookup.json'
        [System.IO.File]::WriteAllText($runxDelta, '{"tool":"driftx","version":"0.11.0","command":"diff","ok":false,"error":{"code":"not_identical","message":"secret"},"result":{"left":"secret","right":"secret","identical":false,"scope":["path"],"os_changed":false,"arch_changed":false,"path":{"equal":false,"reordered":false,"added":["secret"],"removed":[]},"tools":[],"env":[]}}')
        [System.IO.File]::WriteAllText($runxLookup, '{"tool":"whichx","version":"0.7.0","command":"resolve","ok":true,"error":null,"result":{"command":"dotnet","selected":"/secret/dotnet","candidates":[{"path":"/secret/dotnet","directory":"/secret","path_index":2}]}}')
        Invoke-Case -Name 'compare 离线报告只显示诊断摘要' -Exe $Runx -Expect 0 `
            -CliArgs @('compare', $runxRecord, $runxRecord, '--byte-diff', '--drift-report', $runxDelta, '--which-before', $runxLookup, '--which-after', $runxLookup, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $d = $o.result.diagnostics
                $o.ok -and $o.result.equal -and $d.drift.path_added -eq 1 -and $null -eq $d.drift.env_changes -and
                    $d.resolution.before.path_index -eq 2 -and $d.resolution.selected_changed -eq $false -and
                    $null -eq $o.result.stdout.byte_diff.first_changed_offset -and $null -eq $o.result.stderr.byte_diff.first_changed_offset -and
                    -not $r.StdOut.Contains('secret') -and -not $r.StdErr.Contains('secret')
            }

        Invoke-Case -Name 'compare 拒绝将查找结果当成差异报告' -Exe $Runx -Expect 3 `
            -CliArgs @('compare', $runxRecord, $runxRecord, '--drift-report', $runxLookup, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $null -eq $o.result -and $o.error.code -eq 'invalid_report' -and -not $r.StdOut.Contains('secret')
            }

        Invoke-Case -Name '保存第二份记录' -Exe $Runx -Expect 0 `
            -CliArgs @('--out', $runxBad, '--', 'dotnet', '--list-sdks')

        Invoke-Case -Name 'compare 有差异' -Exe $Runx -Expect 1 `
            -CliArgs @('compare', $runxRecord, $runxBad, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'different' -and $o.result.argv_changed -and
                    $o.result.stdout.content_changed -and $o.result.equal -eq $false -and
                    $null -ne $o.result.stdout.byte_diff.first_changed_offset -and $null -eq $o.result.context.after_source -and
                    $null -eq $o.result.context.platform_changed -and $null -eq $o.result.PSObject.Properties['diagnostics']
            }

        Invoke-Case -Name 'compare 首差偏移与原始字节一致' -Exe $Runx -Expect 1 `
            -CliArgs @('compare', $runxRecord, $runxBad, '--byte-diff', '--text-diff', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $left = [IO.File]::ReadAllBytes((Join-Path $runxRecord 'stdout'))
                $right = [IO.File]::ReadAllBytes((Join-Path $runxBad 'stdout'))
                $i = 0
                while ($i -lt $left.Length -and $i -lt $right.Length -and $left[$i] -eq $right[$i]) { $i++ }
                $o.error.code -eq 'different' -and $o.result.stdout.content_changed -and
                    $i -eq $o.result.stdout.byte_diff.first_changed_offset -and
                    $null -eq $o.result.stderr.byte_diff.first_changed_offset -and
                    -not $r.StdOut.Contains('sha256') -and [string]::IsNullOrEmpty($r.StdErr)
            }

        $captured = Join-Path $runxRecord 'stdout'
        $bytes = [System.IO.File]::ReadAllBytes($captured)
        if ($bytes.Length -gt 0) {
            $bytes[0] = $bytes[0] -bxor 1
            [System.IO.File]::WriteAllBytes($captured, $bytes)
        }
        Invoke-Case -Name 'show 同长度篡改' -Exe $Runx -Expect 3 `
            -CliArgs @('show', $runxRecord, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'invalid_record' -and $null -eq $o.result
            }

        Invoke-Case -Name 'compare 定位前拒绝损坏记录' -Exe $Runx -Expect 3 `
            -CliArgs @('compare', $runxBad, $runxRecord, '--byte-diff', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'invalid_record' -and $null -eq $o.result
            }

        Invoke-Case -Name 'show 目录不存在' -Exe $Runx -Expect 4 `
            -CliArgs @('show', '--json', (Join-Path $runxRecord 'missing')) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'show' -and $o.error.code -eq 'record_not_found'
            }

        [System.IO.File]::WriteAllText((Join-Path $runxBad 'run.json'), "{`n", [System.Text.UTF8Encoding]::new($false))
        Invoke-Case -Name 'show 损坏记录' -Exe $Runx -Expect 3 `
            -CliArgs @('show', '--json', $runxBad) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'show' -and $o.error.code -eq 'invalid_record'
            }
    }
    finally {
        if (Test-Path -LiteralPath $runxRecord) { Remove-Item -LiteralPath $runxRecord -Recurse -Force }
        if (Test-Path -LiteralPath $runxBad) { Remove-Item -LiteralPath $runxBad -Recurse -Force }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
