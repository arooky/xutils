# ---------------------------------------------------------------- dnsx 用例

if ($needDnsx) {
    Write-Section 'dnsx'

    Invoke-Case -Name '--version 输出' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'dnsx 0.13.0' }

    Invoke-Case -Name '--help 含示例' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'dnsx localhost' -and $r.StdOut -match 'dnsx --json localhost' -and $r.StdOut -match 'dnsx --type A localhost' -and $r.StdOut -match '--compare-system' -and $r.StdOut -match '--repeat 2' -and $r.StdOut -match '--ttl' -and $r.StdOut -match 'dnsx --jobs 4 --type A -' -and $r.StdOut -match '--completion' }

    Invoke-Case -Name 'localhost 解析' -Exe $Dnsx -Expect 0 `
        -CliArgs @('localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut -match 'elapsed:' }

    Invoke-Case -Name '--json localhost' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--json', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'dnsx' -and $o.command -eq 'dnsx' -and
                $null -ne $o.result.records -and $o.result.records.Count -gt 0
        }

    Invoke-Case -Name '非法 --server 退出 3' -Exe $Dnsx -Expect 3 `
        -CliArgs @('--server', 'bad server', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '无 --server 却 --compare-system 退出 2' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--compare-system', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '非法 --repeat 退出 3' -Exe $Dnsx -Expect 3 `
        -CliArgs @('--repeat', '1', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '无 --server 却 --ttl 退出 2' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--ttl', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name 'stdin 批量 localhost' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--type', 'A', '-') `
        -StdIn @('localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut -match 'localhost' -and $r.StdOut -match 'elapsed:' }

    Invoke-Case -Name 'stdin 批量与 --repeat 互斥' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--repeat', '2', '-') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '非法 jobs JSON 保留输入错误' -Exe $Dnsx -Expect 3 `
        -CliArgs @('--json', '--jobs', '0', '-') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.version -eq '0.13.0' -and $o.ok -eq $false -and $null -eq $o.result -and
                $o.error.code -eq 'invalid_input' -and $r.StdErr -notmatch 'io_error'
        }

    Invoke-Case -Name '未知 flag JSON 保留用法错误' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--nope', '--json', '-') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'usage_error' -and
                $r.StdErr -match 'dnsx --help' -and $r.StdErr -notmatch 'io_error'
        }

    Invoke-Case -Name '单名字 jobs 人类错误仅 stderr' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--jobs', '1', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr -match '--jobs' -and $r.StdErr -notmatch 'io_error' }

    $stubName = if ($IsWindows) { 'dnsx-stub.exe' } else { 'dnsx-stub' }
    $stubBin = Join-Path $GoRoot "dist/$stubName"
    $stubSkip = $DnsxSkipReason
    if ($Dnsx -and (Test-Path -LiteralPath $Dnsx) -and (Get-Command go -ErrorAction SilentlyContinue)) {
        Write-Note "构建：go -C `"$GoRoot`" build -o dist/$stubName ./internal/dnsx/dnstest/cmdstub"
        go -C $GoRoot build -o "dist/$stubName" ./internal/dnsx/dnstest/cmdstub 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "go build dnsx-stub 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
            exit 1
        }
    }
    else {
        $stubBin = $null
        if (-not $stubSkip) { $stubSkip = 'dnsx 测试桩未构建' }
    }

    $stubNameCase = '--server 指向本机测试桩'
    $stubCmd = 'dnsx --json --type A --server <stub> dnsx-stub.test'
    $compareNameCase = '--server + --compare-system 指向本机测试桩'
    $compareCmd = 'dnsx --json --type A --server <stub> --compare-system localhost'
    $mxNameCase = '--json --type MX 指向本机测试桩'
    $mxCmd = 'dnsx --json --type MX --server <stub> dnsx-stub.test'
    $nxNameCase = 'stdin 批量 NXDOMAIN 指向本机测试桩'
    $nxCmd = 'dnsx --json --type A --server <stub> -'
    $cnameNameCase = '--server + --cname 指向本机测试桩'
    $cnameCmd = 'dnsx --json --type A --server <stub> --cname alias.dnsx-stub.test'
    $repeatNameCase = '--server + --repeat 2 指向本机测试桩'
    $repeatCmd = 'dnsx --json --type A --server <stub> --repeat 2 dnsx-stub.test'
    $ttlNameCase = '--server + --ttl 指向本机测试桩'
    $ttlCmd = 'dnsx --json --type A --server <stub> --ttl dnsx-stub.test'
    $ptrNameCase = '--server + --type PTR 指向本机测试桩'
    $ptrCmd = 'dnsx --json --type PTR --server <stub> 127.0.0.1'
    $soaNameCase = '--server + --type SOA 指向本机测试桩'
    $soaCmd = 'dnsx --json --type SOA --server <stub> dnsx-stub.test'
    $batchNameCase = 'stdin 批量指向本机测试桩'
    $batchCmd = 'dnsx --json --type A --server <stub> -'
    $jobsNameCase = 'stdin 批量 --jobs 4 指向本机测试桩'
    $jobsCmd = 'dnsx --jobs 4 --json --type A --server <stub> -'
    if (-not $Dnsx -or -not (Test-Path -LiteralPath $Dnsx) -or -not $stubBin -or -not (Test-Path -LiteralPath $stubBin)) {
        $script:Results.Add([pscustomobject]@{
            Name = $stubNameCase; Command = $stubCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $compareNameCase; Command = $compareCmd; Expected = '1'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $cnameNameCase; Command = $cnameCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $repeatNameCase; Command = $repeatCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $ttlNameCase; Command = $ttlCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $ptrNameCase; Command = $ptrCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $soaNameCase; Command = $soaCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $batchNameCase; Command = $batchCmd; Expected = '4'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $jobsNameCase; Command = $jobsCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $mxNameCase; Command = $mxCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $nxNameCase; Command = $nxCmd; Expected = '4'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('dnsx-stub-smoke-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        $outFile = Join-Path $tmp 'addr.txt'
        $errFile = Join-Path $tmp 'err.txt'
        $p = $null
        try {
            $p = Start-Process -FilePath $stubBin -WorkingDirectory $tmp `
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
                    Name = $stubNameCase; Command = $stubCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $compareNameCase; Command = $compareCmd; Expected = '1'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $cnameNameCase; Command = $cnameCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $repeatNameCase; Command = $repeatCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $ttlNameCase; Command = $ttlCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $ptrNameCase; Command = $ptrCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $soaNameCase; Command = $soaCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $batchNameCase; Command = $batchCmd; Expected = '4'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $jobsNameCase; Command = $jobsCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $mxNameCase; Command = $mxCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $nxNameCase; Command = $nxCmd; Expected = '4'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
            }
            else {
                Invoke-Case -Name $stubNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            @($o.result.PSObject.Properties.Name) -notcontains 'cname' -and
                            (@($o.result.records | ForEach-Object { $_.PSObject.Properties.Name }) -notcontains 'ttl')
                    }
                Invoke-Case -Name $compareNameCase -Exe $Dnsx -Expect 1 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--compare-system', 'localhost') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；系统侧为 localhost，桩对未知名 NXDOMAIN，集合不同退出 1" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $sys = @($o.result.system | ForEach-Object { $_.value })
                        $o.ok -eq $false -and $o.version -eq '0.13.0' -and
                            $o.error.code -eq 'mismatch' -and $o.result.match -eq $false -and
                            $o.result.server -eq $addr -and
                            $o.result.name -eq 'localhost' -and
                            ($sys -contains '127.0.0.1')
                    }
                Invoke-Case -Name $cnameNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--cname', 'alias.dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；CNAME 链 + records 仍为 A" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.records | ForEach-Object { $_.type }) -contains 'A' -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            @($o.result.cname) -contains 'dnsx-stub.test.'
                    }
                Invoke-Case -Name $repeatNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--repeat', '2', 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--repeat 2 两次相同 match=true" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                            $o.result.server -eq $addr -and
                            $o.result.match -eq $true -and
                            $o.result.requested -eq 2 -and $o.result.completed -eq 2 -and
                            @($o.result.attempts).Count -eq 2 -and
                            $o.result.attempts[0].status -ceq 'completed' -and
                            $o.result.attempts[1].status -ceq 'completed' -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1'
                    }
                Invoke-Case -Name $ttlNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--ttl', 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--ttl 写入 records[].ttl=300" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            @($o.result.records | ForEach-Object { $_.ttl }) -contains 300
                    }
                Invoke-Case -Name $ptrNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'PTR', '--server', $addr, '127.0.0.1') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--type PTR 对 127.0.0.1 写成 arpa 再查" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                            $o.result.server -eq $addr -and
                            $o.result.name -eq '127.0.0.1' -and
                            @($o.result.types) -contains 'PTR' -and
                            @($o.result.records | ForEach-Object { $_.type }) -contains 'PTR' -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains 'localhost.'
                    }
                Invoke-Case -Name $soaNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'SOA', '--server', $addr, 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--type SOA 锁死权威字段" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $rec = @($o.result.records)[0]
                        $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.types) -contains 'SOA' -and
                            $rec.type -eq 'SOA' -and
                            $rec.mname -eq 'ns.dnsx-stub.test.' -and
                            $rec.rname -eq 'hostmaster.dnsx-stub.test.' -and
                            $rec.serial -eq 2026010101 -and
                            $rec.refresh -eq 3600 -and
                            $rec.retry -eq 600 -and
                            $rec.expire -eq 86400 -and
                            $rec.minimum -eq 300 -and
                            $rec.value -eq 'ns.dnsx-stub.test. hostmaster.dnsx-stub.test. 2026010101 3600 600 86400 300'
                    }
                Invoke-Case -Name $batchNameCase -Exe $Dnsx -Expect 4 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '-') `
                    -StdIn @('dnsx-stub.test', 'nx.dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；成功后 NXDOMAIN，聚合退出码 4" `
                    -Validate { param($r)
                        $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_.Trim() })
                        if ($lines.Count -ne 2) { return $false }
                        $ok = $lines[0] | ConvertFrom-Json
                        $nx = $lines[1] | ConvertFrom-Json
                        $ok.ok -eq $true -and $ok.version -eq '0.13.0' -and $ok.result.name -eq 'dnsx-stub.test' -and
                            @($ok.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            $nx.ok -eq $false -and $nx.error.code -eq 'not_found' -and $nx.result.name -eq 'nx.dnsx-stub.test'
                    }
                Invoke-Case -Name $jobsNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--jobs', '4', '--json', '--type', 'A', '--server', $addr, '-') `
                    -StdIn @('dnsx-stub.test', 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--jobs 4 仍按输入顺序输出重复名字" `
                    -Validate { param($r)
                        $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_.Trim() })
                        if ($lines.Count -ne 2) { return $false }
                        $first = $lines[0] | ConvertFrom-Json
                        $second = $lines[1] | ConvertFrom-Json
                        $first.ok -eq $true -and $first.version -eq '0.13.0' -and $first.result.name -eq 'dnsx-stub.test' -and
                            $second.ok -eq $true -and $second.version -eq '0.13.0' -and $second.result.name -eq 'dnsx-stub.test'
                    }
                Invoke-Case -Name $mxNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'MX', '--server', $addr, 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；MX 不访问系统解析器" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                            @($o.result.types) -contains 'MX' -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '10 mail.dnsx-stub.test.'
                    }
                Invoke-Case -Name $nxNameCase -Exe $Dnsx -Expect 4 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '-') `
                    -StdIn @('nx.dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；.test NXDOMAIN 不访问系统解析器" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $false -and $o.version -eq '0.13.0' -and
                            $o.error.code -eq 'not_found' -and $o.result.name -eq 'nx.dnsx-stub.test'
                    }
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
