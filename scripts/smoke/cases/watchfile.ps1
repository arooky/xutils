# ---------------------------------------------------------------- watchfile 用例

if ($needWatchfile) {
    Write-Section 'watchfile'

    $watchfileReadme = Join-Path $Tree 'docs\README.md'

    Invoke-Case -Name '-V 输出版本' -Exe $Watchfile -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason `
        -Validate { param($r) $r.StdOut -match 'watchfile 0\.8\.5' }

    Invoke-Case -Name '缺失路径退出 4' -Exe $Watchfile -Expect 4 `
        -CliArgs @('no-such-watchfile-path') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    Invoke-Case -Name '--once --timeout 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    Invoke-Case -Name '--poll 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--poll', '100ms', '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    Invoke-Case -Name '--recursive 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--recursive', '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    $recName = '--recursive 已有子树 I/O'
    $recCmd = 'watchfile <tmp> --recursive --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $recName; Command = $recCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-' + [guid]::NewGuid().ToString('N'))
        $nested = Join-Path $tmp 'nested'
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $nested -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--recursive', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            Set-Content -LiteralPath (Join-Path $nested 'probe.txt') -Value 'hi' -Encoding utf8NoBOM
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $pathText = [string]$o.result.path
                    if ($o.ok -eq $true -and $pathText -match 'nested' -and $pathText -match 'probe\.txt') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 JSON path 未含 nested/probe.txt' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $recName; Command = $recCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $exName = '--exclude *.tmp 丢掉噪声后看到 keep.txt'
    $exCmd = 'watchfile <tmp> --exclude *.tmp --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $exName; Command = $exCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-ex-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--exclude', '*.tmp', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            Set-Content -LiteralPath (Join-Path $tmp 'noise.tmp') -Value 'tmp' -Encoding utf8NoBOM
            Start-Sleep -Milliseconds 500
            if ($p.HasExited) {
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $exName; Command = $exCmd; Expected = '0'
                    Actual = [string]$actual; Status = 'FAIL'
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = '写 noise.tmp 后进程已退出，排除未生效'; StdOut = $stdout; StdErr = $stderr
                })
            }
            else {
                Set-Content -LiteralPath (Join-Path $tmp 'keep.txt') -Value 'keep' -Encoding utf8NoBOM
                $exited = $p.WaitForExit(8000)
                if (-not $exited) {
                    try { $p.Kill() } catch { }
                    $p.WaitForExit(2000)
                }
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $status = 'FAIL'
                $note = ''
                if ($actual -eq 0) {
                    try {
                        $o = $stdout | ConvertFrom-Json
                        $pathText = [string]$o.result.path
                        if ($o.ok -eq $true -and $pathText -match 'keep\.txt' -and $pathText -notmatch '\.tmp') {
                            $status = 'PASS'
                        }
                        else { $note = '退出码 0 但 JSON path 不是 keep.txt' }
                    }
                    catch { $note = "输出校验异常：$($_.Exception.Message)" }
                }
                $script:Results.Add([pscustomobject]@{
                    Name = $exName; Command = $exCmd; Expected = '0'
                    Actual = [string]$actual; Status = $status
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = $note; StdOut = $stdout; StdErr = $stderr
                })
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    Invoke-Case -Name '--ext 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--ext', 'txt', '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    $extName = '--ext txt 丢掉 noise.log 后看到 keep.txt'
    $extCmd = 'watchfile <tmp> --ext txt --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $extName; Command = $extCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-ext-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--ext', 'txt', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            Set-Content -LiteralPath (Join-Path $tmp 'noise.log') -Value 'log' -Encoding utf8NoBOM
            Start-Sleep -Milliseconds 500
            if ($p.HasExited) {
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $extName; Command = $extCmd; Expected = '0'
                    Actual = [string]$actual; Status = 'FAIL'
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = '写 noise.log 后进程已退出，后缀过滤未生效'; StdOut = $stdout; StdErr = $stderr
                })
            }
            else {
                Set-Content -LiteralPath (Join-Path $tmp 'keep.txt') -Value 'keep' -Encoding utf8NoBOM
                $exited = $p.WaitForExit(8000)
                if (-not $exited) {
                    try { $p.Kill() } catch { }
                    $p.WaitForExit(2000)
                }
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $status = 'FAIL'
                $note = ''
                if ($actual -eq 0) {
                    try {
                        $o = $stdout | ConvertFrom-Json
                        $pathText = [string]$o.result.path
                        if ($o.ok -eq $true -and $pathText -match 'keep\.txt' -and $pathText -notmatch 'noise\.log') {
                            $status = 'PASS'
                        }
                        else { $note = '退出码 0 但 JSON path 不是 keep.txt' }
                    }
                    catch { $note = "输出校验异常：$($_.Exception.Message)" }
                }
                $script:Results.Add([pscustomobject]@{
                    Name = $extName; Command = $extCmd; Expected = '0'
                    Actual = [string]$actual; Status = $status
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = $note; StdOut = $stdout; StdErr = $stderr
                })
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $extDirName = '--ext 无后缀目录创建移入改名后仍看到 keep.txt'
    $extDirCmd = 'watchfile <tmp> --recursive --ext txt --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $extDirName; Command = $extDirCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-extdir-' + [guid]::NewGuid().ToString('N'))
        $outside = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-extdir-out-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        New-Item -ItemType Directory -Path $outside -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--recursive', '--ext', 'txt', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            New-Item -ItemType Directory -Path (Join-Path $tmp 'stage') -Force | Out-Null
            Start-Sleep -Milliseconds 400
            New-Item -ItemType Directory -Path (Join-Path $outside 'incoming') -Force | Out-Null
            Move-Item -LiteralPath (Join-Path $outside 'incoming') -Destination (Join-Path $tmp 'stage\incoming')
            Start-Sleep -Milliseconds 400
            Rename-Item -LiteralPath (Join-Path $tmp 'stage\incoming') -NewName 'final'
            Start-Sleep -Milliseconds 400
            Set-Content -LiteralPath (Join-Path $tmp 'stage\final\noise.log') -Value 'log' -Encoding utf8NoBOM
            Start-Sleep -Milliseconds 500
            if ($p.HasExited) {
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $extDirName; Command = $extDirCmd; Expected = '0'
                    Actual = [string]$actual; Status = 'FAIL'
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = '无后缀目录操作或 noise.log 让进程提前退出'; StdOut = $stdout; StdErr = $stderr
                })
            }
            else {
                Set-Content -LiteralPath (Join-Path $tmp 'stage\final\keep.txt') -Value 'keep' -Encoding utf8NoBOM
                $exited = $p.WaitForExit(8000)
                if (-not $exited) {
                    try { $p.Kill() } catch { }
                    $p.WaitForExit(2000)
                }
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $status = 'FAIL'
                $note = ''
                if ($actual -eq 0) {
                    try {
                        $o = $stdout | ConvertFrom-Json
                        $pathText = [string]$o.result.path
                        if ($o.ok -eq $true -and $pathText -match 'final' -and $pathText -match 'keep\.txt' -and $pathText -notmatch 'noise\.log') {
                            $status = 'PASS'
                        }
                        else { $note = '退出码 0 但 JSON path 未含 final/keep.txt' }
                    }
                    catch { $note = "输出校验异常：$($_.Exception.Message)" }
                }
                $script:Results.Add([pscustomobject]@{
                    Name = $extDirName; Command = $extDirCmd; Expected = '0'
                    Actual = [string]$actual; Status = $status
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = $note; StdOut = $stdout; StdErr = $stderr
                })
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $outside -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $watchfileIdleThen = if ($IsWindows) {
        @('cmd.exe', '/c', 'exit', '0')
    }
    else {
        @('sh', '-c', 'exit 0')
    }
    Invoke-Case -Name '--initial --then 启动即跑后空闲 124' -Exe $Watchfile -Expect 124 `
        -CliArgs (@($watchfileReadme, '--once', '--timeout', '200ms', '--initial', '--then', '--') + $watchfileIdleThen) `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    $hashName = '--hash --once 写入后带 hex 可结束'
    $hashCmd = 'watchfile <tmp> --hash --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $hashName; Command = $hashCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-hash-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--hash', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            [System.IO.File]::WriteAllBytes((Join-Path $tmp 'probe.txt'), [byte[]](0x61, 0x62, 0x63))
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $h = [string]$o.result.hash
                    if ($o.ok -eq $true -and $h -match '^[0-9a-f]{64}$') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 result.hash 不是 64 位小写 hex' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $hashName; Command = $hashCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $diffName = '--diff --once 改一行后 diff 含该行可结束'
    $diffCmd = 'watchfile <tmp> --diff --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $diffName; Command = $diffCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-diff-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $keep = Join-Path $tmp 'keep.txt'
            [System.IO.File]::WriteAllText($keep, "line1`nold`nline3`n")
            Start-Sleep -Milliseconds 400
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--diff', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            # 打开已有文件并一次写入更长内容，避免 Create 先截断触发空文件事件。
            $diffBytes = [System.Text.UTF8Encoding]::new($false).GetBytes("line1`nCHANGED_LINE`nline3`n")
            $diffStream = [System.IO.File]::Open($keep, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite)
            try {
                $diffStream.Write($diffBytes, 0, $diffBytes.Length)
                $diffStream.Flush()
            }
            finally { $diffStream.Dispose() }
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $d = [string]$o.result.diff
                    if ($o.ok -eq $true -and $d -match 'CHANGED_LINE') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 result.diff 未含 CHANGED_LINE' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $diffName; Command = $diffCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $pollName = '--poll 写入后看到事件'
    $pollCmd = 'watchfile <tmp> --poll 100ms --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $pollName; Command = $pollCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-poll-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--poll', '100ms', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 400
            Set-Content -LiteralPath (Join-Path $tmp 'probe.txt') -Value 'hi' -Encoding utf8NoBOM
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $pathText = [string]$o.result.path
                    if ($o.ok -eq $true -and $o.result.backend -eq 'poll' -and $pathText -match 'probe\.txt' -and $pathText -notmatch '\\') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 JSON 不是 poll 的 probe.txt' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $pollName; Command = $pollCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
