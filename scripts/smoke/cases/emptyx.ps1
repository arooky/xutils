# ---------------------------------------------------------------- emptyx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 emptyx 最小用例，不改已发布工具行为。

if ($needEmptyx) {
    Write-Section 'emptyx'

    Invoke-Case -Name '--version 输出' -Exe $Emptyx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'emptyx 0.5.2' }

    Invoke-Case -Name '--help 含示例与退出码层次' -Exe $Emptyx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r)
            $s = $r.StdOut
            $s.Contains('emptyx --kind file .') -and
                $s.Contains('emptyx --kind dir --exclude build .') -and
                $s.Contains('emptyx --json --kind file .') -and
                $s.Contains('emptyx --max-depth 0 .') -and
                $s.Contains('emptyx -q --kind dir .') -and
                $s.Contains('emptyx -0 --kind file .') -and
                $s.Contains('-0, --zero') -and $s.Contains('NUL') -and
                $s.Contains('没有找到空项仍算成功') -and
                $s.Contains('扫描成功（含 0 条空项）') -and
                $s.Contains('docs/tools/emptyx.md') -and
                (-not $s.Contains('--remove'))
        }

    Invoke-Case -Name 'tree 夹具无空项' -Exe $Emptyx -Expect 0 `
        -CliArgs @($Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name '--json tree ok=true items 空' -Exe $Emptyx -Expect 0 `
        -CliArgs @('--json', $Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'emptyx' -and $o.command -eq 'emptyx' -and
                $o.version -eq '0.5.2' -and $null -eq $o.error -and
                $o.result.empty_files -eq 0 -and $o.result.empty_dirs -eq 0 -and
                @($o.result.items).Count -eq 0
        }

    Invoke-Case -Name '--zero 零命中写零字节' -Exe $Emptyx -Expect 0 -UseArgumentList `
        -CliArgs @('--zero', $Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Length -eq 0 }

    Invoke-Case -Name '--zero 与 --json 互斥' -Exe $Emptyx -Expect 2 `
        -CliArgs @('--zero', '--json', $Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -ceq 'usage_error' -and
                $r.StdErr.Contains('--json') -and $r.StdErr.Contains('--zero')
        }

    $emptyxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("emptyx-smoke-" + [guid]::NewGuid().ToString('N'))
    try {
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'empty') -Force)
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'sub') -Force)
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'full') -Force)
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'build\empty-cache') -Force)
        [System.IO.File]::WriteAllBytes((Join-Path $emptyxTmp 'z.txt'), @())
        [System.IO.File]::WriteAllBytes((Join-Path (Join-Path $emptyxTmp 'sub') 'inner.txt'), @())
        [System.IO.File]::WriteAllBytes((Join-Path (Join-Path $emptyxTmp 'build') 'empty.txt'), @())
        [System.IO.File]::WriteAllBytes((Join-Path $emptyxTmp 'n.txt'), [byte[]](0x78))
        [System.IO.File]::WriteAllBytes((Join-Path (Join-Path $emptyxTmp 'full') 'f.txt'), [byte[]](0x78))
        Invoke-Case -Name '-0 完整路径，逐项 NUL 终止' -Exe $Emptyx -Expect 0 -UseArgumentList `
            -CliArgs @('-0', '--kind', 'file', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $paths = @(
                    (Join-Path $emptyxTmp 'build/empty.txt')
                    (Join-Path $emptyxTmp 'sub/inner.txt')
                    (Join-Path $emptyxTmp 'z.txt')
                )
                $want = ($paths -join "`0") + "`0"
                $r.StdOut.Equals($want, [StringComparison]::Ordinal) -and $r.StdErr.Length -eq 0
            }
        Invoke-Case -Name '临时树：空文件、空目录与非空项' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.empty_files -eq 3 -and $o.result.empty_dirs -eq 2 -and
                    @($paths | Where-Object { $_ -match 'z\.txt$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'sub/inner\.txt$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'build/empty\.txt$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'build/empty-cache$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'n\.txt$' -or $_ -match 'full/' }).Count -eq 0
            }
        Invoke-Case -Name '--json --max-depth 0 仅顶层' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '--max-depth', '0', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $bases = @($o.result.items | ForEach-Object { [IO.Path]::GetFileName($_.path) })
                $o.ok -eq $true -and $o.result.max_depth -eq 0 -and
                    $o.result.empty_files -eq 1 -and $o.result.empty_dirs -eq 1 -and
                    $bases -contains 'z.txt' -and $bases -contains 'empty' -and
                    $bases -notcontains 'inner.txt' -and $bases -notcontains 'empty.txt'
            }
        Invoke-Case -Name '--kind file 只列空文件' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '--kind', 'file', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.empty_files -eq 3 -and $o.result.empty_dirs -eq 0 -and
                    @($o.result.items).Count -eq 3
            }
        Invoke-Case -Name '--kind dir 只列空目录' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '--kind', 'dir', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.empty_files -eq 0 -and $o.result.empty_dirs -eq 2 -and
                    @($o.result.items).Count -eq 2 -and
                    @($o.result.items | Where-Object { $_.kind -ne 'dir' }).Count -eq 0 -and
                    @($paths | Where-Object { $_ -match 'build/empty-cache$' }).Count -eq 1
            }
        Invoke-Case -Name '代表任务：空目录并排除 build' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--kind', 'dir', '--exclude', 'build', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut.TrimEnd() -split "`r?`n" | Where-Object { $_ })
                $lines.Count -eq 1 -and $lines[0] -match '^dir\t.*empty$' -and
                    ($r.StdOut -notmatch 'empty-cache')
            }
        Invoke-Case -Name '代表任务：人类轨列出零字节文件' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--kind', 'file', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut.TrimEnd() -split "`r?`n" | Where-Object { $_ })
                $lines.Count -eq 3 -and
                    @($lines | Where-Object { $_ -match '^file\t' }).Count -eq 3 -and
                    ($r.StdOut -match 'z\.txt') -and ($r.StdOut -match 'inner\.txt')
            }
    }
    finally {
        if (Test-Path -LiteralPath $emptyxTmp) {
            Remove-Item -LiteralPath $emptyxTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $emptyxFollowTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("emptyx-smoke-follow-" + [guid]::NewGuid().ToString('N'))
    $emptyxFollowTree = Join-Path $emptyxFollowTmp 'tree'
    $emptyxFollowReal = Join-Path $emptyxFollowTree 'real'
    $emptyxFollowLink = Join-Path $emptyxFollowTree 'via-link'
    New-Item -ItemType Directory -Path $emptyxFollowReal | Out-Null
    try {
        [System.IO.File]::WriteAllBytes((Join-Path $emptyxFollowReal 'z.txt'), @())
        $linkOk = $false
        try {
            $linkType = if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }
            [void](New-Item -ItemType $linkType -Path $emptyxFollowLink -Target $emptyxFollowReal)
            $linkOk = Test-Path -LiteralPath $emptyxFollowLink
        } catch {
            $linkOk = $false
        }
        $followReq = $Emptyx
        $followSkip = $EmptyxSkipReason
        if ($Emptyx -and -not $linkOk) {
            $followReq = Join-Path $emptyxFollowTmp '__no_junction__'
            $followSkip = '无法创建目录链接，emptyx -L 用例跳过'
        }

        $linkRoot = $emptyxFollowLink + [IO.Path]::DirectorySeparatorChar
        Invoke-Case -Name '尾分隔符不能绕过默认跳过链接' -Exe $Emptyx -Expect 0 -UseArgumentList `
            -CliArgs @('-0', $linkRoot) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Length -eq 0 }

        Invoke-Case -Name '-L --zero -q 进入带尾分隔符的链接根' -Exe $Emptyx -Expect 0 -UseArgumentList `
            -CliArgs @('-L', '--zero', '-q', $linkRoot) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $want = (Join-Path $emptyxFollowLink 'z.txt') + "`0"
                $r.StdOut.Equals($want, [StringComparison]::Ordinal) -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '-L --json 进入目录链接' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '-L', $emptyxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $bases = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.follow -eq $true -and
                    @($bases | Where-Object { $_ -match 'via-link/z\.txt$' }).Count -ge 1
            }

        Invoke-Case -Name '缺省不进入目录链接' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', $emptyxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $bases = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.follow -eq $false -and
                    @($bases | Where-Object { $_ -match 'via-link/' }).Count -eq 0
            }
    }
    finally {
        $linkItem = Get-Item -LiteralPath $emptyxFollowLink -Force -ErrorAction SilentlyContinue
        if ($linkItem) {
            if (-not ($linkItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "emptyx 临时链接被替换为普通路径，保留现场：$emptyxFollowLink"
            }
            Remove-Item -LiteralPath $emptyxFollowLink -Force
        }
        if (Test-Path -LiteralPath $emptyxFollowTmp) {
            $resolvedTmp = (Resolve-Path -LiteralPath $emptyxFollowTmp).Path
            if ($resolvedTmp -ne [IO.Path]::GetFullPath($emptyxFollowTmp) -or
                ((Get-Item -LiteralPath $resolvedTmp -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "emptyx 临时根路径归属变化，保留现场：$emptyxFollowTmp"
            }
            Remove-Item -LiteralPath $emptyxFollowTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
