# ---------------------------------------------------------------- logx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 logx 最小用例，不改已发布工具行为。

if ($needLogx) {
    Write-Section 'logx'

    $logxApp = Join-Path $LogxDir 'app.log'

    $structured = Join-Path $Fixtures 'logx-jsonl'
    Invoke-Case -Name '跟随总时限显式为空' -Exe $Logx -Expect 3 `
        -CliArgs @('-f','--timeout=','--idle-timeout','500ms','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'invalid_input' -and $o.error.message.Contains('--timeout')
        }
    Invoke-Case -Name '非跟随误用空闲时限' -Exe $Logx -Expect 2 `
        -CliArgs @('--idle-timeout=','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }
    Invoke-Case -Name 'JSONL 服务与状态组合排名' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--group-with','status','--top','1','--json','-') `
        -StdIn @('{"service":"api","status":503,"msg":"重试"}','{"service":"api","status":503,"msg":"重试"}',
                 '{"service":"api","status":200,"msg":"完成"}','{"service":"web","status":503,"msg":"重试"}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $p = $o.result.stats.by_pair
            $g = $p.groups[0]
            $o.ok -and $o.result.matched -eq 4 -and $p.fields[0] -ceq 'service' -and $p.fields[1] -ceq 'status' -and
                $p.top -eq 1 -and $p.distinct -eq 3 -and $p.omitted -eq 2 -and $p.groups.Count -eq 1 -and $g.count -eq 2 -and
                $g.values[0].type -ceq 'string' -and $g.values[0].value -ceq 'api' -and
                $g.values[1].type -ceq 'number' -and $g.values[1].value -is [string] -and $g.values[1].value -ceq '503'
        }
    Invoke-Case -Name 'JSONL 双字段不与时间桶混用' -Exe $Logx -Expect 2 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--group-with','status','--bucket','5m','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }
    Invoke-Case -Name 'JSONL 按服务统计 503 占比' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--ratio-field','status=503','--json','-') `
        -StdIn @('{"service":"api","status":503,"msg":"重试"}','{"service":"api","status":503,"msg":"重试"}',
                 '{"service":"api","status":200,"msg":"完成"}','{"service":"web","status":503,"msg":"重试"}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.stats.by_field
            $a, $w = $f.groups
            $o.ok -and $o.result.matched -eq 4 -and $f.ratio_key -ceq 'status' -and $f.ratio_key_filtered -is [bool] -and -not $f.ratio_key_filtered -and $f.groups.Count -eq 2 -and
                $a.value -ceq 'api' -and $a.count -eq 3 -and $a.ratio_count -eq 2 -and $a.ratio_pct -eq 66.67 -and
                $w.value -ceq 'web' -and $w.count -eq 1 -and $w.ratio_count -eq 1 -and $w.ratio_pct -eq 100
        }
    Invoke-Case -Name 'JSONL 占比不与双字段混用' -Exe $Logx -Expect 2 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--ratio-field','status=503','--group-with','status','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }
    Invoke-Case -Name 'JSONL 标准字段与级别过滤' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--level','warn','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r) $o = $r.StdOut | ConvertFrom-Json; $o.result.matched -eq 1 -and $o.result.events[0].message -ceq '重试' }
    Invoke-Case -Name 'JSONL 字段映射与 quiet 输出' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--message-field','body','-q',(Join-Path $structured 'custom.jsonl')) `
        -Validate { param($r) $r.StdOut.TrimEnd() -ceq '完成' }

    Invoke-Case -Name 'JSONL 原始级别分组' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','level','--top','5','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.stats.by_field
            $o.ok -and $o.result.matched -eq 1 -and $o.result.stats.by_level.warn -eq 1 -and
                $f.field -ceq 'level' -and $f.top -eq 5 -and $f.distinct -eq 1 -and $f.omitted -eq 0 -and
                $f.groups[0].type -ceq 'string' -and $f.groups[0].value -ceq 'WARN' -and $f.groups[0].count -eq 1
        }

    Invoke-Case -Name 'JSONL 缺失字段与重复来源' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--json',(Join-Path $structured 'app.jsonl'),(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.stats.by_field
            $o.ok -and $o.result.matched -eq 2 -and $f.distinct -eq 1 -and $null -eq $f.top -and
                $f.groups[0].type -ceq 'missing' -and $null -eq $f.groups[0].value -and $f.groups[0].count -eq 2
        }

    Invoke-Case -Name 'JSONL 比较两窗并识别新增组' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--compare-window','2026-11-19/2026-11-20','--compare-window','2026-11-20/2026-11-21','--group-by','level','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $c = $o.result.stats.comparison
            $o.ok -and $o.result.matched -eq 1 -and $c.baseline.seconds -eq 86400 -and $c.current.seconds -eq 86400 -and
                $c.totals.baseline_count -eq 0 -and $c.totals.current_count -eq 1 -and $c.totals.count_delta -eq 1 -and
                $null -eq $c.totals.rate_change_pct -and $null -eq $c.totals.count_change_pct -and
                $c.by_field.added -eq 1 -and $c.by_field.removed -eq 0 -and
                $c.by_field.groups[0].value -ceq 'WARN' -and $c.by_field.groups[0].status -ceq 'added'
        }

    Invoke-Case -Name '比较窗口重叠' -Exe $Logx -Expect 3 `
        -CliArgs @('--stats','--compare-window','2026-11-19/2026-11-21','--compare-window','2026-11-20/2026-11-22','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'invalid_input'
        }

    Invoke-Case -Name 'JSONL 时间桶与桶内排名' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--bucket','5m','--group-by','level','--top','1','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $t = $o.result.stats.by_time
            $o.ok -and $t.seconds -eq 300 -and $t.untimed -eq 0 -and @($t.buckets).Count -eq 1 -and
                $r.StdOut.Contains('"2026-11-20T00:00:00Z"') -and $t.buckets[0].count -eq 1 -and
                $t.buckets[0].by_field.groups[0].value -ceq 'WARN'
        }

    Invoke-Case -Name 'JSONL 分组上限非法' -Exe $Logx -Expect 3 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--top','0','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'invalid_input'
        }

    Invoke-Case -Name '--version 输出' -Exe $Logx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'logx 0.19.0' }

    Invoke-Case -Name '--help 含示例' -Exe $Logx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'logx samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --level error --json samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --json samples/fixtures/logx/app.log samples/fixtures/logx/worker.log' -and $r.StdOut -match 'logx --since 10m --json samples/fixtures/logx/recent.log' -and $r.StdOut -match 'logx -f --idle-timeout 500ms samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --json -f --idle-timeout 500ms samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --json samples/fixtures/logx' -and $r.StdOut -match 'logx --exclude worker.log --json samples/fixtures/logx' -and $r.StdOut -match 'logx --contains "connection refused" --json samples/fixtures/logx/app.log' -and $r.StdOut -match [regex]::Escape('logx --regex "^connection (refused|reset)" --json samples/fixtures/logx/app.log') -and $r.StdOut -match [regex]::Escape('logx -C 1 --contains "connection refused" --json samples/fixtures/logx/app.log') -and $r.StdOut -match [regex]::Escape('logx -f -C 1 --contains "connection refused" --idle-timeout 500ms samples/fixtures/logx/app.log') }

    Invoke-Case -Name '人类轨时间线' -Exe $Logx -Expect 0 `
        -CliArgs @($logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match "`tinfo`tstarted" -and $r.StdOut -match "`terror`tconnection refused" }

    Invoke-Case -Name '--level error --json ok=true' -Exe $Logx -Expect 0 `
        -CliArgs @('--level', 'error', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'logx' -and $o.command -eq 'logx' -and
                $o.version -eq '0.19.0' -and $null -eq $o.error -and
                $o.result.matched -eq 2 -and @($o.result.events).Count -eq 2 -and
                $r.StdOut -notmatch '"contains":' -and $r.StdOut -notmatch '"regex":' -and
                $r.StdOut -notmatch '"role"' -and $r.StdOut -notmatch 'before_context' -and $r.StdOut -notmatch 'after_context'
        }

    Invoke-Case -Name '--contains 字面量过滤' -Exe $Logx -Expect 0 `
        -CliArgs @('--contains', 'connection refused', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and $o.result.contains -eq 'connection refused' -and
                $o.result.scanned -eq 6 -and $o.result.matched -eq 1 -and
                $msgs.Count -eq 1 -and $msgs[0] -eq 'connection refused'
        }

    Invoke-Case -Name '--regex 正则过滤' -Exe $Logx -Expect 0 `
        -CliArgs @('--regex', '^connection (refused|reset)', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and $o.result.regex -eq '^connection (refused|reset)' -and
                $r.StdOut -notmatch '"contains":' -and
                $o.result.scanned -eq 6 -and $o.result.matched -eq 1 -and
                $msgs.Count -eq 1 -and $msgs[0] -eq 'connection refused'
        }

    Invoke-Case -Name '--regex (?i) 与 --contains 取 AND' -Exe $Logx -Expect 0 `
        -CliArgs @('--regex', '(?i)^CONNECTION', '--contains', 'refused', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.regex -eq '(?i)^CONNECTION' -and $o.result.contains -eq 'refused' -and
                $o.result.matched -eq 1 -and @($o.result.events)[0].message -eq 'connection refused'
        }

    Invoke-Case -Name '--regex 非法表达式退出 3' -Exe $Logx -Expect 3 `
        -CliArgs @('--json', '--regex', '(', 'no-such-logx-file.log') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_input'
        }

    Invoke-Case -Name '--regex 缺值退出 2' -Exe $Logx -Expect 2 `
        -CliArgs @('--regex') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason

    Invoke-Case -Name '-C 1 静态上下文' -Exe $Logx -Expect 0 `
        -CliArgs @('-C', '1', '--contains', 'connection refused', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $roles = @($o.result.events | ForEach-Object { $_.role })
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and
                $o.result.before_context -eq 1 -and $o.result.after_context -eq 1 -and
                $o.result.scanned -eq 6 -and $o.result.matched -eq 1 -and
                @($o.result.events).Count -eq 3 -and
                $roles[0] -eq 'context' -and $roles[1] -eq 'match' -and $roles[2] -eq 'context'
        }

    Invoke-Case -Name '-f -C 0 只带 role 列' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '-C', '0', '--contains', 'connection refused', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            $lines.Count -eq 1 -and $lines[0] -match "^match`t.+`terror`tconnection refused$"
        }

    Invoke-Case -Name '-f -C 1 人类轨流式上下文' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '-C', '1', '--contains', 'connection refused', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            $lines.Count -eq 3 -and
                $lines[0] -match "^context`t.+`tconnecting to db$" -and
                $lines[1] -match "^match`t.+`terror`tconnection refused$" -and
                $lines[2] -match "^context`t.+`t    at Worker\.Run line 42$"
        }

    Invoke-Case -Name '--json -f -C 1 每条输出事件一行' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '-C', '1', '--contains', 'connection refused', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -ne 3) { return $false }
            $o = @($lines | ForEach-Object { $_ | ConvertFrom-Json })
            $roles = @($o | ForEach-Object { @($_.result.events)[0].role })
            $matched = @($o | ForEach-Object { $_.result.matched })
            @($o | Where-Object { -not $_.ok -or $_.version -ne '0.19.0' -or $_.result.before_context -ne 1 -or $_.result.after_context -ne 1 -or @($_.result.events).Count -ne 1 }).Count -eq 0 -and
                $roles[0] -eq 'context' -and $roles[1] -eq 'match' -and $roles[2] -eq 'context' -and
                $matched[0] -eq 0 -and $matched[1] -eq 1 -and $matched[2] -eq 1
        }

    Invoke-Case -Name '-A 非法值先于缺失路径' -Exe $Logx -Expect 3 `
        -CliArgs @('--json', '-A', '-1', 'no-such-logx-file.log') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_input'
        }

    $logxWorker = Join-Path $LogxDir 'worker.log'
    Invoke-Case -Name '多文件 JSON 按时间戳合并' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', $logxApp, $logxWorker) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $paths = @($o.result.events | ForEach-Object { $_.path })
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and $o.result.matched -eq 9 -and
                $msgs[0] -eq 'started' -and $msgs[1] -eq 'worker up' -and
                $msgs[-1] -eq 'worker done' -and
                $paths[0] -eq $logxApp -and $paths[1] -eq $logxWorker
        }

    Invoke-Case -Name '缺失路径退出 4' -Exe $Logx -Expect 4 `
        -CliArgs @('no-such-logx-file.log') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason

    $logxRecentDir = Join-Path ([System.IO.Path]::GetTempPath()) 'xutils-logx-smoke'
    New-Item -ItemType Directory -Force -Path $logxRecentDir | Out-Null
    $logxRecent = Join-Path $logxRecentDir 'recent.log'
    $utcNow = [DateTime]::UtcNow
    $inWindow = $utcNow.AddMinutes(-1).ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ')
    $tooOld = '2020-01-01T00:00:00Z'
    [System.IO.File]::WriteAllText($logxRecent, "${tooOld} WARN too-old`n${inWindow} INFO recent-in-window`n")
    Invoke-Case -Name '--since 10m 相对窗' -Exe $Logx -Expect 0 `
        -CliArgs @('--since', '10m', '--json', $logxRecent) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and $o.result.matched -eq 1 -and
                $msgs[0] -eq 'recent-in-window'
        }

    Invoke-Case -Name '-f --idle-timeout 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match "`tinfo`tstarted" -and $r.StdOut -match "`terror`tconnection refused" }

    Invoke-Case -Name '--json -f JSONL 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -lt 2) { return $false }
            $o1 = $lines[0] | ConvertFrom-Json
            $o2 = $lines[1] | ConvertFrom-Json
            $o1.ok -eq $true -and $o2.ok -eq $true -and
                $o1.tool -eq 'logx' -and $o1.version -eq '0.19.0' -and
                $o2.version -eq '0.19.0' -and
                @($o1.result.events).Count -eq 1 -and @($o2.result.events).Count -eq 1
        }

    Invoke-Case -Name '--json -f --regex 每行带 regex' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '--idle-timeout', '500ms', '--regex', '^(started|retrying)$', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -ne 2) { return $false }
            $o1 = $lines[0] | ConvertFrom-Json
            $o2 = $lines[1] | ConvertFrom-Json
            $o1.ok -eq $true -and $o2.ok -eq $true -and
                $o1.result.regex -eq '^(started|retrying)$' -and $o2.result.regex -eq '^(started|retrying)$' -and
                $o1.result.matched -eq 1 -and $o2.result.matched -eq 2 -and
                @($o1.result.events)[0].message -eq 'started' -and @($o2.result.events)[0].message -eq 'retrying'
        }

    Invoke-Case -Name '目录递归 --json' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', $LogxDir) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $evPaths = @($o.result.events | ForEach-Object { $_.path })
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and $o.result.matched -gt 0 -and
                ($evPaths | Where-Object { $_ -like '*app.log' }).Count -ge 1
        }

    Invoke-Case -Name '-f stdin EOF 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '-') `
        -StdIn @('2026-07-27T17:10:00Z INFO started') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match "`tinfo`tstarted" }

    # 合成两行：第二行末尾有一个空格。不读真实日志。
    $logxContDir = Join-Path ([System.IO.Path]::GetTempPath()) 'xutils-logx-smoke'
    New-Item -ItemType Directory -Force -Path $logxContDir | Out-Null
    $logxCont = Join-Path $logxContDir 'continuation-trail.log'
    $logxContBody = "2026-10-24T00:00:00Z INFO parent`n    child "
    [System.IO.File]::WriteAllText($logxCont, $logxContBody)

    Invoke-Case -Name '续行 message 保留尾部空白' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', $logxCont) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $child = @($o.result.events)[1]
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and
                @($o.result.events)[0].message -eq 'parent' -and
                $child.message -eq '    child ' -and $child.raw -eq '    child ' -and
                $child.message.EndsWith(' ')
        }

    Invoke-Case -Name '续行尾空格 --regex 命中 1' -Exe $Logx -Expect 0 `
        -CliArgs @('--regex', ' $', '--json', $logxCont) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and $o.result.regex -eq ' $' -and
                $o.result.matched -eq 1 -and @($o.result.events).Count -eq 1 -and
                @($o.result.events)[0].message -eq '    child '
        }

    Invoke-Case -Name '续行尾空格 --json -f 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '--idle-timeout', '500ms', '--regex', ' $', $logxCont) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -ne 1) { return $false }
            $o = $lines[0] | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.19.0' -and
                $o.result.matched -eq 1 -and $o.result.regex -eq ' $' -and
                @($o.result.events)[0].message -eq '    child '
        }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
