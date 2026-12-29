# ---------------------------------------------------------------- hashx 用例

if ($needHashx) {
    Write-Section 'hashx'

    $hashxMain = Join-Path $Tree 'src\main.cpp'
    $hashxHex = 'deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196'

    Invoke-Case -Name '-V 输出版本' -Exe $Hashx -Expect 0 `
        -CliArgs @('-V') -UseArgumentList `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match '^hashx 0\.14\.4\r?\n$' }

    foreach ($shell in @('bash', 'zsh', 'pwsh')) {
        Invoke-Case -Name "completion $shell 静态工件" -Exe $Hashx -Expect 0 `
            -CliArgs @('completion', $shell) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'hashx' -and $r.StdOut -match 'blake3' -and [string]::IsNullOrEmpty($r.StdErr) }
    }
    Invoke-Case -Name 'man 静态 roff' -Exe $Hashx -Expect 0 `
        -CliArgs @('man') -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match '\.TH HASHX' -and $r.StdOut -match '0\.14\.4' -and $r.StdOut -match '\.SH 退出状态' -and [string]::IsNullOrEmpty($r.StdErr) }
    Invoke-Case -Name 'completion 未知 shell' -Exe $Hashx -Expect 2 `
        -CliArgs @('completion', 'fish') -RequiresPath $Hashx -SkipReason $HashxSkipReason
    Invoke-Case -Name 'man 不支持 JSON' -Exe $Hashx -Expect 2 `
        -CliArgs @('man', '--json') -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }
    Invoke-Case -Name 'progress 重定向静默且 JSON 摘要不变' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--progress', '--json', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).result.files[0].hash -eq $hashxHex -and [string]::IsNullOrEmpty($r.StdErr) }
    Invoke-Case -Name 'help 含日常摘要与清单任务示例' -Exe $Hashx -Expect 0 `
        -CliArgs @('--help') -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut.Contains('hashx verify --root . SHA256SUMS') -and $r.StdOut -match 'hashx before\.txt' -and $r.StdOut -match 'hashx manifest' -and $r.StdOut -match 'hashx verify' }

    Invoke-Case -Name 'hash --json --files0-from 缺值 command=hash' -Exe $Hashx -Expect 2 `
        -CliArgs @('hash', '--json', '--files0-from') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'hash' -and $null -eq $o.result -and $o.error.code -eq 'usage_error' -and
                [string]::IsNullOrEmpty($r.StdErr)
        }

    Invoke-Case -Name '--json 在子命令前且 --files0-from 缺值 command=hash' -Exe $Hashx -Expect 2 `
        -CliArgs @('--json', 'hash', '--files0-from') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'hash' -and $null -eq $o.result -and $o.error.code -eq 'usage_error'
        }

    Invoke-Case -Name '--json 缺失默认文件 command=hash' -Exe $Hashx -Expect 4 `
        -CliArgs @('--json', 'not-a-subcommand') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'hash' -and $o.result.files[0].path -eq 'not-a-subcommand' -and $o.error.code -eq 'not_found'
        }

    Invoke-Case -Name 'hash 夹具 main.cpp' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match $hashxHex }

    $hashxBlake3 = '6c84de2fc78eac3b43babff520ef5cd691037576e0169a0d14dfd93ad91acd62'
    Invoke-Case -Name 'hash --algorithm blake3 夹具小文件' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--algorithm', 'blake3', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match $hashxBlake3 }

    Invoke-Case -Name 'compare 同文件 equal' -Exe $Hashx -Expect 0 `
        -CliArgs @('compare', $hashxMain, $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'equal' }

    Invoke-Case -Name 'hash --json ok=true' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--json', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'hashx' -and $o.command -eq 'hash' -and
                $o.result.files[0].hash -eq $hashxHex -and $o.result.files[0].size -eq 25
        }

    $hashxReadme = Join-Path $Tree 'docs\README.md'
    Invoke-Case -Name 'compare --fast 不同 size 退出 1' -Exe $Hashx -Expect 1 `
        -CliArgs @('compare', '--fast', $hashxMain, $hashxReadme) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'not equal' }

    Invoke-Case -Name 'compare --fast --json hash 为 null' -Exe $Hashx -Expect 1 `
        -CliArgs @('compare', '--fast', '--json', $hashxMain, $hashxReadme) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result.left.hash -and $null -eq $o.result.right.hash -and
                $o.result.equal -eq $false -and $o.ok -eq $false
        }

    $hashxGnuTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-gnu-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxGnuTmp | Out-Null
    try {
        $gnuFile = Join-Path $hashxGnuTmp 'sums.txt'
        $gnuLine = '{0}  {1}' -f $hashxHex, $hashxMain
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText($gnuFile, ($gnuLine + "`n"), $utf8)
        Invoke-Case -Name 'verify GNU 两空格清单' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', $gnuFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }

        $gnuStar = Join-Path $hashxGnuTmp 'sums-star.txt'
        $gnuStarLine = '{0} *{1}' -f $hashxHex, $hashxMain
        [System.IO.File]::WriteAllText($gnuStar, ($gnuStarLine + "`n"), $utf8)
        Invoke-Case -Name 'verify GNU 星号清单' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', $gnuStar) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'OK' }
    }
    finally {
        foreach ($name in @('sums.txt', 'sums-star.txt')) { [IO.File]::Delete((Join-Path $hashxGnuTmp $name)) }
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxGnuTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxGnuTmp, $false)
        }
    }

    if ($Hashx -and (Test-Path -LiteralPath $Hashx)) {
        $hashxManLines = @(& $Hashx @('manifest', '--json', $Tree) 2>$script:StdErrFile)
        $hashxManCode = $LASTEXITCODE
        $script:Results.Add([pscustomobject]@{
            Name = 'manifest --json 管道生产者'
            Command = "hashx manifest --json $Tree"
            Expected = '0'
            Actual = "$hashxManCode"
            Status = $(if ($hashxManCode -eq 0) { 'PASS' } else { 'FAIL' })
            Summary = ''
            Note = $(if ($hashxManCode -eq 0) { '' } else { '生产者失败，不把消费者当成管道成功' })
            StdOut = ''
            StdErr = ''
        })
        if ($hashxManCode -eq 0) {
            Invoke-Case -Name 'verify - JSON stdin' -Exe $Hashx -Expect 0 `
                -CliArgs @('verify', '-') -StdIn $hashxManLines `
                -RequiresPath $Hashx -SkipReason $HashxSkipReason `
                -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }
        }
    }
    else {
        Invoke-Case -Name 'verify - JSON stdin' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', '-') `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason
    }

    $hashxGnuStdin = '{0}  {1}' -f $hashxHex, $hashxMain
    Invoke-Case -Name 'verify - GNU stdin' -Exe $Hashx -Expect 0 `
        -CliArgs @('verify', '-') -StdIn @($hashxGnuStdin) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }

    $hashxListTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-list-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxListTmp | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $listFile = Join-Path $hashxListTmp 'paths.txt'
        [System.IO.File]::WriteAllText($listFile, ($hashxMain + "`r`n" + $hashxReadme + "`n" + $hashxMain + "`n"), $utf8)
        Invoke-Case -Name 'hash --files-from 清单文件保序保重复' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--files-from', $listFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_ -ne '' })
                $lines.Count -eq 3 -and $lines[0] -eq ('{0}  {1}' -f $hashxHex, $hashxMain) -and
                    $lines[1].EndsWith('  ' + $hashxReadme) -and $lines[2] -eq $lines[0]
            }

        Invoke-Case -Name 'hash --files-from --json' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--json', '--files-from', $listFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'hash' -and @($o.result.files).Count -eq 3 -and
                    $o.result.files[0].path -eq $hashxMain -and $o.result.files[0].hash -eq $hashxHex
            }

        Invoke-Case -Name 'hash --files-from 清单不存在退出 4' -Exe $Hashx -Expect 4 `
            -CliArgs @('hash', '--json', '--files-from', (Join-Path $hashxListTmp 'missing.txt')) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'not_found'
            }

        Invoke-Case -Name 'hash --files-from 与位置路径混用退出 2' -Exe $Hashx -Expect 2 `
            -CliArgs @('hash', '--files-from', $listFile, $hashxMain) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        [IO.File]::Delete((Join-Path $hashxListTmp 'paths.txt'))
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxListTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxListTmp, $false)
        }
    }

    Invoke-Case -Name 'hash --files-from - stdin 清单' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--files-from', '-') -StdIn @($hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq ('{0}  {1}' -f $hashxHex, $hashxMain) }

    Invoke-Case -Name 'hash --files-from - 记录为 - 退出 3' -Exe $Hashx -Expect 3 `
        -CliArgs @('hash', '--json', '--files-from', '-') -StdIn @('-') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'invalid_input'
        }

    $hashxZeroTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-zero-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxZeroTmp | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $zeroFile = Join-Path $hashxZeroTmp 'paths0.bin'
        $zeroBody = $utf8.GetBytes($hashxMain + "`0" + $hashxReadme + "`0" + $hashxMain + "`0")
        [System.IO.File]::WriteAllBytes($zeroFile, $zeroBody)
        Invoke-Case -Name 'hash --files0-from 清单文件保序保重复' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--files0-from', $zeroFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_ -ne '' })
                $lines.Count -eq 3 -and $lines[0] -eq ('{0}  {1}' -f $hashxHex, $hashxMain) -and
                    $lines[1].EndsWith('  ' + $hashxReadme) -and $lines[2] -eq $lines[0]
            }

        Invoke-Case -Name 'hash --files0-from --json' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--json', '--files0-from', $zeroFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'hash' -and @($o.result.files).Count -eq 3 -and
                    $o.result.files[0].path -eq $hashxMain -and $o.result.files[0].hash -eq $hashxHex -and
                    $o.result.files[2].path -eq $hashxMain
            }

        $truncated = $utf8.GetBytes($hashxMain)
        $badFile = Join-Path $hashxZeroTmp 'no-nul.bin'
        [System.IO.File]::WriteAllBytes($badFile, $truncated)
        Invoke-Case -Name 'hash --files0-from 缺少末尾 NUL 退出 3' -Exe $Hashx -Expect 3 `
            -CliArgs @('hash', '--json', '--files0-from', $badFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'invalid_input'
            }

        Invoke-Case -Name 'hash --files0-from 清单不存在退出 4' -Exe $Hashx -Expect 4 `
            -CliArgs @('hash', '--json', '--files0-from', (Join-Path $hashxZeroTmp 'missing.bin')) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'not_found'
            }

        Invoke-Case -Name 'hash --files0-from 与位置路径混用退出 2' -Exe $Hashx -Expect 2 `
            -CliArgs @('hash', '--files0-from', $zeroFile, $hashxMain) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

        Invoke-Case -Name 'hash --files0-from 与 --files-from 混用退出 2' -Exe $Hashx -Expect 2 `
            -CliArgs @('hash', '--files-from', $zeroFile, '--files0-from', $zeroFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        foreach ($name in @('paths0.bin', 'no-nul.bin')) { [IO.File]::Delete((Join-Path $hashxZeroTmp $name)) }
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxZeroTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxZeroTmp, $false)
        }
    }

    if ($Hashx) {
        $binCases = @(
            @{ Name = 'hash --files0-from - 二进制 stdin'; Payload = $utf8.GetBytes($hashxMain + "`0"); Expect = 0 },
            @{ Name = 'hash --files0-from - 0x1A 后仍读取并拒绝坏末记录'; Payload = $utf8.GetBytes($hashxMain + "`0" + [char]0x1A); Expect = 3 }
        )
        foreach ($bin in $binCases) {
            $psi = [System.Diagnostics.ProcessStartInfo]::new()
            $psi.FileName = $Hashx
            $psi.UseShellExecute = $false
            $psi.CreateNoWindow = $true
            $psi.RedirectStandardInput = $true
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.ArgumentList.Add('hash')
            $psi.ArgumentList.Add('--json')
            $psi.ArgumentList.Add('--files0-from')
            $psi.ArgumentList.Add('-')
            $proc = [System.Diagnostics.Process]::Start($psi)
            $proc.StandardInput.BaseStream.Write($bin.Payload, 0, $bin.Payload.Length)
            $proc.StandardInput.Close()
            $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
            $stderrTask = $proc.StandardError.ReadToEndAsync()
            $finished = $proc.WaitForExit(10000)
            if (-not $finished) {
                try { $proc.Kill($true) } catch { }
                $proc.WaitForExit(2000)
            }
            [void][System.Threading.Tasks.Task]::WaitAll(@($stdoutTask, $stderrTask), 2000)
            $actual = if ($finished) { $proc.ExitCode } else { 124 }
            $stdout = $stdoutTask.Result
            $status = if ($actual -eq $bin.Expect) { 'PASS' } else { 'FAIL' }
            $note = ''
            if ($status -eq 'PASS') {
                try {
                    $o = $stdout | ConvertFrom-Json
                    if ($bin.Expect -eq 0) {
                        if (-not ($o.ok -eq $true -and $o.result.files[0].path -eq $hashxMain -and $o.result.files[0].hash -eq $hashxHex)) {
                            $status = 'FAIL'
                            $note = '退出码正确但 JSON 不是预期路径摘要'
                        }
                    }
                    elseif ($null -ne $o.result -or $o.error.code -ne 'invalid_input') {
                        $status = 'FAIL'
                        $note = '0x1A 之后应整份拒绝且 result 为 null'
                    }
                }
                catch {
                    $status = 'FAIL'
                    $note = "输出校验异常：$($_.Exception.Message)"
                }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $bin.Name
                Command = "$Hashx hash --json --files0-from - <binary>"
                Expected = [string]$bin.Expect
                Actual = [string]$actual
                Status = $status
                Summary = (($stdout -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1)
                Note = $note
                StdOut = $stdout
                StdErr = $stderrTask.Result
            })
            $proc.Dispose()
        }
    }

    $hashxStrictTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-strict-" + [guid]::NewGuid().ToString('N'))
    $hashxStrictTree = Join-Path $hashxStrictTmp 'tree'
    New-Item -ItemType Directory -Path $hashxStrictTree | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $keep = Join-Path $hashxStrictTree 'keep.txt'
        [System.IO.File]::WriteAllText($keep, "keep`n", $utf8)
        $manFile = Join-Path $hashxStrictTmp 'tree.hashes.json'
        if ($Hashx) {
            $manOut = & $Hashx @('manifest', '--json', $hashxStrictTree) 2>$null
            [System.IO.File]::WriteAllText($manFile, ((@($manOut) -join "`n") + "`n"), $utf8)
        }
        $extra = Join-Path $hashxStrictTree 'extra.bin'
        [System.IO.File]::WriteAllText($extra, "extra`n", $utf8)

        Invoke-Case -Name 'manifest --directories 记录目录结构' -Exe $Hashx -Expect 0 `
            -CliArgs @('manifest', '--directories', '--json', $hashxStrictTmp) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.schema -ceq 'hashx/manifest/v2' -and
                    $o.result.directory_count -eq 1 -and $o.result.directories[0] -ceq 'tree'
            }

        Invoke-Case -Name 'diff --manifests 只比较历史清单' -Exe $Hashx -Expect 0 `
            -CliArgs @('diff', '--manifests', '--renames', '--json', $manFile, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.mode -ceq 'manifests' -and
                    $o.result.unchanged_count -eq 1 -and $o.result.added_count -eq 0 -and
                    @($o.result.rename_candidates).Count -eq 0 -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name 'verify 缺省忽略多余文件' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', '--root', $hashxStrictTree, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }

        Invoke-Case -Name 'verify --strict 多余文件退出 1' -Exe $Hashx -Expect 1 `
            -CliArgs @('verify', '--strict', '--root', $hashxStrictTree, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'FAILED' -and $r.StdOut -match 'extra.bin' }

        Invoke-Case -Name 'verify --strict --json status=extra' -Exe $Hashx -Expect 1 `
            -CliArgs @('verify', '--strict', '--json', '--root', $hashxStrictTree, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $extraRow = @($o.result.files | Where-Object { $_.status -eq 'extra' })
                $o.ok -eq $false -and $o.error.code -eq 'verify_failed' -and
                    $o.result.extra -ge 1 -and $extraRow.Count -ge 1 -and
                    $extraRow[0].error.code -eq 'extra'
            }
    }
    finally {
        foreach ($name in @('keep.txt', 'extra.bin')) { [IO.File]::Delete((Join-Path $hashxStrictTree $name)) }
        [IO.File]::Delete((Join-Path $hashxStrictTmp 'tree.hashes.json'))
        foreach ($directory in @($hashxStrictTree, $hashxStrictTmp)) {
            if (-not [IO.Directory]::EnumerateFileSystemEntries($directory).GetEnumerator().MoveNext()) {
                [IO.Directory]::Delete($directory, $false)
            }
        }
    }

    $hashxFollowTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-follow-" + [guid]::NewGuid().ToString('N'))
    $hashxFollowTree = Join-Path $hashxFollowTmp 'tree'
    $hashxFollowReal = Join-Path $hashxFollowTree 'real'
    $hashxFollowLink = Join-Path $hashxFollowTree 'via-link'
    New-Item -ItemType Directory -Path $hashxFollowReal | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText((Join-Path $hashxFollowReal 'payload.txt'), "follow-payload`n", $utf8)
        $linkOk = $false
        try {
            if ($IsWindows) {
                [void](New-Item -ItemType Junction -Path $hashxFollowLink -Target $hashxFollowReal)
            } else {
                [void][IO.Directory]::CreateSymbolicLink($hashxFollowLink, 'real')
            }
            $linkOk = Test-Path -LiteralPath $hashxFollowLink
        } catch {
            $linkOk = $false
        }
        $followReq = $Hashx
        $followSkip = $HashxSkipReason
        if ($Hashx -and -not $linkOk) {
            $followReq = Join-Path $hashxFollowTmp '__no_junction__'
            $followSkip = '无法创建隔离 junction/symlink，manifest --follow 用例跳过'
        }

        Invoke-Case -Name 'manifest --follow 进入 junction' -Exe $Hashx -Expect 0 `
            -CliArgs @('manifest', '--follow', '--json', $hashxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.files | ForEach-Object { $_.path })
                $o.ok -eq $true -and ($paths -contains 'via-link/payload.txt') -and
                    ($paths -contains 'real/payload.txt')
            }

        Invoke-Case -Name 'manifest 缺省不进入 junction' -Exe $Hashx -Expect 1 `
            -CliArgs @('manifest', '--json', $hashxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.files | ForEach-Object { $_.path })
                $o.ok -eq $false -and ($paths -notcontains 'via-link/payload.txt')
            }
    }
    finally {
        $link = Get-Item -LiteralPath $hashxFollowLink -Force -ErrorAction SilentlyContinue
        if ($link) {
            if (-not ($link.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $link.ResolveLinkTarget($true).FullName -ne $hashxFollowReal) { throw 'hashx 夹具链接或目标发生变化，保留现场' }
            [IO.Directory]::Delete($hashxFollowLink, $false)
        }
        [IO.File]::Delete((Join-Path $hashxFollowReal 'payload.txt'))
        foreach ($directory in @($hashxFollowReal, $hashxFollowTree, $hashxFollowTmp)) {
            if (-not [IO.Directory]::EnumerateFileSystemEntries($directory).GetEnumerator().MoveNext()) {
                [IO.Directory]::Delete($directory, $false)
            }
        }
    }

    $hashxDupTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-dup-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxDupTmp | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $dupA = Join-Path $hashxDupTmp 'a.txt'
        $dupB = Join-Path $hashxDupTmp 'b.txt'
        $dupUnique = Join-Path $hashxDupTmp 'unique.bin'
        [System.IO.File]::WriteAllText($dupA, "dup-payload`n", $utf8)
        [System.IO.File]::WriteAllText($dupB, "dup-payload`n", $utf8)
        [System.IO.File]::WriteAllText($dupUnique, "only-once`n", $utf8)

        Invoke-Case -Name 'duplicates 两份相同内容' -Exe $Hashx -Expect 0 `
            -CliArgs @('duplicates', $hashxDupTmp) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $r.StdOut -match 'a\.txt' -and $r.StdOut -match 'b\.txt' -and $r.StdOut -notmatch 'unique\.bin'
            }

        Invoke-Case -Name 'duplicates --quick --json 同组' -Exe $Hashx -Expect 0 `
            -CliArgs @('duplicates', '--quick', '--json', $hashxDupTmp) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.groups[0].paths)
                $o.ok -eq $true -and $o.command -eq 'duplicates' -and $o.result.quick -eq $true -and
                    $o.result.groups.Count -eq 1 -and ($paths -contains 'a.txt') -and ($paths -contains 'b.txt')
            }
    }
    finally {
        foreach ($name in @('a.txt', 'b.txt', 'unique.bin')) { [IO.File]::Delete((Join-Path $hashxDupTmp $name)) }
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxDupTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxDupTmp, $false)
        }
    }

    $hashxDiffTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-diff-" + [guid]::NewGuid().ToString('N'))
    $hashxDiffLeft = Join-Path $hashxDiffTmp 'left'
    $hashxDiffRight = Join-Path $hashxDiffTmp 'right'
    New-Item -ItemType Directory -Path $hashxDiffLeft | Out-Null
    New-Item -ItemType Directory -Path $hashxDiffRight | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText((Join-Path $hashxDiffLeft 'keep.txt'), "same`n", $utf8)
        [System.IO.File]::WriteAllText((Join-Path $hashxDiffRight 'keep.txt'), "same`n", $utf8)
        [System.IO.File]::WriteAllText((Join-Path $hashxDiffRight 'extra.txt'), "only-right`n", $utf8)

        Invoke-Case -Name 'diff 两棵树仅一文件不同' -Exe $Hashx -Expect 1 `
            -CliArgs @('diff', $hashxDiffLeft, $hashxDiffRight) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $r.StdOut -match 'added' -and $r.StdOut -match 'extra\.txt'
            }

        Invoke-Case -Name 'diff --json 仅 added extra.txt' -Exe $Hashx -Expect 1 `
            -CliArgs @('diff', '--json', $hashxDiffLeft, $hashxDiffRight) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $added = @($o.result.added)
                $o.ok -eq $false -and $o.command -eq 'diff' -and $o.error.code -eq 'not_equal' -and
                    $added.Count -eq 1 -and ($added -contains 'extra.txt')
            }
    }
    finally {
        [IO.File]::Delete((Join-Path $hashxDiffLeft 'keep.txt'))
        foreach ($name in @('keep.txt', 'extra.txt')) { [IO.File]::Delete((Join-Path $hashxDiffRight $name)) }
        foreach ($directory in @($hashxDiffLeft, $hashxDiffRight, $hashxDiffTmp)) {
            if (-not [IO.Directory]::EnumerateFileSystemEntries($directory).GetEnumerator().MoveNext()) {
                [IO.Directory]::Delete($directory, $false)
            }
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
