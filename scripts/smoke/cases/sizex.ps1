# ---------------------------------------------------------------- sizex 用例

if ($needSizex) {
    Write-Section 'sizex'

    # --version/--help 冒烟（conventions §11.2 发布检查清单）
    Invoke-Case -Name '--version 输出' -Exe $Sizex -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'sizex 0.9.3' }

    Invoke-Case -Name '--help 含示例' -Exe $Sizex -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' }

    Invoke-Case -Name '默认人类轨汇总' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            # 人类轨每行 <size><TAB><path>（文档 §2.4）：至少一行含 TAB 且以 TAB 后接顶层路径结尾
            # @() 包裹：StrictMode 3 下单行结果无 .Count 属性
            @($r.StdOut -split "`n" | Where-Object { $_ -match "`t" }).Count -ge 1 -and
                $r.StdOut.TrimEnd().EndsWith("`t$Tree")
        }

    Invoke-Case -Name '--max-depth 1 子目录小计' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree, '--max-depth', '1') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r) @($r.StdOut -split "`n" | Where-Object { $_ }).Count -gt 1 }

    Invoke-Case -Name '--exclude build 子目录不可见' -Exe $Sizex -Expect 0 `
        -CliArgs @('--exclude', 'build', '--max-depth', '1', $Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            # v0.2：命中排除的子目录不下钻、不出现在 --max-depth 展开行中
            $r.StdOut -notmatch [regex]::Escape((Join-Path $Tree 'build')) -and
                $r.StdOut -match [regex]::Escape((Join-Path $Tree 'src'))
        }

    Invoke-Case -Name '--sort 降序' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree, '--sort') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    Invoke-Case -Name '--json envelope' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree, '--json') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'sizex' -and $o.command -eq 'sizex' -and
                $null -ne $o.result.paths -and $o.result.paths.Count -ge 1
        }

    Invoke-Case -Name '顶层路径不存在' -Exe $Sizex -Expect 4 `
        -CliArgs @(Join-Path $Fixtures 'no-such-dir') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    Invoke-Case -Name '--max-depth 负值（用法错误）' -Exe $Sizex -Expect 2 `
        -CliArgs @('--max-depth', '-1', $Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    Invoke-Case -Name '空路径（输入无效）' -Exe $Sizex -Expect 3 `
        -CliArgs @('') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    # v0.3：--allocated 普通文件（文档 §5.2）；断言 TAB 分隔且 size 为正整数，不写死簇大小
    $SizexPlainFile = Join-Path $Tree 'src\main.cpp'
    Invoke-Case -Name '--allocated 普通文件' -Exe $Sizex -Expect 0 `
        -CliArgs @('--allocated', '--bytes', $SizexPlainFile) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $line = ($r.StdOut -split "`n" | Where-Object { $_ }) | Select-Object -First 1
            $parts = $line -split "`t", 2
            $parts.Count -eq 2 -and $parts[0] -match '^\d+$' -and [int64]$parts[0] -ge 0
        }

    # v0.4：能构造硬链接时 --dedupe-hardlinks 只计一次；造不出则 SKIP 并注明
    $SizexHlRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('xutils-sizex-v08-hl-' + [guid]::NewGuid().ToString('N'))
    $SizexHlLink = Join-Path $SizexHlRoot 'b.txt'
    $SizexHlReady = $false
    if ($Sizex -and (Test-Path -LiteralPath $Sizex)) {
        try {
            New-Item -ItemType Directory -Path $SizexHlRoot | Out-Null
            $hlA = Join-Path $SizexHlRoot 'a.txt'
            [System.IO.File]::WriteAllBytes($hlA, [Text.Encoding]::ASCII.GetBytes('hello-hardlink'))
            New-Item -ItemType HardLink -Path $SizexHlLink -Target $hlA -ErrorAction Stop | Out-Null
            $SizexHlReady = Test-Path -LiteralPath $SizexHlLink
        } catch {
            $SizexHlReady = $false
        }
    }
    $SizexHlRequires = if ($SizexHlReady) { $Sizex } else { $SizexHlLink }
    $SizexHlSkip = if ($Sizex -and (Test-Path -LiteralPath $Sizex) -and -not $SizexHlReady) {
        '文件系统不支持硬链接，跳过 --dedupe-hardlinks 冒烟'
    } else {
        $SizexSkipReason
    }
    Invoke-Case -Name '--dedupe-hardlinks 硬链接只计一次' -Exe $Sizex -Expect 0 `
        -CliArgs @('--dedupe-hardlinks', '--bytes', $SizexHlRoot) `
        -RequiresPath $SizexHlRequires -SkipReason $SizexHlSkip `
        -Validate { param($r)
            $line = ($r.StdOut -split "`n" | Where-Object { $_ }) | Select-Object -First 1
            $parts = $line -split "`t", 2
            $parts.Count -eq 2 -and $parts[0] -eq '14'
        }
    Invoke-Case -Name '--dedupe-hardlinks --json hardlinks_deduped' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--dedupe-hardlinks', $SizexHlRoot) `
        -RequiresPath $SizexHlRequires -SkipReason $SizexHlSkip `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.9.3' -and
                $o.result.paths[0].bytes -eq 14 -and $o.result.paths[0].files -eq 2 -and
                $o.result.paths[0].hardlinks_deduped -eq 1
        }

    Invoke-Case -Name 'stdin - 合成一份汇总' -Exe $Sizex -Expect 0 `
        -CliArgs @('-') -StdIn @($Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $line = ($r.StdOut -split "`n" | Where-Object { $_ }) | Select-Object -First 1
            $line -match "`t" -and $line.TrimEnd().EndsWith("`t$Tree")
        }

    Invoke-Case -Name '清单排序保留重复项并汇总为一份 JSON' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--sort', '-') -StdIn @($SizexPlainFile, $Tree, $SizexPlainFile) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $paths = $o.result.paths
            $o.ok -eq $true -and $paths.Count -eq 3 -and
                $paths[0].path -eq $Tree -and $paths[0].bytes -gt $paths[1].bytes -and
                $paths[1].path -eq $SizexPlainFile -and $paths[2].path -eq $SizexPlainFile -and
                $paths[1].bytes -eq $paths[2].bytes
        }

    Invoke-Case -Name '清单末项不存在时整批失败' -Exe $Sizex -Expect 4 `
        -CliArgs @('--json', '-') -StdIn @($Tree, (Join-Path $Fixtures 'no-such-dir')) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'not_found'
        }

    Invoke-Case -Name '--jobs 2 对本仓小树' -Exe $Sizex -Expect 0 `
        -CliArgs @('--jobs', '2', $Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            @($r.StdOut -split "`n" | Where-Object { $_ -match "`t" }).Count -ge 1 -and
                $r.StdOut.TrimEnd().EndsWith("`t$Tree")
        }
    # v0.8：独占临时目录，不覆盖其他任务；精确统计与榜单共用本次遍历。
    $SizexTopRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('xutils-sizex-v08-top-' + [guid]::NewGuid().ToString('N'))
    $SizexTopDeep = Join-Path $SizexTopRoot 'sub/deep'
    $SizexTopEmpty = Join-Path $SizexTopRoot 'empty'
    $SizexTopLarge = Join-Path $SizexTopDeep 'large.bin'
    $SizexTopSmall = Join-Path $SizexTopRoot 'small.bin'
    $SizexTopZero = Join-Path $SizexTopRoot '中文 空格.bin'
    New-Item -ItemType Directory -Path $SizexTopDeep, $SizexTopEmpty | Out-Null
    [IO.File]::WriteAllBytes($SizexTopLarge, [byte[]]::new(8192))
    [IO.File]::WriteAllBytes($SizexTopSmall, [byte[]]::new(64))
    [IO.File]::WriteAllBytes($SizexTopZero, [byte[]]::new(0))

    Invoke-Case -Name '--top-files 深层查找不受 max-depth 限制' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '2', '--max-depth', '0', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $p = $o.result.paths[0]
            $o.ok -and $o.version -eq '0.9.3' -and $p.bytes -eq 8256 -and $p.files -eq 3 -and
                $p.children.Count -eq 0 -and $p.top_files.limit -eq 2 -and $p.top_files.rank_by -eq 'bytes' -and
                $p.top_files.entries.Count -eq 2 -and $p.top_files.entries[0].path -eq $SizexTopLarge -and
                $p.top_files.entries[0].bytes -eq 8192 -and $p.top_files.entries[1].path -eq $SizexTopSmall -and
                $p.top_files.entries[1].bytes -eq 64 -and $r.StdErr -eq ''
        }

    Invoke-Case -Name '--top-files N大于文件数保留零字节中文路径' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '10000', '--jobs', '4', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.bytes -eq 8256 -and $p.top_files.entries.Count -eq 3 -and
                $p.top_files.entries[2].path -eq $SizexTopZero -and $p.top_files.entries[2].bytes -eq 0
        }

    Invoke-Case -Name '--top-by allocated 单个模型含双指标' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '5', '--top-by', 'allocated', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $entries = @($p.top_files.entries)
            $p.top_files.rank_by -eq 'allocated' -and $entries.Count -eq 3 -and
                $entries[0].allocated_bytes -ge $entries[1].allocated_bytes -and
                $entries[1].allocated_bytes -ge $entries[2].allocated_bytes -and
                @($entries | Where-Object { $_.bytes -eq 8192 -and $_.path -eq $SizexTopLarge }).Count -eq 1
        }

    Invoke-Case -Name '--top-files 人类轨标明排序与双指标' -Exe $Sizex -Expect 0 `
        -CliArgs @('--top-files', '2', '--bytes', '--no-color', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "`n" | Where-Object { $_ })
            $lines[0].TrimEnd("`r").EndsWith("`t$SizexTopRoot") -and
                $r.StdOut -match '排序指标：bytes' -and $r.StdOut.Contains("bytes`tallocated_bytes`tpath") -and
                $r.StdOut -match '8192' -and $r.StdOut -notmatch "`e" -and $r.StdErr -eq ''
        }

    Invoke-Case -Name '--top-files quiet 只留旧顶层汇总' -Exe $Sizex -Expect 0 `
        -CliArgs @('--top-files', '2', '--max-depth', '2', '--bytes', '--quiet', '--verbose', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $r.StdOut.TrimEnd() -eq "8256`t$SizexTopRoot" -and $r.StdErr -eq ''
        }

    Invoke-Case -Name '--top-files JSON quiet 仍保留模型且子目录省略榜单' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '2', '--max-depth', '2', '--quiet', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.top_files.entries.Count -eq 2 -and $p.children.Count -gt 0 -and
                @($p.children | Where-Object { $_.PSObject.Properties.Name -contains 'top_files' }).Count -eq 0
        }

    Invoke-Case -Name '--top-files 空目录返回空数组' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '1', $SizexTopEmpty) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -and $o.result.paths[0].top_files.entries.Count -eq 0 -and $r.StdOut -match '"entries": \[\]'
        }

    Invoke-Case -Name '--top-files 顶层普通文件' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '1', $SizexTopSmall) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.bytes -eq 64 -and $p.top_files.entries.Count -eq 1 -and $p.top_files.entries[0].path -eq $SizexTopSmall
        }

    Invoke-Case -Name '未启用榜单 JSON 字段完全省略' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.bytes -eq 8256 -and $p.PSObject.Properties.Name -notcontains 'top_files'
        }

    foreach ($invalidTop in @('0', '-1', '10001', '999999999999999999999999999999')) {
        Invoke-Case -Name "--top-files 范围外 $invalidTop" -Exe $Sizex -Expect 3 `
            -CliArgs @('--json', '--top-files', $invalidTop, '-') `
            -RequiresPath $Sizex -SkipReason $SizexSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'invalid_input' -and $null -eq $o.result
            }
    }
    Invoke-Case -Name '--top-files 缺值' -Exe $Sizex -Expect 2 `
        -CliArgs @('--top-files') -RequiresPath $Sizex -SkipReason $SizexSkipReason
    Invoke-Case -Name '--top-files 非整数' -Exe $Sizex -Expect 2 `
        -CliArgs @('--json', '--top-files', '1.5', '-') -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $o.error.code -eq 'usage_error'
        }
    Invoke-Case -Name '--top-by 缺少 top-files' -Exe $Sizex -Expect 2 `
        -CliArgs @('--json', '--top-by', 'bytes', '-') -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $o.error.code -eq 'usage_error'
        }
    Invoke-Case -Name '--top-by 未知指标' -Exe $Sizex -Expect 3 `
        -CliArgs @('--json', '--top-files', '1', '--top-by', 'size', '-') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $o.error.code -eq 'invalid_input'
        }

    # 只删除本段明确创建的普通文件和空目录；未知额外内容使空目录删除失败并保留。
    foreach ($createdFile in @($SizexTopLarge, $SizexTopSmall, $SizexTopZero)) {
        [IO.File]::Delete($createdFile)
    }
    foreach ($createdDir in @($SizexTopDeep, (Join-Path $SizexTopRoot 'sub'), $SizexTopEmpty, $SizexTopRoot)) {
        [IO.Directory]::Delete($createdDir, $false)
    }
    if ($SizexHlReady) {
        [IO.File]::Delete($SizexHlLink)
        [IO.File]::Delete((Join-Path $SizexHlRoot 'a.txt'))
        [IO.Directory]::Delete($SizexHlRoot, $false)
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
