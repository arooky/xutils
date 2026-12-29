# ---------------------------------------------------------------- portcheck 用例

if ($needPortcheck) {
    Write-Section 'portcheck'

    Invoke-Case -Name '--version 输出' -Exe $Portcheck -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'portcheck 0.5.0' }

    Invoke-Case -Name '--help 含示例' -Exe $Portcheck -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'portcheck 127\.0\.0\.1:1' -and $r.StdOut -match 'portcheck --udp 127\.0\.0\.1:1' -and $r.StdOut -match '\| portcheck -q -' -and $r.StdOut -match 'portcheck 127\.0\.0\.1:8080' -and $r.StdOut -match '\| portcheck -\r?\n' }

    Invoke-Case -Name '关闭端口 host:port' -Exe $Portcheck -Expect 1 `
        -CliArgs @('127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match 'refused' }

    Invoke-Case -Name '关闭端口 host port' -Exe $Portcheck -Expect 1 `
        -CliArgs @('127.0.0.1', '1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match 'refused' }

    Invoke-Case -Name '--json 关闭端口' -Exe $Portcheck -Expect 1 `
        -CliArgs @('--json', '127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'portcheck' -and $o.command -eq 'portcheck' -and
                $o.version -eq '0.5.0' -and
                $o.result.status -eq 'refused' -and $o.result.reachable -eq $false -and $o.error.code -eq 'unreachable'
        }

    Invoke-Case -Name '--ipv4 本机回环关闭端口' -Exe $Portcheck -Expect 1 `
        -CliArgs @('--ipv4', '127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match 'refused' }

    Invoke-Case -Name '--udp 关闭端口' -Exe $Portcheck -Expect 1 `
        -CliArgs @('--udp', '127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match '  (refused|no_reply)  ' }

    # v0.4 stdin 批处理：本机监听器（通）+ 先监听再关闭的端口（不通），只用 localhost。
    $pcOpen = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $pcOpen.Start()
    try {
        $pcOpenAddr = "127.0.0.1:$($pcOpen.LocalEndpoint.Port)"
        $pcGone = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $pcGone.Start()
        $pcClosedAddr = "127.0.0.1:$($pcGone.LocalEndpoint.Port)"
        $pcGone.Stop()

        Invoke-Case -Name '单目标受控监听成功' -Exe $Portcheck -Expect 0 `
            -CliArgs @($pcOpenAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r) $r.StdOut.StartsWith("$pcOpenAddr  open  ") -and $r.StdErr -eq '' }

        Invoke-Case -Name 'stdin 批处理 -q 监听器 + 关闭端口' -Exe $Portcheck -Expect 1 `
            -CliArgs @('-q', '-') -StdIn @($pcOpenAddr, $pcClosedAddr, $pcOpenAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r) $r.StdOut -ceq "open`nrefused`nopen" }

        Invoke-Case -Name 'stdin 批处理 --json JSONL' -Exe $Portcheck -Expect 1 `
            -CliArgs @('--json', '-') -StdIn @($pcOpenAddr, $pcClosedAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut -split "`n" | Where-Object { $_ })
                $o = @($lines | ForEach-Object { $_ | ConvertFrom-Json })
                $lines.Count -eq 2 -and $o[0].version -eq '0.5.0' -and $o[0].ok -eq $true -and
                    $o[0].result.status -eq 'open' -and $o[1].result.status -eq 'refused' -and
                    $o[1].ok -eq $false -and $o[1].error.code -eq 'unreachable' -and
                    $o[1].result.target -eq $pcClosedAddr
            }

        Invoke-Case -Name 'stdin 批处理全通退出 0' -Exe $Portcheck -Expect 0 `
            -CliArgs @('--no-color', '-') -StdIn @($pcOpenAddr, $pcOpenAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r) @($r.StdOut -split "`n" | Where-Object { $_ -match '  open  ' }).Count -eq 2 }

        $pcBad = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $pcBad.Start()
        try {
            $pcBadAddr = "127.0.0.1:$($pcBad.LocalEndpoint.Port)"
            Invoke-Case -Name 'stdin 批处理坏行零探测退出 3' -Exe $Portcheck -Expect 3 `
                -CliArgs @('--json', '-') -StdIn @($pcBadAddr, '127.0.0.1 80') `
                -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $null -eq $o.result -and $o.error.code -eq 'invalid_input' -and
                        $o.error.message -match '第 2 行' -and -not $pcBad.Pending()
                }
        }
        finally {
            $pcBad.Stop()
        }
    }
    finally {
        $pcOpen.Stop()
    }

    Invoke-Case -Name '- 与其它位置参数同用退出 2' -Exe $Portcheck -Expect 2 `
        -CliArgs @('-', '80') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason

    $udpStubName = if ($IsWindows) { 'portcheck-udp-stub.exe' } else { 'portcheck-udp-stub' }
    $udpStubBin = Join-Path $GoRoot "dist/$udpStubName"
    $udpStubSkip = $PortcheckSkipReason
    if ($Portcheck -and (Test-Path -LiteralPath $Portcheck) -and (Get-Command go -ErrorAction SilentlyContinue)) {
        Write-Note "构建：go -C `"$GoRoot`" build -o dist/$udpStubName ./internal/portcheck/udptest/cmdstub"
        go -C $GoRoot build -o "dist/$udpStubName" ./internal/portcheck/udptest/cmdstub 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "go build portcheck-udp-stub 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
            exit 1
        }
    }
    else {
        $udpStubBin = $null
        if (-not $udpStubSkip) { $udpStubSkip = 'portcheck UDP 测试桩未构建' }
    }

    $udpStubNameCase = '--udp 本机应答桩'
    $udpStubCmd = 'portcheck --udp <stub>'
    if (-not $Portcheck -or -not (Test-Path -LiteralPath $Portcheck) -or -not $udpStubBin -or -not (Test-Path -LiteralPath $udpStubBin)) {
        $script:Results.Add([pscustomobject]@{
            Name = $udpStubNameCase; Command = $udpStubCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $udpStubSkip; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('portcheck-udp-stub-smoke-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        $outFile = Join-Path $tmp 'addr.txt'
        $errFile = Join-Path $tmp 'err.txt'
        $p = $null
        try {
            $p = Start-Process -FilePath $udpStubBin -WorkingDirectory $tmp `
                -RedirectStandardOutput $outFile -RedirectStandardError $errFile `
                -NoNewWindow -PassThru
            $addr = $null
            for ($i = 0; $i -lt 50; $i++) {
                Start-Sleep -Milliseconds 100
                if (Test-Path -LiteralPath $outFile) {
                    $line = ([string](Get-Content -LiteralPath $outFile -Raw -ErrorAction SilentlyContinue)).Trim()
                    if ($line -match '^\d+\.\d+\.\d+\.\d+:\d+$') {
                        $addr = $line
                        break
                    }
                }
                if ($p.HasExited) { break }
            }
            if (-not $addr) {
                $errText = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $udpStubNameCase; Command = $udpStubCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
            }
            else {
                Invoke-Case -Name $udpStubNameCase -Exe $Portcheck -Expect 0 `
                    -CliArgs @('--udp', $addr) `
                    -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
                    -Note "桩 $addr" `
                    -Validate { param($r) $r.StdOut -match '  reply  ' }
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000) | Out-Null
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
