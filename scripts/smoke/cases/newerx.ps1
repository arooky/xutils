# ---------------------------------------------------------------- newerx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 newerx 最小用例，不改已发布工具行为。
# 与 diffline / kvx 抢本文件时后合并者 rebase。mtime 是 I/O：容差用例用临时文件设定 LastWriteTimeUtc。

if ($needNewerx) {
    Write-Section 'newerx'

    $newerxFirst = Join-Path $Tree 'src\main.cpp'
    $newerxSecond = Join-Path $Tree 'docs\README.md'

    Invoke-Case -Name '--version 输出' -Exe $Newerx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'newerx 0.5.2' }

    Invoke-Case -Name '同一文件 mtime 相同' -Exe $Newerx -Expect 1 `
        -CliArgs @($newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r) $r.StdOut -match 'newer\s+equal' }

    Invoke-Case -Name '--json 两文件比较形状' -Exe $Newerx -Expect @(0, 1) `
        -CliArgs @('--json', $newerxFirst, $newerxSecond) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.tool -eq 'newerx' -and $o.version -eq '0.5.2' -and
                $o.command -eq 'newerx' -and $null -ne $o.result -and
                $o.result.newer -in @('first', 'second', 'equal')
        }

    Invoke-Case -Name '路径不存在' -Exe $Newerx -Expect 4 `
        -CliArgs @($newerxFirst, 'no-such-newerx-file.txt') `
        -RequiresPath $newerxFirst

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Newerx -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-Case -Name '非法 duration' -Exe $Newerx -Expect 3 `
        -CliArgs @('--json', '--tolerance', 'notaduration', $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '单段超大 duration' -Exe $Newerx -Expect 3 `
        -CliArgs @('--json', '--tolerance', ('9' * 300 + 's'), $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '累计溢出 duration' -Exe $Newerx -Expect 3 `
        -CliArgs @('--json', '--tolerance', '600000000000s600000000000s', $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '同一文件加 --tolerance 1s' -Exe $Newerx -Expect 1 `
        -CliArgs @('--tolerance', '1s', $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r) $r.StdOut -match 'newer\s+equal' }

    $newerxDirSrc = Join-Path $Tree 'src'
    $newerxDirDocs = Join-Path $Tree 'docs'
    Invoke-Case -Name '两目录比较节点 mtime' -Exe $Newerx -Expect @(0, 1) `
        -CliArgs @($newerxDirSrc, $newerxDirDocs) `
        -RequiresPath $newerxDirSrc `
        -Validate { param($r) $r.StdOut -match 'newer\s+(first|second|equal)' }

    $newerxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("newerx-smoke-" + [guid]::NewGuid().ToString('N'))
    try {
        [void](New-Item -ItemType Directory -Path $newerxTmp -Force)
        $newerxA = Join-Path $newerxTmp 'a.txt'
        $newerxB = Join-Path $newerxTmp 'b.txt'
        Set-Content -LiteralPath $newerxA -Value 'a' -Encoding utf8
        Set-Content -LiteralPath $newerxB -Value 'b' -Encoding utf8
        $baseUtc = [datetime]::new(2026, 9, 17, 5, 0, 0, [datetimekind]::Utc)
        [System.IO.File]::SetLastWriteTimeUtc($newerxB, $baseUtc)
        [System.IO.File]::SetLastWriteTimeUtc($newerxA, $baseUtc.AddMilliseconds(200))
        Invoke-Case -Name '200ms 间隔落入 --tolerance 1s' -Exe $Newerx -Expect 1 `
            -CliArgs @('--json', '--tolerance', '1s', $newerxA, $newerxB) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.result.newer -eq 'equal' -and $o.error.code -eq 'equal'
            }
    }
    finally {
        if (Test-Path -LiteralPath $newerxTmp) {
            Remove-Item -LiteralPath $newerxTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $newerxRec = Join-Path ([System.IO.Path]::GetTempPath()) ("newerx-rec-" + [guid]::NewGuid().ToString('N'))
    try {
        $newerxLeft = Join-Path $newerxRec 'left'
        $newerxRight = Join-Path $newerxRec 'right'
        $newerxNest = Join-Path $newerxLeft 'sub\nest'
        New-Item -ItemType Directory -Path $newerxNest -Force | Out-Null
        New-Item -ItemType Directory -Path $newerxRight -Force | Out-Null
        $newerxDeep = Join-Path $newerxNest 'winner.txt'
        $newerxOld = Join-Path $newerxLeft 'old.txt'
        Set-Content -LiteralPath $newerxDeep -Value 'new' -Encoding utf8
        Set-Content -LiteralPath $newerxOld -Value 'old' -Encoding utf8
        $newerxOldUtc = [datetime]::new(2026, 1, 1, 0, 0, 0, [datetimekind]::Utc)
        $newerxNewUtc = [datetime]::new(2026, 6, 1, 12, 0, 0, [datetimekind]::Utc)
        foreach ($newerxPath in @($newerxLeft, (Join-Path $newerxLeft 'sub'), $newerxNest, $newerxRight, $newerxOld)) {
            if ((Get-Item -LiteralPath $newerxPath).PSIsContainer) {
                [System.IO.Directory]::SetLastWriteTimeUtc($newerxPath, $newerxOldUtc)
            }
            else {
                [System.IO.File]::SetLastWriteTimeUtc($newerxPath, $newerxOldUtc)
            }
        }
        [System.IO.File]::SetLastWriteTimeUtc($newerxDeep, $newerxNewUtc)
        $newerxActual = [System.IO.File]::GetLastWriteTimeUtc($newerxDeep)
        $newerxMtimeText = $newerxActual.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffff'Z'", [cultureinfo]::InvariantCulture)
        $newerxEvidence = [System.IO.Path]::GetFullPath($newerxDeep)
        $newerxRightFull = [System.IO.Path]::GetFullPath($newerxRight)
        Invoke-Case -Name '--recursive 深层文件决定赢家与证据' -Exe $Newerx -Expect 0 `
            -CliArgs @('--json', '--recursive', $newerxLeft, $newerxRight) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                # ConvertFrom-Json 会把 ISO 时间收成 DateTime，再按契约格式化回 UTC 字符串比较。
                $gotMtime = $o.result.first_mtime
                if ($gotMtime -is [datetime]) {
                    $gotMtime = $gotMtime.ToUniversalTime().ToString(
                        "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffff'Z'",
                        [cultureinfo]::InvariantCulture)
                }
                $o.version -eq '0.5.2' -and $o.ok -eq $true -and $o.result.newer -eq 'first' -and
                    $gotMtime -eq $newerxMtimeText -and
                    $o.result.first_evidence_path -eq $newerxEvidence -and
                    $o.result.second_evidence_path -eq $newerxRightFull
            }
    }
    finally {
        if (Test-Path -LiteralPath $newerxRec) {
            Remove-Item -LiteralPath $newerxRec -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
