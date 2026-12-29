# ---------------------------------------------------------------- ownx 用例

if ($needOwnx) {
    Write-Section 'ownx'

    foreach ($ownxShell in 'bash','zsh','pwsh') {
        Invoke-Case -Name "生成 $ownxShell 静态补全" -Exe $Ownx -Expect 0 `
            -CliArgs @('--completion', $ownxShell) `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $markers = @{bash='complete -F _ownx ownx'; zsh='compdef _ownx ownx'; pwsh='Register-ArgumentCompleter -Native -CommandName ownx'}
                $r.StdErr.Length -eq 0 -and $r.StdOut.Contains($markers[$ownxShell]) -and
                    $r.StdOut.Contains('--diagnostics') -and $r.StdOut.Contains('--completion')
            }
    }

    Invoke-Case -Name '生成脚本拒绝混合 JSON' -Exe $Ownx -Expect 2 `
        -CliArgs @('--json','--completion','bash') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Contains('--completion') }

    Invoke-Case -Name '-V 输出版本' -Exe $Ownx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -ceq 'ownx 0.14.0' -and $r.StdErr.Length -eq 0 }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $idleListener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $idleListener.Start()
        $idlePort = $idleListener.LocalEndpoint.Port
        $idleListener.Stop()

        Invoke-Case -Name '诊断仅报告可见范围内的未见结果' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', 'port', "$idlePort", '--diagnostics') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $d = $o.diagnostics
                $r.StdErr.Length -eq 0 -and $o.ok -eq $false -and $null -eq $o.result -and
                    $o.error.code -ceq 'no_listener' -and $d.scope -ceq 'tcp_listeners' -and
                    $d.limited -is [bool] -and (
                        (!$d.limited -and $d.observation -ceq 'not_observed' -and $d.reason -ceq 'visible_scope') -or
                        ($d.limited -and $d.observation -ceq 'unknown' -and $d.reason -cin 'permission_denied','partial_read')
                    )
            }

        Invoke-Case -Name '无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @("$idlePort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name '--json envelope 无人听' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', "$idlePort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.tool -eq 'ownx' -and $o.command -eq 'ownx' -and
                    $o.error.code -eq 'no_listener'
            }

        Invoke-Case -Name 'port 别名无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('port', "$idlePort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }
    else {
        Invoke-Case -Name '无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name '--json envelope 无人听' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name 'port 别名无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('port', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxListener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $ownxListener.Start()
        try {
            $ownxPort = $ownxListener.LocalEndpoint.Port
            Invoke-Case -Name '帮助示例诊断确认自建监听者' -Exe $Ownx -Expect 0 `
                -CliArgs @('--diagnostics', '--json', 'port', "$ownxPort") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $d = $o.diagnostics
                    $r.StdErr.Length -eq 0 -and $o.ok -eq $true -and $o.version -ceq '0.14.0' -and
                        $o.result.port -eq $ownxPort -and $o.result.listeners.pid -contains $PID -and
                        $d.observation -ceq 'observed' -and $d.scope -ceq 'tcp_listeners' -and
                        $d.limited -is [bool] -and (
                            (!$d.limited -and $d.reason -ceq 'visible_scope') -or
                            ($d.limited -and $d.reason -cin 'permission_denied','partial_read','owner_unknown')
                        )
                }
            Invoke-Case -Name '说明自建监听的归属与证据来源' -Exe $Ownx -Expect 0 `
                -CliArgs @('--explain', '--json', 'port', "$ownxPort") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $e = $o.diagnostics.evidence
                    $local = @($e.bindings | Where-Object {
                        $_.address -ceq '127.0.0.1' -and $_.family -ceq 'ipv4' -and $_.port -eq $ownxPort
                    })
                    $r.StdErr.Length -eq 0 -and $o.ok -and $e.matches -eq $o.result.listener_count -and
                        $local.Count -eq 1 -and $local[0].confirmed_pids -contains $PID -and $local[0].unresolved -eq 0 -and
                        $e.confirmed_pids -contains $PID -and $e.unresolved -eq 0 -and
                        $e.source -ceq $(if ($IsWindows) { 'ip_helper' } else { 'proc_net_fd' }) -and
                        $e.explanation.Length -gt 0 -and $e.limitation.Length -gt 0
                }
            Invoke-Case -Name '本机监听退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', "$ownxPort") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.tool -eq 'ownx' -and
                        $o.result.port -eq $ownxPort -and $o.result.listener_count -ge 1
                }

            Invoke-Case -Name 'port 别名 JSON 本机监听退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'port', "$ownxPort") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.tool -eq 'ownx' -and $o.command -eq 'ownx' -and
                        $o.result.port -eq $ownxPort -and $o.result.listener_count -ge 1 -and
                        ($null -eq $o.result.PSObject.Properties['holders'])
                }

            Invoke-Case -Name 'pid 查自身本机监听退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'pid', "$PID") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.tool -eq 'ownx' -and $o.command -eq 'pid' -and
                        $o.result.pid -eq $PID -and $o.result.listener_count -ge 1 -and
                        (@($o.result.listeners) | Where-Object { $_.port -eq $ownxPort -and $_.proto -eq 'tcp' }).Count -ge 1
                }
        }
        finally {
            $ownxListener.Stop()
        }
    }
    else {
        Invoke-Case -Name '本机监听退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
        Invoke-Case -Name 'port 别名 JSON 本机监听退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'port', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
        Invoke-Case -Name 'pid 查自身本机监听退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'pid', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'file 不存在退出 4' -Exe $Ownx -Expect 4 `
        -CliArgs @('file', '__ownx_no_such_file__') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxFree = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-smoke-free-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        [System.IO.File]::WriteAllText($ownxFree, 'ownx')
        try {
            Invoke-Case -Name 'file 无人占用退出 1' -Exe $Ownx -Expect 1 `
                -CliArgs @('--json', 'file', $ownxFree) `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'file' -and $o.error.code -eq 'no_holder'
                }
        }
        finally {
            Remove-Item -LiteralPath $ownxFree -ErrorAction SilentlyContinue
        }

        $ownxHeld = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-smoke-hold-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        [System.IO.File]::WriteAllText($ownxHeld, 'ownx')
        $ownxFs = $null
        try {
            $ownxFs = [System.IO.File]::Open($ownxHeld, 'Open', 'ReadWrite', 'ReadWrite')
            Invoke-Case -Name 'file 占用退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'file', $ownxHeld) `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.command -eq 'file' -and $o.result.holder_count -ge 1
                }
        }
        finally {
            if ($ownxFs) { $ownxFs.Dispose() }
            Remove-Item -LiteralPath $ownxHeld -ErrorAction SilentlyContinue
        }
    }
    else {
        Invoke-Case -Name 'file 无人占用退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', 'file', '__ownx_no_such_file__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
        Invoke-Case -Name 'file 占用退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'file', '__ownx_no_such_file__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'dll 无人加载退出 1' -Exe $Ownx -Expect 1 `
        -CliArgs @('--json', 'dll', '__ownx_no_such_dll__.dll') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'dll' -and $o.error.code -eq 'no_holder'
        }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxDllName = [System.IO.Path]::GetFileName($Ownx)
        Invoke-Case -Name 'dll 自身模块退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'dll', $ownxDllName) `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'dll' -and $o.result.holder_count -ge 1
            }
    }
    else {
        Invoke-Case -Name 'dll 自身模块退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'dll', 'ownx.exe') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    if ($IsWindows) {
        Invoke-Case -Name 'service 不存在退出 4' -Exe $Ownx -Expect 4 `
            -CliArgs @('service', '__ownx_no_such_service__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name 'service JSON 不存在' -Exe $Ownx -Expect 4 `
            -CliArgs @('--json', 'service', '__ownx_no_such_service__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'not_found'
            }

        $ownxSvc = $null
        if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
            foreach ($n in @('EventLog', 'RpcSs')) {
                $svc = Get-Service -Name $n -ErrorAction SilentlyContinue
                if ($svc -and $svc.Status -eq 'Running') {
                    $ownxSvc = $n
                    break
                }
            }
        }
        if ($ownxSvc) {
            Invoke-Case -Name 'service 本机常见服务退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'service', $ownxSvc) `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.command -eq 'service' -and
                        $o.result.service -eq $ownxSvc -and $o.result.pid -ne 0 -and
                        ($null -eq $o.result.PSObject.Properties['holders']) -and
                        ($null -eq $o.result.PSObject.Properties['listeners'])
                }
        }
        else {
            Invoke-Case -Name 'service 本机常见服务退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'service', 'EventLog') `
                -RequiresPath '__ownx_no_running_service__' `
                -SkipReason '本机 EventLog/RpcSs 未运行或不存在，service 成功路径 skip'
        }
    }
    else {
        $ownxSystemd = Test-Path -LiteralPath '/run/systemd/system'
        if (-not $ownxSystemd) {
            Invoke-Case -Name 'service 未检测到 systemd 退出 3' -Exe $Ownx -Expect 3 `
                -CliArgs @('service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r) $r.StdErr -match '未检测到 systemd' }

            Invoke-Case -Name 'service JSON 未检测到 systemd' -Exe $Ownx -Expect 3 `
                -CliArgs @('--json', 'service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'unsupported_platform' -and
                        $o.error.message -match '未检测到 systemd'
                }

            Invoke-Case -Name 'service 本机常见服务退出 0' -Exe $Ownx -Expect 3 `
                -CliArgs @('--json', 'service', 'EventLog') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'unsupported_platform'
                }
        }
        else {
            Invoke-Case -Name 'service 不存在退出 4' -Exe $Ownx -Expect 4 `
                -CliArgs @('service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason

            Invoke-Case -Name 'service JSON 不存在' -Exe $Ownx -Expect 4 `
                -CliArgs @('--json', 'service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'not_found'
                }

            $ownxUnit = $null
            if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
                $ownxListed = & systemctl list-units --type=service --state=running --no-legend --plain
                if ($LASTEXITCODE -eq 0) {
                    foreach ($ownxLine in @($ownxListed)) {
                        if ($ownxLine -match '^\s*(\S+)') {
                            $ownxUnit = $Matches[1]
                            break
                        }
                    }
                }
            }
            if (-not $Ownx -or -not (Test-Path -LiteralPath $Ownx)) {
                Invoke-Case -Name 'service 运行中单元退出 0' -Exe $Ownx -Expect 0 `
                    -CliArgs @('--json', 'service', 'systemd-journald') `
                    -RequiresPath $Ownx -SkipReason $OwnxSkipReason
            }
            elseif (-not $ownxUnit) {
                throw 'systemd 已启动，但 systemctl list-units 没有 running service'
            }
            else {
                Invoke-Case -Name 'service 运行中单元退出 0' -Exe $Ownx -Expect 0 `
                    -CliArgs @('--json', 'service', $ownxUnit) `
                    -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $svcPid = [uint32]$o.result.pid
                        $commPath = "/proc/$svcPid/comm"
                        $commOk = $false
                        if (Test-Path -LiteralPath $commPath) {
                            $comm = (Get-Content -LiteralPath $commPath -Raw).Trim()
                            $commOk = $o.result.name -eq $comm
                        }
                        $o.ok -eq $true -and $o.command -eq 'service' -and $o.result.service -eq $ownxUnit -and
                            $svcPid -ne 0 -and $commOk -and
                            ($null -eq $o.result.PSObject.Properties['holders']) -and
                            ($null -eq $o.result.PSObject.Properties['listeners'])
                    }
            }
        }
    }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxUdp = New-Object System.Net.Sockets.UdpClient(0)
        try {
            $ownxUdpPort = ([System.Net.IPEndPoint]$ownxUdp.Client.LocalEndPoint).Port
        }
        finally {
            $ownxUdp.Close()
        }
        Invoke-Case -Name 'udp 未占用高位端口退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', 'udp', "$ownxUdpPort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'udp' -and $o.error.code -eq 'no_holder'
            }
    }
    else {
        Invoke-Case -Name 'udp 未占用高位端口退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', 'udp', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'socket 非法 PID 退出 3' -Exe $Ownx -Expect 3 `
        -CliArgs @('socket', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason

    Invoke-Case -Name 'socket JSON 非法 PID command=socket' -Exe $Ownx -Expect 3 `
        -CliArgs @('--json', 'socket', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'socket' -and $o.error.code -eq 'invalid_input' -and $null -eq $o.result
        }

    Invoke-Case -Name 'socket JSON 后置仍是 socket' -Exe $Ownx -Expect 3 `
        -CliArgs @('socket', '--json', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -eq 'socket' -and $o.error.code -eq 'invalid_input'
        }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxSockListener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $ownxSockUdp = New-Object System.Net.Sockets.UdpClient(0)
        $ownxSockListener.Start()
        try {
            $ownxSockPort = $ownxSockListener.LocalEndpoint.Port
            $ownxSockUdpPort = ([System.Net.IPEndPoint]$ownxSockUdp.Client.LocalEndPoint).Port
            Invoke-Case -Name 'socket 查自身 LISTEN 与 UDP 退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'socket', "$PID") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.command -eq 'socket' -and $o.result.pid -eq $PID -and
                        $o.result.socket_count -ge 1 -and
                        (@($o.result.sockets) | Where-Object {
                            $_.proto -eq 'tcp' -and $_.state -eq 'LISTEN' -and $_.local.port -eq $ownxSockPort -and
                                $null -eq $_.remote
                        }).Count -ge 1 -and
                        (@($o.result.sockets) | Where-Object {
                            $_.proto -eq 'udp' -and $_.local.port -eq $ownxSockUdpPort -and
                                $null -eq $_.remote -and $null -eq $_.state
                        }).Count -ge 1
                }
        }
        finally {
            $ownxSockUdp.Close()
            $ownxSockListener.Stop()
        }
    }

    Invoke-Case -Name 'files 非法 PID 退出 3' -Exe $Ownx -Expect 3 `
        -CliArgs @('files', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason

    Invoke-Case -Name 'files JSON 非法 PID command=files' -Exe $Ownx -Expect 3 `
        -CliArgs @('--json', 'files', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'files' -and $o.error.code -eq 'invalid_input' -and $null -eq $o.result
        }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxFilesPath = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-smoke-files-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        $ownxFilesName = [System.IO.Path]::GetFileName($ownxFilesPath)
        $ownxFilesStream = $null
        try {
            $ownxFilesStream = [System.IO.File]::Open($ownxFilesPath, 'Create', 'ReadWrite', 'ReadWrite')
            Invoke-Case -Name 'files 持有临时文件退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'files', "$PID") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $hit = @($o.result.files) | Where-Object {
                        $_.kind -eq 'file' -and ([string]$_.path).EndsWith($ownxFilesName)
                    }
                    $o.ok -eq $true -and $o.command -eq 'files' -and $o.result.pid -eq $PID -and @($hit).Count -ge 1
                }
        }
        finally {
            if ($ownxFilesStream) { $ownxFilesStream.Dispose() }
            Remove-Item -LiteralPath $ownxFilesPath -ErrorAction SilentlyContinue
        }
    }
    else {
        Invoke-Case -Name 'files 持有临时文件退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'files', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'maps 缺参 command=maps' -Exe $Ownx -Expect 2 `
        -CliArgs @('--json', 'maps') -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $s = $r.StdOut; $o = $s | ConvertFrom-Json; $o.command -eq 'maps' -and $o.error.code -eq 'usage_error' -and $null -eq $o.result }
    Invoke-Case -Name 'maps JSON 后置非法 PID' -Exe $Ownx -Expect 3 `
        -CliArgs @('maps', '0', '--json') -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $s = $r.StdOut; $o = $s | ConvertFrom-Json; $o.command -eq 'maps' -and $o.error.code -eq 'invalid_input' }
    Invoke-Case -Name 'maps help 说明区间与两条示例' -Exe $Ownx -Expect 0 `
        -CliArgs @('maps', '--help') -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $s = $r.StdOut; $s.Contains('RSS') -and $s.Contains('ownx maps $PID') -and $s.Contains('ownx --json maps $$') }
    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxMapsPath = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-中文 maps-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        $ownxMapsName = [System.IO.Path]::GetFileName($ownxMapsPath)
        $ownxMapsView = $null
        try {
            $ownxMapsFile = [System.IO.File]::Open($ownxMapsPath, 'Create', 'ReadWrite', 'ReadWrite')
            $ownxMapsFile.SetLength(8192)
            try {
                $ownxMapsObject = [System.IO.MemoryMappedFiles.MemoryMappedFile]::CreateFromFile($ownxMapsFile, [NullString]::Value, 8192,
                    [System.IO.MemoryMappedFiles.MemoryMappedFileAccess]::ReadWrite,
                    [System.IO.HandleInheritability]::None, $true)
                try { $ownxMapsView = $ownxMapsObject.CreateViewAccessor() }
                finally { $ownxMapsObject.Dispose() }
            }
            finally { $ownxMapsFile.Dispose() }
            Invoke-Case -Name 'maps 原文件句柄关闭仍可见' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'maps', "$PID") -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate {
                    param($r)
                    $s = $r.StdOut
                    $o = $s | ConvertFrom-Json
                    $hit = @($o.result.maps | Where-Object { ([string]$_.path).EndsWith($ownxMapsName) -and $_.mapped_bytes -ge 8192 -and $_.start_address -match '^0x[0-9a-f]+$' })
                    $o.ok -eq $true -and $o.command -eq 'maps' -and $o.result.pid -eq $PID -and $hit.Count -ge 1
                }
        }
        finally {
            if ($ownxMapsView) { $ownxMapsView.Dispose() }
            Remove-Item -LiteralPath $ownxMapsPath -ErrorAction SilentlyContinue
        }
    }

}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
