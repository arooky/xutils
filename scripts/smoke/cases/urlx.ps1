# ---------------------------------------------------------------- urlx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 urlx 最小用例，不改已发布工具行为。

if ($needUrlx) {
    Write-Section 'urlx'

    Invoke-Case -Name '--version 输出' -Exe $Urlx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'urlx 0.12.1' }

    Invoke-Case -Name '--help 含示例' -Exe $Urlx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'urlx "https://user@example.com:8443/api\?a=1#result"' -and $r.StdOut -match 'urlx --json "https://example.com/search\?q=xutils"' -and $r.StdOut -match 'urlx encode "中文 文件.txt"' -and $r.StdOut -match 'urlx join "https://example.com/api/" "../users"' -and $r.StdOut -match 'urlx set "https://example.com/search\?q=old" "q=xutils"' -and $r.StdOut -match 'urlx --json "https://例子.com/"' -and $r.StdOut -match 'urlx --normalize -q "https://example.com:443/a"' -and $r.StdOut -match 'urlx "https://xn--fsqu00a.com/"' -and $r.StdOut -match '\| urlx -' -and $r.StdOut -match '\| urlx --json -' -and $r.StdOut -match 'urlx "https://example.com/search\?q=old" --set q=xutils' -and $r.StdOut.Contains('urlx --completion bash') }

    Invoke-Case -Name '--completion bash 仅输出静态脚本' -Exe $Urlx -Expect 0 `
        -CliArgs @('--completion', 'bash') -UseArgumentList `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $r.StdErr.Length -eq 0 -and $r.StdOut.StartsWith('# urlx Bash') -and
                $r.StdOut.EndsWith("complete -F _urlx urlx`n", [StringComparison]::Ordinal)
        }

    Invoke-Case -Name '--completion 禁止混用且不回显参数' -Exe $Urlx -Expect 2 `
        -CliArgs @('--completion', 'pwsh', 'https://u:SYNTHETIC@example.invalid/') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr -match '--completion' -and $r.StdErr -notmatch 'SYNTHETIC' }

    Invoke-Case -Name '分解密码和控制字符' -Exe $Urlx -Expect 0 `
        -CliArgs @('--json', 'https://user:MASK_THIS@example.org/a%0Ab?k=A+&k=%1B') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $o = ($r.StdOut | ConvertFrom-Json).result
            ($r.StdOut + $r.StdErr) -cnotmatch 'MASK_THIS' -and $o.password -ceq '***' -and
                $o.path -ceq "/a`nb" -and $o.query[0].value -ceq 'A+' -and $o.query[1].value -ceq [string][char]27
        }

    Invoke-Case -Name '分解 HTTPS 分量' -Exe $Urlx -Expect 0 `
        -CliArgs @('https://user@example.com:8443/api?a=1#result') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match 'scheme: https' -and $r.StdOut -match 'host: example.com' -and $r.StdOut -match 'port: 8443' }

    Invoke-Case -Name '--json 搜索 URL ok=true' -Exe $Urlx -Expect 0 `
        -CliArgs @('--json', 'https://example.com/search?q=xutils') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'urlx' -and $o.command -eq 'urlx' -and
                $o.version -eq '0.12.1' -and $null -eq $o.error -and
                $o.result.host -eq 'example.com' -and $o.result.path -eq '/search' -and
                $o.result.host_unicode -eq 'example.com'
        }

    Invoke-Case -Name 'encode 百分号空格' -Exe $Urlx -Expect 0 `
        -CliArgs @('encode', '中文 文件.txt') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt' }

    Invoke-Case -Name 'decode --json command=decode' -Exe $Urlx -Expect 0 `
        -CliArgs @('--json', 'decode', '%E4%B8%AD%E6%96%87') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'urlx' -and $o.command -eq 'decode' -and
                $o.version -eq '0.12.1' -and $null -eq $o.error -and
                $o.result.output -eq '中文'
        }

    Invoke-Case -Name 'join 相对路径' -Exe $Urlx -Expect 0 `
        -CliArgs @('join', 'https://example.com/api/', '../users') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/users' }

    Invoke-Case -Name 'set 覆盖 query' -Exe $Urlx -Expect 0 `
        -CliArgs @('set', 'https://example.com/search?q=old', 'q=xutils') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/search?q=xutils' }

    Invoke-Case -Name 'parse --set 覆盖 query' -Exe $Urlx -Expect 0 `
        -CliArgs @('https://example.com/search?q=old', '--set', 'q=xutils') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/search?q=xutils' }

    Invoke-Case -Name 'Unicode host 转 A-label' -Exe $Urlx -Expect 0 `
        -CliArgs @('--json', 'https://例子.com/') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'urlx' -and $o.command -eq 'urlx' -and
                $o.version -eq '0.12.1' -and $null -eq $o.error -and
                $o.result.host -eq 'xn--fsqu00a.com' -and
                $o.result.host_unicode -eq '例子.com' -and
                $o.result.normalized -eq 'https://xn--fsqu00a.com/'
        }

    Invoke-Case -Name 'A-label 人类轨见到汉字' -Exe $Urlx -Expect 0 `
        -CliArgs @('https://xn--fsqu00a.com/') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match 'host: xn--fsqu00a.com \(例子.com\)' }

    Invoke-Case -Name '--normalize 剥 https 默认端口 443' -Exe $Urlx -Expect 0 `
        -CliArgs @('--normalize', '-q', 'https://example.com:443/a') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/a' }

    Invoke-Case -Name 'stdin 两条 URL' -Exe $Urlx -Expect 0 `
        -CliArgs @('-') -StdIn @('https://example.com/', 'https://example.org/') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match 'host: example.com' -and $r.StdOut -match 'host: example.org' }

    Invoke-Case -Name '无法解析退出 3' -Exe $Urlx -Expect 3 `
        -CliArgs @('http://[') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
