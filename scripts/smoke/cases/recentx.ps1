# ---------------------------------------------------------------- recentx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 recentx 最小用例，不改已发布工具行为。

if ($needRecentx) {
    Write-Section 'recentx'

    Invoke-Case -Name '--version 输出' -Exe $Recentx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'recentx 0.7.1' }

    Invoke-Case -Name '--help 含示例' -Exe $Recentx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'recentx samples/fixtures/tree' -and $r.StdOut -match 'recentx --json --top 3 samples/fixtures/tree' -and $r.StdOut -match 'recentx --max-depth 1 samples/fixtures/tree' -and $r.StdOut -match 'recentx --exclude build samples/fixtures/tree' -and $r.StdOut -match 'recentx --group samples/fixtures/tree' -and $r.StdOut -match 'recentx --time atime samples/fixtures/tree' -and $r.StdOut -match 'recentx --group-by extension samples/fixtures/tree' -and $r.StdOut -match 'recentx --group-by directory samples/fixtures/tree' -and $r.StdOut.Contains('recentx --zero --top 3 samples/fixtures/tree') }

    Invoke-Case -Name 'tree 夹具列出文件' -Exe $Recentx -Expect 0 `
        -CliArgs @($Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut -match "`t" -and $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json --top 3 tree ok=true' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--top', '3', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'recentx' -and $o.command -eq 'recentx' -and
                $o.version -eq '0.7.1' -and $null -eq $o.error -and
                $o.result.top -eq 3 -and @($o.result.files).Count -eq 3 -and
                $o.result.count -eq @($o.result.files).Count -and
                $o.result.group -eq $false -and $null -eq $o.result.groups -and
                $o.result.time_field -eq 'mtime'
        }

    Invoke-Case -Name '--zero 保留前三项完整路径及末尾 NUL' -Exe $Recentx -Expect 0 `
        -CliArgs @('--zero', '--top', '3', $Tree) -UseArgumentList `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $json = & $Recentx --json --top 3 $Tree | ConvertFrom-Json
            $paths = @($json.result.files.path)
            $LASTEXITCODE -eq 0 -and $json.ok -and $paths.Count -eq 3 -and
                $r.StdErr -ceq '' -and $r.StdOut.Equals(($paths -join "`0") + "`0", [StringComparison]::Ordinal)
        }

    Invoke-Case -Name '-0 与分组冲突退出 2' -Exe $Recentx -Expect 2 `
        -CliArgs @('-0', '--group', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr -match '--zero' }

    Invoke-Case -Name '按日期范围筛选且保留排他边界' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--since', '2026-12-01', '--until', '2026-12-12', '--type', 'file', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -and $r.StdOut -match '"since":\s*"2026-12-01T00:00:00' -and $r.StdOut -match '"until":\s*"2026-12-13T00:00:00'
        }

    Invoke-Case -Name '拒绝反向时间段' -Exe $Recentx -Expect 3 `
        -CliArgs @('--since', '12:00', '--until', '09:00', '--json', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).error.code -ceq 'invalid_time_range' }

    Invoke-Case -Name '--max-depth 1 不含深层文件' -Exe $Recentx -Expect 0 `
        -CliArgs @('--max-depth', '1', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $r.StdOut -match 'main\.cpp' -and $r.StdOut -notmatch 'parser\.cpp' -and $r.StdOut -notmatch 'lexer'
        }

    Invoke-Case -Name '--group 两层目录分块' -Exe $Recentx -Expect 0 `
        -CliArgs @('--group', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $slash = $r.StdOut.Replace('\', '/')
            $slash -match '/src' -and $slash -match '/docs' -and $r.StdOut -match "`t"
        }

    Invoke-Case -Name '--json --group 不含 group_by' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--group', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $g0 = @($o.result.groups)[0]
            $o.ok -eq $true -and $o.result.group -eq $true -and
                $o.result.PSObject.Properties.Name -notcontains 'group_by' -and
                @($o.result.groups).Count -ge 1 -and
                $g0.PSObject.Properties.Name -contains 'dir' -and
                $g0.PSObject.Properties.Name -notcontains 'extension'
        }

    Invoke-Case -Name '--group-by directory 人类轨同 --group' -Exe $Recentx -Expect 0 `
        -CliArgs @('--group-by', 'directory', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $legacy = @(& $Recentx --group $Tree 2>$null) -join "`n"
            ($r.StdOut.TrimEnd() -replace "`r", '') -eq ($legacy.TrimEnd() -replace "`r", '')
        }

    Invoke-Case -Name '--json --group-by directory 含 group_by' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--group-by', 'directory', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.group_by -eq 'directory' -and $o.result.group -eq $true -and
                $null -ne @($o.result.groups)[0].dir
        }

    Invoke-Case -Name '--group-by extension 按扩展名分块' -Exe $Recentx -Expect 0 `
        -CliArgs @('--group-by', 'extension', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut
            $hasSrc = $text -match '(?m)^\.cpp$' -or $text -match '(?m)^\.hpp$'
            $hasSrc -and $text -match '(?m)^\.gz$' -and $text -match 'app\.tar\.gz' -and $text -match "`t" -and $text -match '[\\/]app\.tar\.gz'
        }

    Invoke-Case -Name '--group-by extension -q 保留标题与完整路径' -Exe $Recentx -Expect 0 `
        -CliArgs @('-q', '--group-by', 'extension', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $r.StdOut -notmatch "`t" -and $r.StdOut -match '(?m)^\.md$' -and $r.StdOut -match '[\\/]README\.md'
        }

    Invoke-Case -Name '--json --group-by extension --top 1 全局截断' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--group-by', 'extension', '--top', '1', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $g0 = @($o.result.groups)[0]
            $o.ok -eq $true -and $o.result.group_by -eq 'extension' -and
                $o.result.count -eq 1 -and @($o.result.groups).Count -eq 1 -and
                @($o.result.files).Count -eq 1 -and @($g0.files).Count -eq 1 -and
                $g0.PSObject.Properties.Name -notcontains 'dir' -and
                $null -ne $g0.extension
        }

    Invoke-Case -Name '--group-by 缺值退出 2' -Exe $Recentx -Expect 2 `
        -CliArgs @('--group-by') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason

    Invoke-Case -Name '--group-by 未知值退出 3' -Exe $Recentx -Expect 3 `
        -CliArgs @('--json', '--group-by', 'nope', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_group_by'
        }

    Invoke-Case -Name '--group=false 与 --group-by 冲突退出 2' -Exe $Recentx -Expect 2 `
        -CliArgs @('--json', '--group=false', '--group-by', 'extension', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'usage_error'
        }

    Invoke-Case -Name '--top 非整数按输入无效退出 3' -Exe $Recentx -Expect 3 `
        -CliArgs @('--json', '--top', 'abc', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $o = $r.StdOut | ConvertFrom-Json; $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_top' }

    Invoke-Case -Name '缺失路径退出 4' -Exe $Recentx -Expect 4 `
        -CliArgs @('no-such-recentx-path') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason

    $mtimeEqName = '--time mtime 与缺省一致'
    $mtimeEqCmd = 'recentx --time mtime <tree>'
    if (-not $Recentx -or -not (Test-Path -LiteralPath $Recentx)) {
        $script:Results.Add([pscustomobject]@{
            Name = $mtimeEqName; Command = $mtimeEqCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $RecentxSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $defOut = @(& $Recentx $Tree 2>$script:StdErrFile)
        $defCode = $LASTEXITCODE
        $mtimeOut = @(& $Recentx --time mtime $Tree 2>$script:StdErrFile)
        $mtimeCode = $LASTEXITCODE
        $defText = ($defOut -join "`n")
        $mtimeText = ($mtimeOut -join "`n")
        $ok = ($defCode -eq 0 -and $mtimeCode -eq 0 -and $defText -eq $mtimeText)
        $script:Results.Add([pscustomobject]@{
            Name = $mtimeEqName; Command = $mtimeEqCmd; Expected = '0'
            Actual = "$defCode/$mtimeCode"; Status = $(if ($ok) { 'PASS' } else { 'FAIL' }); Summary = ''
            Note = $(if ($ok) { '' } else { '缺省 stdout 与 --time mtime 不一致' })
            StdOut = $mtimeText; StdErr = ''
        })
    }

    $atimeDir = Join-Path ([System.IO.Path]::GetTempPath()) ('recentx-atime-' + [guid]::NewGuid().ToString('N'))
    $atimeReady = $false
    $oldA = Join-Path $atimeDir 'old-atime.txt'
    $newA = Join-Path $atimeDir 'new-atime.txt'
    try {
        New-Item -ItemType Directory -Path $atimeDir -Force | Out-Null
        $oldA = Join-Path $atimeDir 'old-atime.txt'
        $newA = Join-Path $atimeDir 'new-atime.txt'
        Set-Content -LiteralPath $oldA -Value 'old' -Encoding utf8NoBOM
        Set-Content -LiteralPath $newA -Value 'new' -Encoding utf8NoBOM
        $now = [datetime]::UtcNow
        [System.IO.File]::SetLastWriteTimeUtc($oldA, $now.AddSeconds(-2))
        [System.IO.File]::SetLastAccessTimeUtc($oldA, $now.AddSeconds(-10))
        [System.IO.File]::SetLastWriteTimeUtc($newA, $now.AddSeconds(-10))
        [System.IO.File]::SetLastAccessTimeUtc($newA, $now.AddSeconds(-2))
        $ra = [System.IO.File]::GetLastAccessTimeUtc($newA)
        $rb = [System.IO.File]::GetLastAccessTimeUtc($oldA)
        if ($ra -gt $rb.AddSeconds(2)) { $atimeReady = $true }
    }
    catch {
        $atimeReady = $false
    }
    $atimeRequire = $Recentx
    $atimeSkip = $RecentxSkipReason
    if ($Recentx -and (Test-Path -LiteralPath $Recentx)) {
        if ($atimeReady) {
            $atimeRequire = $atimeDir
            $atimeSkip = ''
        }
        else {
            $atimeRequire = Join-Path $atimeDir 'atime-not-sticky'
            $atimeSkip = '无法造出可区分的 atime（LastAccessTime 可能被策略关闭），用例跳过'
        }
    }
    try {
        Invoke-Case -Name '--time atime 按访问时间排序' -Exe $Recentx -Expect 0 `
            -CliArgs @('--time', 'atime', $atimeDir) `
            -RequiresPath $atimeRequire -SkipReason $atimeSkip `
            -Validate { param($r)
                $first = (($r.StdOut -split "`n") | Where-Object { $_.Trim() -ne '' } | Select-Object -First 1)
                $first -match 'new-atime\.txt'
            }
    }
    finally {
        # 仅回收本段刚创建且不含链接的两个合成文件与目录。
        if (Test-Path -LiteralPath $oldA) { Remove-Item -LiteralPath $oldA -Force }
        if (Test-Path -LiteralPath $newA) { Remove-Item -LiteralPath $newA -Force }
        if (Test-Path -LiteralPath $atimeDir) { Remove-Item -LiteralPath $atimeDir }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
