# ---------------------------------------------------------------- kvx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 kvx 最小用例，不改已发布工具行为。
# 读文件是 I/O：夹具由 samples/generate.ps1 生成。

if ($needKvx) {
    Write-Section 'kvx'

    $appEnv = Join-Path $KvDir 'app.env'
    $appIni = Join-Path $KvDir 'app.ini'
    $appToml = Join-Path $KvDir 'app.toml'
    $devEnv = Join-Path $KvDir 'dev.env'
    $prodEnv = Join-Path $KvDir 'prod.env'

    Invoke-Case -Name '--version 输出' -Exe $Kvx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'kvx 0.8.1' }

    Invoke-Case -Name 'inspect 列键且不打印值' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'inspect', $appEnv) `
        -Validate { param($r)
            $r.StdOut -match 'DB_HOST' -and $r.StdOut -match 'PASSWORD' -and
                $r.StdOut -notmatch 's3cret' -and $r.StdOut -notmatch 'localhost'
        }

    Invoke-Case -Name 'get DB_HOST' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'get', $appEnv, 'DB_HOST') `
        -Validate { param($r) $r.StdOut -match 'localhost' }

    Invoke-Case -Name '--json inspect 形状' -Exe $Kvx -Expect 0 `
        -CliArgs @('--json', 'inspect', $appEnv) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.tool -eq 'kvx' -and $o.version -eq '0.8.1' -and
                $o.command -eq 'inspect' -and $o.ok -eq $true -and
                $null -eq $o.error -and $o.result.count -ge 1
        }

    Invoke-Case -Name 'get INI section 限定名' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'get', $appIni, 'database.host') `
        -Validate { param($r)
            $r.StdOut -match 'localhost' -and $r.StdOut -match 'database.host'
        }

    Invoke-Case -Name 'inspect --format toml' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'inspect', '--format', 'toml', $appToml) `
        -Validate { param($r)
            $r.StdOut -match 'database.host' -and $r.StdOut -match 'database.port' -and
                $r.StdOut -notmatch 'localhost'
        }

    Invoke-Case -Name '缺文件（资源不存在）' -Exe $Kvx -Expect 4 `
        -CliArgs @('inspect', 'no-such-kvx-file.env')

    Invoke-Case -Name 'diff 有差异' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', 'diff', $devEnv, $prodEnv)

    # 合成数据。默认人类轨不打印值。StdIn 由冒烟脚本写入后关闭；保持打开的双 stdin 拒绝在测试里覆盖。
    Invoke-Case -Name 'diff 左侧 stdin' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', 'diff', '-', $prodEnv) `
        -StdIn @('DEBUG=true', 'DB_HOST=localhost') `
        -Validate { param($r)
            $r.StdOut -match 'DEBUG' -and $r.StdOut -notmatch 'localhost' -and
                $r.StdOut -notmatch 'prod-secret' -and $r.StdOut -notmatch 'db.prod'
        }

    Invoke-Case -Name 'diff 右侧 stdin' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', '-q', 'diff', $devEnv, '-') `
        -StdIn @('DB_HOST=db.prod.example') `
        -Validate { param($r)
            $r.StdOut -match '(?m)^-DEBUG' -and $r.StdOut -match '(?m)^~DB_HOST' -and
                $r.StdOut -notmatch 'localhost' -and $r.StdOut -notmatch 'db.prod'
        }

    Invoke-Case -Name 'diff 两侧 stdin 为用法错误' -Exe $Kvx -Expect 2 `
        -CliArgs @('--json', 'diff', '-', '-') `
        -StdIn @('A=1') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -eq 'diff' -and $null -eq $o.result -and $o.error.code -eq 'usage'
        }

    Invoke-Case -Name 'completion bash 静态脚本' -Exe $Kvx -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -Validate { param($r)
            $r.StdOut -match '_kvx_complete' -and $r.StdOut -match 'inspect' -and
                $r.StdOut -notmatch "`r"
        }

    Invoke-Case -Name 'man 含版本且无 CR' -Exe $Kvx -Expect 0 `
        -CliArgs @('man') `
        -Validate { param($r)
            $r.StdOut.StartsWith('.TH') -and $r.StdOut -match 'kvx 0.8.1' -and
                $r.StdOut -notmatch "`r"
        }

    # v0.6 --format auto：只按文件名后缀推断，不嗅探内容、不读 stdin。
    Invoke-Case -Name 'inspect --format auto 推断 .toml' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'inspect', '--format', 'auto', $appToml) `
        -Validate { param($r)
            $r.StdOut -match 'database.host' -and $r.StdOut -match 'database.enabled' -and
                $r.StdOut -notmatch 'localhost'
        }

    Invoke-Case -Name '--json get --format auto --section 推断 .ini' -Exe $Kvx -Expect 0 `
        -CliArgs @('--json', 'get', '--format', 'auto', '--section', 'database', $appIni, 'host') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.version -eq '0.8.1' -and $o.ok -eq $true -and
                $o.result.key -eq 'database.host' -and $o.result.value -eq 'localhost'
        }

    Invoke-Case -Name 'diff --format auto 同方言有差异' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', '-q', 'diff', '--format', 'auto', $devEnv, $prodEnv) `
        -Validate { param($r) $r.StdOut -match '(?m)^-DEBUG' -and $r.StdOut -notmatch 'prod-secret' }

    Invoke-Case -Name 'diff --format auto 混合方言为用法错误' -Exe $Kvx -Expect 2 `
        -CliArgs @('--json', 'diff', '--format', 'auto', $appToml, $appEnv) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'usage'
        }

    Invoke-Case -Name 'inspect --format auto 拒绝 stdin' -Exe $Kvx -Expect 2 `
        -CliArgs @('--json', 'inspect', '--format', 'auto', '-') `
        -StdIn @('A=1') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'usage'
        }

    # 后缀先于读取裁决：不建该文件，也应报 unsupported_format 而非 not_found。
    Invoke-Case -Name 'inspect --format auto 不支持的后缀' -Exe $Kvx -Expect 3 `
        -CliArgs @('--json', 'inspect', '--format', 'auto', (Join-Path $KvDir 'no-such-kvx.xml')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'unsupported_format'
        }

    $yamlRoot = [System.IO.Directory]::CreateTempSubdirectory('kvx-smoke-yaml-').FullName
    $yamlFile = Join-Path $yamlRoot 'app.YML'
    $yamlBad = Join-Path $yamlRoot 'bad.yaml'
    try {
        [System.IO.File]::WriteAllText($yamlFile, "database:`n  connection:`n    host: localhost`n    password: synthetic-yaml-secret`n")
        [System.IO.File]::WriteAllText($yamlBad, "password: synthetic-yaml-secret`nbad: [unsupported]`n")

        Invoke-Case -Name 'YAML inspect 不泄漏默认值' -Exe $Kvx -Expect 0 `
            -CliArgs @('--no-color', 'inspect', '--format', 'yaml', $yamlFile) `
            -Validate { param($r)
                $r.StdOut -match 'database.connection.host' -and
                    $r.StdOut -notmatch 'localhost|synthetic-yaml-secret'
            }

        Invoke-Case -Name 'YAML auto 推断 YML 与嵌套 section' -Exe $Kvx -Expect 0 `
            -CliArgs @('--json', 'get', '--format', 'auto', '--section', 'database.connection', $yamlFile, 'host') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.version -eq '0.8.1' -and $o.result.key -eq 'database.connection.host' -and
                    $o.result.section -eq 'database.connection' -and $o.result.value -eq 'localhost'
            }

        Invoke-Case -Name 'YAML diff 左侧 stdin 同映射' -Exe $Kvx -Expect 0 `
            -CliArgs @('--json', 'diff', '--format', 'yaml', '-', $yamlFile) `
            -StdIn @('database: { connection: { host: localhost, password: synthetic-yaml-secret } }') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.identical -eq $true
            }

        Invoke-Case -Name 'YAML JSON 原值' -Exe $Kvx -Expect 0 `
            -CliArgs @('--json', 'inspect', '--format', 'yaml', $yamlFile) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.result.entries[1].value -eq 'synthetic-yaml-secret' -and $o.result.count -eq 2
            }

        Invoke-Case -Name 'YAML 结构拒绝无部分结果与秘密' -Exe $Kvx -Expect 3 `
            -CliArgs @('--json', 'inspect', '--format', 'yaml', $yamlBad) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'invalid_line' -and
                    $r.StdOut -notmatch 'synthetic-yaml-secret'
            }
    }
    finally {
        [System.IO.File]::Delete($yamlFile)
        [System.IO.File]::Delete($yamlBad)
        [System.IO.Directory]::Delete($yamlRoot)
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
