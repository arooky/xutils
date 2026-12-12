# ---------------------------------------------------------------- diffline 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 diffline 最小用例，不改已发布工具行为。

if ($needDiffline) {
    Write-Section 'diffline'

    $difflineLeft = Join-Path $Tree 'src\main.cpp'
    $difflineRight = Join-Path $Tree 'docs\README.md'

    Invoke-Case -Name '--version 输出' -Exe $Diffline -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'diffline 0.6.4' }

    Invoke-Case -Name '同一文件相同' -Exe $Diffline -Expect 0 `
        -CliArgs @($difflineLeft, $difflineLeft) `
        -RequiresPath $difflineLeft `
        -Validate { param($r) $r.StdOut -match 'identical\s+true' -and $r.StdOut -match 'changed\s+0' }

    Invoke-Case -Name '--json 两文件有差异' -Exe $Diffline -Expect 1 `
        -CliArgs @('--json', $difflineLeft, $difflineRight) `
        -RequiresPath $difflineLeft `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.4' -and
                $o.command -eq 'diffline' -and $o.error.code -eq 'different' -and
                $o.result.identical -eq $false -and $o.result.changed -eq 1 -and
                $o.result.first_line -eq 1
        }

    Invoke-Case -Name '路径不存在' -Exe $Diffline -Expect 4 `
        -CliArgs @($difflineLeft, 'no-such-diffline-file.txt') `
        -RequiresPath $difflineLeft

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Diffline -Expect 2 `
        -CliArgs @('--no-such-flag')

    $difflineTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("diffline-smoke-" + [guid]::NewGuid().ToString('N'))
    try {
        [void](New-Item -ItemType Directory -Path $difflineTmp -Force)
        $difflinePad = Join-Path $difflineTmp 'pad.txt'
        $difflineBare = Join-Path $difflineTmp 'bare.txt'
        $utf8NoBom = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText($difflinePad, "  hello  ", $utf8NoBom)
        [System.IO.File]::WriteAllText($difflineBare, "hello", $utf8NoBom)
        $difflineUpper = Join-Path $difflineTmp 'upper.txt'
        $difflineLower = Join-Path $difflineTmp 'lower.txt'
        [System.IO.File]::WriteAllText($difflineUpper, "Hello", $utf8NoBom)
        [System.IO.File]::WriteAllText($difflineLower, "hello", $utf8NoBom)
        $difflineWide = Join-Path $difflineTmp 'wide.txt'
        $difflineNarrow = Join-Path $difflineTmp 'narrow.txt'
        [System.IO.File]::WriteAllText($difflineWide, "foo  bar", $utf8NoBom)
        [System.IO.File]::WriteAllText($difflineNarrow, "foo bar", $utf8NoBom)
        Invoke-Case -Name '缺省保留首尾空白' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflinePad, $difflineBare) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.version -eq '0.6.4' -and $o.error.code -eq 'different'
            }
        Invoke-Case -Name '--ignore-space 去首尾空白后相同' -Exe $Diffline -Expect 0 `
            -CliArgs @('--ignore-space', '--json', $difflinePad, $difflineBare) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.4' -and $o.result.identical -eq $true -and
                    @($o.result.PSObject.Properties.Name) -notcontains 'ignore_space'
            }
        Invoke-Case -Name '缺省区分大小写' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflineUpper, $difflineLower) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.version -eq '0.6.4' -and $o.error.code -eq 'different'
            }
        Invoke-Case -Name '--ignore-case 忽略大小写后相同' -Exe $Diffline -Expect 0 `
            -CliArgs @('--ignore-case', '--json', $difflineUpper, $difflineLower) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.4' -and $o.result.identical -eq $true -and
                    @($o.result.PSObject.Properties.Name) -notcontains 'ignore_case'
            }
        Invoke-Case -Name '缺省保留行内连续空白' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflineWide, $difflineNarrow) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.version -eq '0.6.4' -and $o.error.code -eq 'different'
            }
        Invoke-Case -Name '--collapse-space 折叠行内空白后相同' -Exe $Diffline -Expect 0 `
            -CliArgs @('--collapse-space', '--json', $difflineWide, $difflineNarrow) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.4' -and $o.result.identical -eq $true -and
                    @($o.result.PSObject.Properties.Name) -notcontains 'collapse_space'
            }

        $difflineMovedLeft = Join-Path $difflineTmp 'moved-left.txt'
        $difflineMovedRight = Join-Path $difflineTmp 'moved-right.txt'
        [IO.File]::WriteAllText($difflineMovedLeft, "A`nB`nC`nD", $utf8NoBom)
        [IO.File]::WriteAllText($difflineMovedRight, "C`nD`nA`nB", $utf8NoBom)
        Invoke-Case -Name '交叉移动保留并列选择' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflineMovedLeft, $difflineMovedRight) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $h = $o.result.hunks
                $o.error.code -ceq 'different' -and $h.Count -eq 2 -and
                    $h[0].kind -ceq 'delete' -and $h[0].left_start -eq 1 -and $h[0].left_count -eq 2 -and
                    $h[1].kind -ceq 'add' -and $h[1].right_start -eq 3 -and $h[1].right_count -eq 2 -and
                    $r.StdErr.Length -eq 0
            }

        # 原始字节进 stdin。不用 PowerShell 文本管道，避免改编码或换行。
        function Invoke-DifflineBytes {
            param(
                [Parameter(Mandatory)][string] $Name,
                [Parameter(Mandatory)][AllowEmptyCollection()][string[]] $CliArgs,
                [byte[]] $StdinBytes,
                [switch] $HoldStdin,
                [Parameter(Mandatory)][int] $Expect,
                [scriptblock] $Validate
            )
            $commandLine = Format-CommandLine -Exe $Diffline -CliArgs $CliArgs
            $note = ''
            $stdout = ''
            $stderr = ''
            $actual = '-'
            $status = 'FAIL'
            $process = $null
            try {
                $psi = [System.Diagnostics.ProcessStartInfo]::new()
                $psi.FileName = $Diffline
                $psi.UseShellExecute = $false
                $psi.CreateNoWindow = $true
                $psi.RedirectStandardInput = $true
                $psi.RedirectStandardOutput = $true
                $psi.RedirectStandardError = $true
                foreach ($arg in $CliArgs) { [void]$psi.ArgumentList.Add($arg) }
                $process = [System.Diagnostics.Process]::Start($psi)
                if (-not $HoldStdin) {
                    if ($StdinBytes -and $StdinBytes.Length -gt 0) {
                        $process.StandardInput.BaseStream.Write($StdinBytes, 0, $StdinBytes.Length)
                        $process.StandardInput.BaseStream.Flush()
                    }
                    $process.StandardInput.Close()
                }
                $outTask = $process.StandardOutput.ReadToEndAsync()
                $errTask = $process.StandardError.ReadToEndAsync()
                $exited = $process.WaitForExit(5000)
                if (-not $exited) {
                    try { $process.Kill($true) } catch { }
                    $process.WaitForExit(5000) | Out-Null
                    $note = '超时，已终止自建进程'
                }
                else {
                    $actual = [string]$process.ExitCode
                    $stdout = $outTask.GetAwaiter().GetResult()
                    $stderr = $errTask.GetAwaiter().GetResult()
                    $status = if ([int]$actual -eq $Expect) { 'PASS' } else { 'FAIL' }
                    if ($status -eq 'PASS' -and $Validate) {
                        $context = [pscustomobject]@{ Exit = [int]$actual; StdOut = $stdout; StdErr = $stderr }
                        $ok = $false
                        try { $ok = [bool](& $Validate $context) }
                        catch { $ok = $false; $note = "输出校验异常：$($_.Exception.Message)" }
                        if (-not $ok) {
                            $status = 'FAIL'
                            if (-not $note) { $note = '退出码正确但 stdout 内容校验失败' }
                        }
                    }
                }
            }
            catch {
                $note = "启动失败：$($_.Exception.Message)"
            }
            finally {
                if ($process) {
                    if ($HoldStdin) {
                        try { $process.StandardInput.Close() } catch { }
                    }
                    if (-not $process.HasExited) {
                        try { $process.Kill($true) } catch { }
                        $process.WaitForExit(5000) | Out-Null
                    }
                    $process.Dispose()
                }
            }
            $summary = if ($stdout) { (($stdout -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1) }
            elseif ($stderr) { 'stderr: ' + (($stderr -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1) }
            else { '(无输出)' }
            $script:Results.Add([pscustomobject]@{
                Name = $Name; Command = $commandLine; Expected = [string]$Expect
                Actual = [string]$actual; Status = $status; Summary = [string]$summary
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }

        $difflinePeer = Join-Path $difflineTmp 'peer.txt'
        $sameBytes = [byte[]](0x68, 0x65, 0x6C, 0x6C, 0x6F, 0x0A)
        $diffBytes = [byte[]](0x77, 0x6F, 0x72, 0x6C, 0x64, 0x0A)
        [System.IO.File]::WriteAllBytes($difflinePeer, $sameBytes)
        Invoke-DifflineBytes -Name '左侧 stdin 与文件相同' -CliArgs @('--json', '-', $difflinePeer) -StdinBytes $sameBytes -Expect 0 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.6.4' -and $o.result.left -eq '-' -and
                $o.result.right -eq $difflinePeer -and $o.result.identical -eq $true -and $null -eq $o.error
        }
        Invoke-DifflineBytes -Name '右侧 stdin 与文件不同' -CliArgs @('--json', $difflinePeer, '-') -StdinBytes $diffBytes -Expect 1 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.version -eq '0.6.4' -and $o.result.right -eq '-' -and
                $o.result.left -eq $difflinePeer -and $o.error.code -eq 'different'
        }
        Invoke-DifflineBytes -Name '两个 - 在 stdin 打开时用法错误' -CliArgs @('--no-color', '-', '-') -HoldStdin -Expect 2 -Validate {
            param($r)
            $r.StdErr -match "at most one input may be '-'" -and [string]::IsNullOrEmpty($r.StdOut.Trim())
        }

        $difflineBad = Join-Path $difflineTmp 'bad-utf8.txt'
        [System.IO.File]::WriteAllBytes($difflineBad, [byte[]](0xFF))
        $difflineMissing = Join-Path $difflineTmp 'missing-right.txt'
        Invoke-Case -Name '坏左文件优先于缺失右文件' -Exe $Diffline -Expect 3 `
            -CliArgs @('--json', $difflineBad, $difflineMissing) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.4' -and
                    $o.command -eq 'diffline' -and $null -eq $o.result -and
                    $o.error.code -eq 'invalid_encoding' -and
                    $o.error.message -eq "invalid UTF-8 encoding: '$difflineBad'"
            }
        Invoke-DifflineBytes -Name '坏左文件在 stdin 仍打开时退出' -CliArgs @('--json', $difflineBad, '-') -HoldStdin -Expect 3 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.4' -and
                $o.command -eq 'diffline' -and $null -eq $o.result -and $o.error.code -eq 'invalid_encoding' -and
                $o.error.message -eq "invalid UTF-8 encoding: '$difflineBad'"
        }
        Invoke-DifflineBytes -Name '坏右文件在 stdin 仍打开时退出' -CliArgs @('--json', '-', $difflineBad) -HoldStdin -Expect 3 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.4' -and
                $o.command -eq 'diffline' -and $null -eq $o.result -and $o.error.code -eq 'invalid_encoding' -and
                $o.error.message -eq "invalid UTF-8 encoding: '$difflineBad'"
        }
    }
    finally {
        if (Test-Path -LiteralPath $difflineTmp) {
            Remove-Item -LiteralPath $difflineTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
