# ---------------------------------------------------------------- linex 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 linex 最小用例，不改已发布工具行为。

if ($needLinex) {
    Write-Section 'linex'

    $linexMain = Join-Path $Tree 'src\main.cpp'

    Invoke-Case -Name '--version 输出' -Exe $Linex -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'linex 0.7.1' }

    $linexList = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllBytes($linexList, [Text.Encoding]::UTF8.GetBytes("$linexMain`0$linexMain`0"))
        Invoke-Case -Name 'NUL 路径清单去重' -Exe $Linex -Expect 0 `
            -CliArgs @('--files0-from', $linexList, '--json') `
            -RequiresPath $linexMain `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.result.files -eq 1 -and $o.result.lines -eq 1
            }
    }
    finally { Remove-Item -LiteralPath $linexList -Force }

    Invoke-Case -Name '单文件行统计' -Exe $Linex -Expect 0 `
        -CliArgs @($linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r) $r.StdOut -match 'files\s+1' -and $r.StdOut -match 'lines\s+1' -and $r.StdOut -match 'nonempty\s+1' }

    Invoke-Case -Name '--json envelope' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'linex' -and $o.version -eq '0.7.1' -and
                $o.command -eq 'linex' -and $null -eq $o.error -and
                $o.result.files -eq 1 -and $o.result.lines -eq 1
        }

    Invoke-Case -Name '目录扩展名过滤' -Exe $Linex -Expect 0 `
        -CliArgs @('--extensions', 'md', '--json', $Tree) `
        -RequiresPath $Tree `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files -ge 2 -and $o.result.lines -ge 2
        }

    Invoke-Case -Name 'stdin --json -' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', '-') `
        -StdIn @('hello') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files -eq 1 -and $o.result.lines -eq 1 -and
                $o.result.items[0].path -eq '-'
        }

    Invoke-Case -Name '路径不存在' -Exe $Linex -Expect 4 `
        -CliArgs @('no-such-linex-file.txt')

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Linex -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-Case -Name '--longer-than 列出超长行' -Exe $Linex -Expect 0 `
        -CliArgs @('--longer-than', '10', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r) $r.StdOut -match 'main\.cpp:1\s+24' }

    Invoke-Case -Name '--longer-than --json hits' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', '--longer-than', '10', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hits = @($o.result.hits)
            $o.ok -eq $true -and $o.version -eq '0.7.1' -and
                $o.result.longer_than -eq 10 -and $hits.Count -eq 1 -and
                $hits[0].line -eq 1 -and $hits[0].length -eq 24
        }

    Invoke-Case -Name '--histogram 四桶人类轨' -Exe $Linex -Expect 0 `
        -CliArgs @('--histogram', '--no-color', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $r.StdOut -match '0-40\s+1' -and $r.StdOut -match '41-80\s+0' -and
                $r.StdOut -match '81-120\s+0' -and $r.StdOut -match '121\+\s+0'
        }

    Invoke-Case -Name '--histogram --json histogram' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', '--histogram', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $h = $o.result.histogram
            $o.ok -eq $true -and $o.version -eq '0.7.1' -and
                $h.'0-40' -eq 1 -and $h.'41-80' -eq 0 -and
                $h.'81-120' -eq 0 -and $h.'121+' -eq 0 -and
                $o.result.lines -eq 1 -and
                $null -eq $o.result.PSObject.Properties['longer_than']
        }

    Invoke-Case -Name '--text-metrics 字节标量空白分词' -Exe $Linex -Expect 0 `
        -CliArgs @('--text-metrics', '--no-color', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $r.StdOut -match 'lines\s+1' -and $r.StdOut -match 'longest\s+24' -and
                $r.StdOut -match 'bytes\s+25' -and $r.StdOut -match 'scalars\s+25' -and
                $r.StdOut -match 'words\s+6'
        }

    Invoke-Case -Name '--text-metrics 与投影互斥' -Exe $Linex -Expect 2 `
        -CliArgs @('--text-metrics', '--histogram', 'no-such-linex-metrics.txt') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name 'completion bash 静态脚本' -Exe $Linex -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -Validate { param($r)
            $r.StdOut -match '_linex_complete' -and $r.StdOut -match 'complete -F' -and
                $r.StdOut -notmatch "`r"
        }

    Invoke-Case -Name 'completion 缺少 shell' -Exe $Linex -Expect 2 `
        -CliArgs @('completion') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name 'man 静态手册' -Exe $Linex -Expect 0 `
        -CliArgs @('man') `
        -Validate { param($r) $r.StdOut -match 'USAGE' -and $r.StdOut -match '\.SH OPTIONS' }

    Invoke-Case -Name 'man 多余参数' -Exe $Linex -Expect 2 `
        -CliArgs @('man', 'extra') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name 'man 拒绝 --json' -Exe $Linex -Expect 2 `
        -CliArgs @('--json', 'man') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) -and $r.StdErr -match 'json' }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
