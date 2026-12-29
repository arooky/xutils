# ---------------------------------------------------------------- whichx 用例

if ($needWhichx) {
    Write-Section 'whichx'
    # 本工具只查询合成 PATH，不依赖宿主 shell 的实际命令搜索环境。
    $whichxBin = Join-Path $Fixtures 'bin/bin1'
    $whichxSecondBin = Join-Path $Fixtures 'bin/bin2'
    $fakePwsh = Join-Path $whichxBin $(if ($IsWindows) { 'pwsh.EXE' } else { 'pwsh' })
    [IO.File]::WriteAllText($fakePwsh, '# whichx 查询夹具，绝不执行')
    if (-not $IsWindows) {
        [IO.File]::SetUnixFileMode($fakePwsh, [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite -bor [IO.UnixFileMode]::UserExecute)
    }
    $whichxEnvironment = @{ PATH = $whichxBin + [IO.Path]::PathSeparator + $whichxSecondBin; PATHEXT = '.EXE;.CMD'; NO_COLOR = '1' }
    # 框架依赖的普通Release apphost沿用任务私有运行时；AOT另行指定路径验收。
    if ($env:DOTNET_ROOT) { $whichxEnvironment.DOTNET_ROOT = $env:DOTNET_ROOT }

    Invoke-Case -Name '--version 输出' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'whichx 0.7.7' }

    Invoke-Case -Name 'resolve pwsh 命中' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'pwsh') `
        -Validate { param($r) $r.StdOut -match 'Selected:' -and $r.StdOut -match 'pwsh' }

    Invoke-Case -Name 'resolve 命令不存在（结果为否）' -Exe $Whichx -Environment $whichxEnvironment -Expect 1 `
        -CliArgs @('resolve', 'zz-no-such-command-zz')

    Invoke-Case -Name 'resolve --json envelope' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'pwsh', '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'whichx' -and $o.result.selected
        }

    Invoke-Case -Name 'resolve --env 夹具快照' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--env', $Snapshot) `
        -Validate { param($r) $r.StdOut -match $(if ($IsWindows) { 'bin1\\hellox\.EXE' } else { 'bin1/hellox' }) }

    Invoke-Case -Name 'resolve --all 影子重名' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--all', '--env', $Snapshot) `
        -Validate { param($r)
            $r.StdOut -match 'selected' -and $r.StdOut -match 'shadowed by 1' -and $r.StdOut -match 'bin2[\\/]hellox'
        }

    Invoke-Case -Name 'resolve --trace 类型判定' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--trace', '--json', '--env', $Snapshot) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.candidates[0].trace.type
        }

    Invoke-Case -Name 'resolve stdin 批处理' -Exe $Whichx -Environment $whichxEnvironment -Expect 1 `
        -CliArgs @('resolve', '-') -StdIn @('pwsh', 'zz-no-such-command-zz') `
        -Validate { param($r) $r.StdOut -match 'pwsh ->' } `
        -Note '批处理退出码取各行最大值：命中行 0 + 未命中行 1 → 1'

    Invoke-Case -Name 'resolve 非法命令名（输入无效）' -Exe $Whichx -Environment $whichxEnvironment -Expect 3 `
        -CliArgs @('resolve', 'a\b')

    Invoke-Case -Name 'resolve --env 文件不存在' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 `
        -CliArgs @('resolve', 'hellox', '--env', (Join-Path $Fixtures 'no-such-env.json'))

    Invoke-Case -Name 'path --env 空路径人类轨' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('path', '--env', '', '--no-color') `
        -Validate { param($r)
            $r.StdOut.Trim().Length -eq 0 -and $r.StdErr -match 'env snapshot file not found' -and
            $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'path --env 空路径 JSON' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('path', '--env', '', '--json', '--no-color') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'env_file_not_found' -and
            $r.StdOut.Trim().Length -gt 0 -and $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'resolve --env 空路径人类轨' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('resolve', 'not-a-real-command', '--env', '', '--no-color') `
        -Validate { param($r)
            $r.StdOut.Trim().Length -eq 0 -and $r.StdErr -match 'env snapshot file not found' -and
            $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'resolve --env 空路径 JSON' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('resolve', 'not-a-real-command', '--env', '', '--json', '--no-color') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'env_file_not_found' -and
            $r.StdOut.Trim().Length -gt 0 -and $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'path --env 非法路径 JSON' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('path', '--env', 'env|snap.json', '--json', '--no-color') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'env_file_not_found' -and
            $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'resolve 未知 flag（用法错误）' -Exe $Whichx -Environment $whichxEnvironment -Expect 2 `
        -CliArgs @('resolve', 'pwsh', '--bogus')

    Invoke-Case -Name 'path 合成 PATH 诊断' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('path') `
        -Note '合成 PATH 两目录均存在且无重复，严格期望 0'

    Invoke-Case -Name 'path --env 夹具快照（健康）' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('path', '--env', $Snapshot) `
        -Validate { param($r) $r.StdOut -match 'bin1' -and $r.StdOut -match 'bin2' }

    Invoke-Case -Name 'path --duplicates --env 无重复' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('path', '--duplicates', '--env', $Snapshot)

    Invoke-Case -Name 'resolve --why 选中原因' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--why', '--env', $Snapshot) `
        -Validate { param($r) $r.StdOut -match 'why:' -and $r.StdOut -match 'note: env snapshot PATH query' -and $r.StdOut -notmatch 'this-process PATH' }

    Invoke-Case -Name '-0 与 --json 互斥（用法错误）' -Exe $Whichx -Environment $whichxEnvironment -Expect 2 `
        -CliArgs @('resolve', 'pwsh', '-0', '--json')
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
