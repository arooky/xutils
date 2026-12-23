# ---------------------------------------------------------------- waitx 用例

if ($needWaitx) {
    Write-Section 'waitx'

    $missing = Join-Path $Fixtures 'no-such-waitx-file'

    Invoke-Case -Name '--version 输出' -Exe $Waitx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'waitx 0.11.2' }

    Invoke-Case -Name '--help 含示例' -Exe $Waitx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'waitx --once file \.' }

    Invoke-Case -Name '--once file . 就绪' -Exe $Waitx -Expect 0 `
        -CliArgs @('--once', 'file', '.') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'file' -and $r.StdOut -match 'ready' }

    Invoke-Case -Name '--json --once file .' -Exe $Waitx -Expect 0 `
        -CliArgs @('--json', '--once', 'file', '.') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'waitx' -and $o.command -eq 'waitx' -and
                $o.result.kind -eq 'file' -and $o.result.satisfied -eq $true
        }

    Invoke-Case -Name '--once tcp 关闭端口' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', 'tcp', '127.0.0.1:1') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '短超时缺文件' -Exe $Waitx -Expect 124 `
        -CliArgs @('--timeout', '50ms', '--interval', '10ms', 'file', $missing) `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    # Linux不保证设置TEMP；使用平台API和唯一名称，避免并行smoke共享文件。
    $ready = Join-Path ([System.IO.Path]::GetTempPath()) ("waitx-ready-" + [guid]::NewGuid().ToString('n') + '.txt')
    try {
        Set-Content -LiteralPath $ready -Value 'ok' -Encoding utf8
        Invoke-Case -Name '文件出现后执行命令' -Exe $Waitx -Expect 0 `
            -CliArgs @('--timeout', '5s', 'file', $ready, '--', 'hostname') `
            -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
            -Validate { param($r) -not [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        Remove-Item -LiteralPath $ready -Force -ErrorAction SilentlyContinue
    }

    Invoke-Case -Name '--invert --once 文件不存在' -Exe $Waitx -Expect 0 `
        -CliArgs @('--invert', '--once', 'file', $missing) `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'ready' }

    Invoke-Case -Name '--invert --once 文件存在' -Exe $Waitx -Expect 1 `
        -CliArgs @('--invert', '--once', 'file', '.') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '--once pid 不存在' -Exe $Waitx -Expect 0 `
        -CliArgs @('--once', 'pid', '999999') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'pid' -and $r.StdOut -match 'ready' }

    $waitxHttpListener = $null
    $waitxHttpPs = $null
    $waitxHttpAsync = $null
    $waitxHttpPort = 0
    if ($Waitx -and (Test-Path -LiteralPath $Waitx)) {
        foreach ($tryPort in (Get-Random -Minimum 18000 -Maximum 19000 -Count 8)) {
            $candidate = [System.Net.HttpListener]::new()
            $candidate.Prefixes.Add("http://127.0.0.1:$tryPort/")
            try {
                $candidate.Start()
                $waitxHttpListener = $candidate
                $waitxHttpPort = [int]$tryPort
                break
            }
            catch {
                try { $candidate.Close() } catch {}
            }
        }
    }
    if ($waitxHttpListener) {
        $waitxHttpPs = [powershell]::Create()
        [void]$waitxHttpPs.AddScript({
            param($l)
            while ($l.IsListening) {
                try {
                    $ctx = $l.GetContext()
                    $ctx.Response.StatusCode = 200
                    $ctx.Response.Close()
                }
                catch {
                    break
                }
            }
        }).AddArgument($waitxHttpListener)
        $waitxHttpAsync = $waitxHttpPs.BeginInvoke()
        try {
            Invoke-Case -Name '--once --method HEAD 本地 http' -Exe $Waitx -Expect 0 `
                -CliArgs @('--once', '--method', 'HEAD', 'http', "http://127.0.0.1:$waitxHttpPort/") `
                -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
                -Validate { param($r) $r.StdOut -match 'http' -and $r.StdOut -match 'ready' }
        }
        finally {
            try { $waitxHttpListener.Stop() } catch {}
            try { $waitxHttpListener.Close() } catch {}
            if ($waitxHttpPs -and $waitxHttpAsync) {
                try { $waitxHttpPs.EndInvoke($waitxHttpAsync) } catch {}
            }
            if ($waitxHttpPs) { try { $waitxHttpPs.Dispose() } catch {} }
        }
    }
    else {
        Invoke-Case -Name '--once --method HEAD 本地 http' -Exe $Waitx -Expect 0 `
            -CliArgs @('--once', '--method', 'HEAD', 'http', 'http://127.0.0.1:1/') `
            -RequiresPath (Join-Path $Fixtures 'no-such-waitx-http-stub') `
            -SkipReason '本机 HttpListener 无法绑定环回地址，HEAD 用例跳过'
    }

    $unixMissing = Join-Path $Fixtures 'no-such-waitx.sock'
    $unixSkipReason = $null
    if ($Waitx -and (Test-Path -LiteralPath $Waitx)) {
        $null = & $Waitx --json --once unix $unixMissing 2>&1
        if ($LASTEXITCODE -eq 3) {
            $unixSkipReason = '本机不支持 AF_UNIX，unix --once 用例跳过'
        }
    }
    if ($unixSkipReason) {
        Invoke-Case -Name '--once unix 不存在路径' -Exe $Waitx -Expect 1 `
            -CliArgs @('--once', 'unix', $unixMissing) `
            -RequiresPath (Join-Path $Fixtures 'no-such-waitx-unix-stub') `
            -SkipReason $unixSkipReason
    }
    else {
        Invoke-Case -Name '--once unix 不存在路径' -Exe $Waitx -Expect 1 `
            -CliArgs @('--once', 'unix', $unixMissing) `
            -RequiresPath $Waitx -SkipReason $WaitxSkipReason
    }

    Invoke-Case -Name '--once name 不存在进程' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', 'name', 'no-such-waitx-proc-xyz') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '--once udp 关闭高位端口' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', '--timeout', '2s', 'udp', '127.0.0.1:59999') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '--once --user http 关闭端口' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', '--user', 'waitx:secret', 'http', 'http://127.0.0.1:1/') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
