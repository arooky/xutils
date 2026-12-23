# ---------------------------------------------------------------- gitwhy 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 gitwhy 用例。
# 用临时仓库，不读取本仓库源码。子进程不继承 GIT_DIR / 用户全局配置。

if ($needGitwhy) {
    Write-Section 'gitwhy'

    $gitwhyRepo = Join-Path ([System.IO.Path]::GetTempPath()) ('gitwhy-smoke-' + [guid]::NewGuid().ToString('N'))
    $gitwhyHome = Join-Path $gitwhyRepo '.home'
    $gitwhyTemplate = Join-Path $gitwhyRepo '.template'
    New-Item -ItemType Directory -Path $gitwhyHome, $gitwhyTemplate | Out-Null
    $gitwhyGlobal = Join-Path $gitwhyHome 'global.gitconfig'
    $gitwhySystem = Join-Path $gitwhyHome 'system.gitconfig'
    Set-Content -Path $gitwhyGlobal -Value '' -Encoding ascii
    Set-Content -Path $gitwhySystem -Value '' -Encoding ascii

    function Invoke-GitwhySmokeGit {
        param([Parameter(Mandatory)][string[]] $GitArgs, [string] $StdIn = '')
        $start = [System.Diagnostics.ProcessStartInfo]::new()
        $start.FileName = 'git'
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($name in @(
                'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE', 'GIT_OBJECT_DIRECTORY', 'GIT_NAMESPACE',
                'GIT_COMMON_DIR', 'GIT_CONFIG_COUNT', 'GIT_CONFIG_PARAMETERS', 'GIT_AUTHOR_NAME',
                'GIT_AUTHOR_EMAIL', 'GIT_AUTHOR_DATE', 'GIT_COMMITTER_NAME', 'GIT_COMMITTER_EMAIL',
                'GIT_COMMITTER_DATE', 'GIT_TEMPLATE_DIR', 'GIT_LITERAL_PATHSPECS')) {
            if ($start.Environment.ContainsKey($name)) { [void]$start.Environment.Remove($name) }
        }
        $start.Environment['HOME'] = $gitwhyHome
        $start.Environment['USERPROFILE'] = $gitwhyHome
        $start.Environment['GIT_CONFIG_NOSYSTEM'] = '1'
        $start.Environment['GIT_CONFIG_GLOBAL'] = $gitwhyGlobal
        $start.Environment['GIT_CONFIG_SYSTEM'] = $gitwhySystem
        $start.Environment['GIT_TEMPLATE_DIR'] = $gitwhyTemplate
        $start.Environment['GIT_AUTHOR_NAME'] = 'Smoke'
        $start.Environment['GIT_AUTHOR_EMAIL'] = 'smoke@example.com'
        $start.Environment['GIT_AUTHOR_DATE'] = '2020-01-01T00:00:00+00:00'
        $start.Environment['GIT_COMMITTER_NAME'] = 'Smoke'
        $start.Environment['GIT_COMMITTER_EMAIL'] = 'smoke@example.com'
        $start.Environment['GIT_COMMITTER_DATE'] = '2020-01-01T00:00:00+00:00'
        $start.ArgumentList.Add('-C')
        $start.ArgumentList.Add($gitwhyRepo)
        foreach ($arg in $GitArgs) { $start.ArgumentList.Add($arg) }
        $proc = [System.Diagnostics.Process]::Start($start)
        if (-not $proc) { throw '无法启动 git' }
        if ($StdIn) { $proc.StandardInput.Write($StdIn) }
        $proc.StandardInput.Close()
        $out = $proc.StandardOutput.ReadToEnd()
        $err = $proc.StandardError.ReadToEnd()
        $proc.WaitForExit()
        if ($proc.ExitCode -ne 0) { throw "git $($GitArgs -join ' ') failed ($($proc.ExitCode)): $err" }
        return $out
    }

    # PowerShell 把 $null 传给 SetEnvironmentVariable 会变成空字符串。空的 GIT_DIR 会让 git 拒绝工作树。
    function Set-GitwhySmokeEnv {
        param([Parameter(Mandatory)][string] $Name, [AllowNull()][string] $Value)
        if ([string]::IsNullOrEmpty($Value)) {
            Remove-Item -LiteralPath "Env:$Name" -ErrorAction SilentlyContinue
        }
        else {
            Set-Item -LiteralPath "Env:$Name" -Value $Value
        }
    }

    $gitwhyLeaks = @(
        'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE', 'GIT_OBJECT_DIRECTORY', 'GIT_NAMESPACE',
        'GIT_COMMON_DIR', 'GIT_CEILING_DIRECTORIES', 'GIT_CONFIG_COUNT', 'GIT_CONFIG_PARAMETERS',
        'GIT_CONFIG_GLOBAL', 'GIT_CONFIG_SYSTEM', 'GIT_CONFIG_NOSYSTEM', 'GIT_TEMPLATE_DIR',
        'GIT_AUTHOR_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_AUTHOR_DATE', 'GIT_COMMITTER_NAME',
        'GIT_COMMITTER_EMAIL', 'GIT_COMMITTER_DATE')
    for ($i = 0; $i -lt 8; $i++) {
        $gitwhyLeaks += "GIT_CONFIG_KEY_$i"
        $gitwhyLeaks += "GIT_CONFIG_VALUE_$i"
    }
    $gitwhySaved = @{}
    foreach ($name in $gitwhyLeaks) {
        $current = [Environment]::GetEnvironmentVariable($name)
        if ($null -ne $current) { $gitwhySaved[$name] = $current }
        Set-GitwhySmokeEnv -Name $name -Value $null
    }
    Set-GitwhySmokeEnv -Name 'GIT_CONFIG_NOSYSTEM' -Value '1'
    Set-GitwhySmokeEnv -Name 'GIT_CONFIG_GLOBAL' -Value $gitwhyGlobal
    Set-GitwhySmokeEnv -Name 'GIT_CONFIG_SYSTEM' -Value $gitwhySystem
    Set-GitwhySmokeEnv -Name 'GIT_TEMPLATE_DIR' -Value $gitwhyTemplate

    try {
        Invoke-GitwhySmokeGit -GitArgs @('init', '-b', 'master') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'user.name', 'Smoke') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'user.email', 'smoke@example.com') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'commit.gpgsign', 'false') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'core.autocrlf', 'false') | Out-Null
        $note = Join-Path $gitwhyRepo 'note.txt'
        Set-Content -Path $note -Value "alpha`n" -Encoding utf8NoBOM -NoNewline
        Invoke-GitwhySmokeGit -GitArgs @('add', '--', 'note.txt') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('commit', '-m', 'first note') | Out-Null
        $first = (Invoke-GitwhySmokeGit -GitArgs @('rev-parse', '--verify', '--end-of-options', 'HEAD^{commit}')).Trim()
        Set-Content -Path $note -Value "alpha`nbeta`n" -Encoding utf8NoBOM -NoNewline
        Invoke-GitwhySmokeGit -GitArgs @('add', '--', 'note.txt') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('commit', '-m', 'second note') | Out-Null

        Invoke-Case -Name '--version 输出' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--version') `
            -Validate { param($r) $r.StdOut.TrimEnd() -eq 'gitwhy 0.8.2' }

        Invoke-Case -Name '临时文件最后变更' -Exe $Gitwhy -Expect 0 `
            -CliArgs @($note) `
            -Validate { param($r) $r.StdOut -match 'commit' -and $r.StdOut -match 'second note' -and $r.StdOut -notmatch 'alpha' }

        Invoke-Case -Name '--json envelope' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $hasRevision = $null -ne $o.result.PSObject.Properties['revision']
                $o.ok -eq $true -and $o.tool -eq 'gitwhy' -and $o.version -eq '0.8.2' -and
                    $o.command -eq 'gitwhy' -and $null -eq $o.error -and
                    $o.result.follow -eq $false -and $null -eq $o.result.line -and
                    $null -eq $o.result.history -and $null -eq $o.result.commits -and
                    -not $hasRevision -and $o.result.subject -eq 'second note' -and
                    $r.StdOut -notmatch 'alpha'
            }

        Invoke-Case -Name '--follow 临时路径' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--follow', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.8.2' -and $o.result.follow -eq $true -and
                    $null -eq $o.result.line -and $o.result.subject -eq 'second note'
            }

        Invoke-Case -Name '--line 1 临时路径' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--line', '1', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.8.2' -and $o.result.line -eq 1 -and
                    $o.result.follow -eq $false -and $o.result.subject -eq 'first note' -and
                    $r.StdOut -notmatch 'alpha'
            }

        Invoke-Case -Name '--show-files 按首行归属取文件' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--line', '1', $note, '--show-files', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.sha -ceq $first -and
                    @($o.result.files).Count -eq 1 -and $o.result.files[0] -ceq 'note.txt' -and
                    $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--show-files 拒绝多提交历史' -Exe $Gitwhy -Expect 2 `
            -CliArgs @('--show-files', '--history', '2', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -ceq 'usage'
            }

        Invoke-Case -Name '--compare 相同、单侧与缺失行' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--compare', 'HEAD~1', '--lines', '1:3', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.result.alignment -ceq 'line_number' -and $o.result.from_revision -ceq $first -and
                    ($o.result.changes.status -join ',') -ceq 'unchanged,after_only,missing' -and
                    $null -eq $o.result.changes[1].before -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--history 2 临时路径' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--history', '2', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.8.2' -and $o.result.history -eq 2 -and
                    @($o.result.commits).Count -eq 2 -and
                    $o.result.sha -eq $o.result.commits[0].sha -and
                    $o.result.subject -eq 'second note'
            }

        Invoke-Case -Name '--lines 1:2 快照归属' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--json', '--lines', '1:2', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.8.2' -and
                    $o.result.start_line -eq 1 -and $o.result.end_line -eq 2 -and
                    @($o.result.lines).Count -eq 2 -and
                    $o.result.lines[0].subject -eq 'first note' -and
                    $o.result.lines[1].subject -eq 'second note' -and
                    $null -eq $o.result.PSObject.Properties['author_name'] -and
                    $r.StdOut -notmatch 'alpha' -and $r.StdOut -notmatch 'beta'
            }

        Invoke-Case -Name '--revision 固定到第一次提交' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--json', '--revision', $first, $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.revision -eq $first -and
                    $o.result.subject -eq 'first note' -and $o.result.sha -eq $first
            }

        Invoke-Case -Name '--lines 越界' -Exe $Gitwhy -Expect 3 `
            -CliArgs @('--json', '--lines', '2:1', $note) `
            -Validate { param($r) ($r.StdOut | ConvertFrom-Json).error.code -eq 'invalid_lines' }

        Invoke-Case -Name '非 git 仓（资源不存在）' -Exe $Gitwhy -Expect 4 `
            -CliArgs @((Join-Path ([System.IO.Path]::GetTempPath()) 'gitwhy-smoke-no-such.txt'))

        Invoke-Case -Name '未知 flag（用法错误）' -Exe $Gitwhy -Expect 2 `
            -CliArgs @('--no-such-flag')
    }
    finally {
        foreach ($name in $gitwhyLeaks) {
            # 空值与不存在不同：GIT_CONFIG_VALUE_n允许空值，删除后恢复COUNT会让后续git报错。
            if ($gitwhySaved.ContainsKey($name)) {
                Set-Item -LiteralPath "Env:$name" -Value $gitwhySaved[$name]
            }
            else {
                Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
            }
        }
        if (Test-Path -LiteralPath $gitwhyRepo) {
            Remove-Item -LiteralPath $gitwhyRepo -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
