# ---------------------------------------------------------------- gitrecent 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只改 gitrecent 用例。
# 不造 samples git 仓（幂等 wipe 不适合 .git）。行为验证用自建临时仓库，
# 提交身份只通过 git -c 传入，不写 git config。

if ($needGitrecent) {
    Write-Section 'gitrecent'

    $gitrecentRepo = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-' + [guid]::NewGuid().ToString('N'))
    $gitrecentHooks = Join-Path $gitrecentRepo '.empty-hooks'
    $gitrecentTemplate = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-template-' + [guid]::NewGuid().ToString('N'))
    $gitrecentConfig = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-gitconfig-' + [guid]::NewGuid().ToString('N'))
    $gitrecentHome = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-home-' + [guid]::NewGuid().ToString('N'))
    $gitrecentEnvNames = @(
        'GIT_CONFIG_GLOBAL', 'GIT_CONFIG_NOSYSTEM', 'GIT_CONFIG_SYSTEM',
        'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE', 'GIT_NAMESPACE', 'GIT_CONFIG_COUNT',
        'GIT_AUTHOR_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_AUTHOR_DATE',
        'GIT_COMMITTER_NAME', 'GIT_COMMITTER_EMAIL', 'GIT_COMMITTER_DATE',
        'GIT_TEMPLATE_DIR', 'GIT_COMMON_DIR', 'GIT_OBJECT_DIRECTORY',
        'GIT_ALTERNATE_OBJECT_DIRECTORIES', 'GIT_CEILING_DIRECTORIES',
        'HOME', 'XDG_CONFIG_HOME'
    )
    $gitrecentSavedEnv = @{}
    foreach ($name in $gitrecentEnvNames) {
        $gitrecentSavedEnv[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    try {
        New-Item -ItemType Directory -Path $gitrecentHooks -Force | Out-Null
        New-Item -ItemType Directory -Path $gitrecentTemplate -Force | Out-Null
        New-Item -ItemType Directory -Path $gitrecentHome -Force | Out-Null
        [System.IO.File]::WriteAllText($gitrecentConfig, '')
        foreach ($name in $gitrecentEnvNames) {
            Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
        }
        $env:GIT_CONFIG_GLOBAL = $gitrecentConfig
        $env:GIT_CONFIG_NOSYSTEM = '1'
        $env:GIT_CONFIG_SYSTEM = $gitrecentConfig
        $env:HOME = $gitrecentHome
        $env:XDG_CONFIG_HOME = $gitrecentHome
        $gitrecentUtf8 = [System.Text.UTF8Encoding]::new($false)

        function Invoke-GitRecentGit {
            param([Parameter(Mandatory)][string[]] $GitArgs)
            $gitOut = & git -C $gitrecentRepo -c "core.hooksPath=$gitrecentHooks" @GitArgs 2>&1
            if ($LASTEXITCODE -ne 0) {
                throw "gitrecent smoke 的临时仓库 git 失败（退出码 $LASTEXITCODE）：$($GitArgs -join ' ') $($gitOut -join ' ')"
            }
        }

        function Write-GitRecentFile {
            param([Parameter(Mandatory)][string] $Relative, [Parameter(Mandatory)][string] $Content)
            $path = Join-Path $gitrecentRepo ($Relative.Replace('/', [System.IO.Path]::DirectorySeparatorChar))
            $parent = Split-Path -Parent $path
            if ($parent) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            [System.IO.File]::WriteAllText($path, $Content, $gitrecentUtf8)
        }

        function Add-GitRecentCommit {
            param(
                [Parameter(Mandatory)][string] $Relative,
                [Parameter(Mandatory)][string] $Content,
                [Parameter(Mandatory)][string] $Message,
                [Parameter(Mandatory)][string] $Date)
            Write-GitRecentFile -Relative $Relative -Content $Content
            $stored = $Relative.Replace('/', [System.IO.Path]::DirectorySeparatorChar)
            Invoke-GitRecentGit @('add', '--', $stored)
            $env:GIT_AUTHOR_DATE = $Date
            $env:GIT_COMMITTER_DATE = $Date
            try {
                Invoke-GitRecentGit @(
                    '-c', 'user.name=Smoke',
                    '-c', 'user.email=smoke@example.com',
                    '-c', 'commit.gpgsign=false',
                    'commit', '-m', $Message)
            }
            finally {
                Remove-Item -LiteralPath 'Env:GIT_AUTHOR_DATE' -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath 'Env:GIT_COMMITTER_DATE' -ErrorAction SilentlyContinue
            }
        }

        Invoke-GitRecentGit @('init', '-b', 'master', "--template=$gitrecentTemplate")
        Add-GitRecentCommit -Relative 'README.md' -Content "hello`n" -Message 'init readme' -Date '2024-01-01T10:00:00+08:00'
        Add-GitRecentCommit -Relative 'src/App.cs' -Content "class App {}`n" -Message 'add source' -Date '2024-01-01T23:00:00+08:00'
        Add-GitRecentCommit -Relative 'docs/guide.md' -Content "guide`n" -Message 'add guide' -Date '2024-01-03T08:00:00+08:00'
        Invoke-GitRecentGit @('branch', 'base', 'HEAD~2')

        Invoke-Case -Name '--version 输出' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--version') `
            -Validate { param($r) $r.StdOut.TrimEnd() -eq 'gitrecent 0.13.0' }

        Invoke-Case -Name '仓库根摘要' -Exe $Gitrecent -Expect 0 `
            -CliArgs @($gitrecentRepo) `
            -Validate { param($r) $r.StdOut -match 'commits' -and $r.StdOut -match 'authors' -and $r.StdOut -match 'files' }

        Invoke-Case -Name '--json envelope' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.tool -eq 'gitrecent' -and $o.version -eq '0.13.0' -and
                    $o.command -eq 'gitrecent' -and $null -eq $o.error -and
                    $o.result.commit_count -ge 1 -and [int]$o.result.limit -eq 10 -and
                    $null -eq $o.result.PSObject.Properties['extensions'] -and
                    $null -eq $o.result.PSObject.Properties['heatmap'] -and
                    $null -eq $o.result.PSObject.Properties['range']
            }

        Invoke-Case -Name '路径不存在' -Exe $Gitrecent -Expect 4 `
            -CliArgs @('no-such-gitrecent-repo-dir')

        Invoke-Case -Name '未知 flag（用法错误）' -Exe $Gitrecent -Expect 2 `
            -CliArgs @('--no-such-flag')

        Invoke-Case -Name '--since 时间串' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--since', '2023-01-01', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.since -eq '2023-01-01' -and [int]$o.result.commit_count -eq 3
            }

        Invoke-Case -Name '--first-parent' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--first-parent', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.first_parent -eq $true -and $o.result.commit_count -ge 1
            }

        Invoke-Case -Name '--group directory' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--group', 'directory', '--limit', '5', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                    $o.result.group -eq 'directory' -and
                    $null -ne $o.result.groups -and $o.result.groups.Count -ge 1 -and
                    $o.result.groups[0].name -and $o.result.groups[0].files -ge 1 -and
                    $o.result.groups[0].commits -ge 1 -and
                    $o.result.commit_count -le 5
            }

        Invoke-Case -Name '--extensions 过滤' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--extensions', 'CS,.cs', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $files = @($o.result.files)
                @($o.result.extensions) -join ',' -eq '.cs' -and
                    $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                    $o.result.commit_count -eq 1 -and
                    $files.Count -eq 1 -and $files[0].path -eq 'src/App.cs' -and
                    $o.result.commits[0].subject -eq 'add source'
            }

        Invoke-Case -Name '--extensions 非法' -Exe $Gitrecent -Expect 3 `
            -CliArgs @('--json', '--extensions', '*.cs', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.error.code -eq 'invalid_extensions'
            }

        Invoke-Case -Name '--extensions 缺值' -Exe $Gitrecent -Expect 2 `
            -CliArgs @('--extensions')

        Invoke-Case -Name '--heatmap 按日计数' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--heatmap', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $days = @($o.result.heatmap)
                $sum = 0
                foreach ($d in $days) { $sum += [int]$d.commits }
                $r.Exit -eq 0 -and $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                    $days.Count -eq 2 -and
                    $days[0].date -eq '2024-01-01' -and [int]$days[0].commits -eq 2 -and
                    $days[1].date -eq '2024-01-03' -and [int]$days[1].commits -eq 1 -and
                    $sum -eq [int]$o.result.commit_count -and
                    $null -eq $o.result.PSObject.Properties['extensions']
            }

        Invoke-Case -Name '--heatmap 人类轨' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--heatmap', '--no-color', $gitrecentRepo) `
            -Validate { param($r)
                $r.Exit -eq 0 -and $r.StdOut -match '(?m)^heatmap$' -and
                    $r.StdOut -match '2024-01-01  2' -and $r.StdOut -match '2024-01-03  1' -and
                    $r.StdOut -notmatch '2024-01-02'
            }

        Invoke-Case -Name '--heatmap quiet 仍只列文件' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('-q', '--heatmap', $gitrecentRepo) `
            -Validate { param($r)
                $r.Exit -eq 0 -and $r.StdOut -notmatch 'heatmap' -and $r.StdOut -match 'src/App.cs'
            }

        Invoke-Case -Name '--group heatmap 仍非法' -Exe $Gitrecent -Expect 3 `
            -CliArgs @('--json', '--group', 'heatmap', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 3 -and $o.ok -eq $false -and $o.error.code -eq 'invalid_group'
            }

        Invoke-Case -Name '--range base..master 完整范围' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--json', '--range', 'base..master', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 0 -and $o.ok -eq $true -and $null -eq $o.result.limit -and
                    [int]$o.result.commit_count -eq 2 -and
                    $o.result.range.expression -eq 'base..master' -and
                    $o.result.range.truncated -eq $false -and
                    $o.result.range.from_sha -and $o.result.range.to_sha -and
                    $o.result.head -ne $o.result.range.from_sha
            }

        Invoke-Case -Name '--range 同端点为空' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--json', '--range', 'base..base', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 0 -and $o.ok -eq $true -and [int]$o.result.commit_count -eq 0
            }

        Invoke-Case -Name '--range 三点非法' -Exe $Gitrecent -Expect 3 `
            -CliArgs @('--json', '--range', 'base...master', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 3 -and $o.ok -eq $false -and $o.error.code -eq 'invalid_range'
            }

        Invoke-Case -Name '短帮助区分路径与暂存内容' -Exe $Gitrecent -Expect 0 -UseArgumentList `
            -CliArgs @('-h', '--no-color') `
            -Validate { param($r)
                $r.StdOut.Contains('gitrecent --limit 5 -- README.md') -and $r.StdOut.Contains('gitrecent --help') -and
                    $r.StdOut.Contains('磁盘内容') -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--files-only --existing -0 按扩展名导出' -Exe $Gitrecent -Expect 0 -UseArgumentList `
            -CliArgs @('--files-only', '--existing', '-0', '--extensions', 'cs', $gitrecentRepo) `
            -Validate { param($r)
                $r.StdOut.EndsWith("src/App.cs`0", [StringComparison]::Ordinal) -and
                    $r.StdOut.Split([char]0).Length -eq 2 -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--net 只列两端不同的源文件' -Exe $Gitrecent -Expect 0 -UseArgumentList `
            -CliArgs @('--files-only', '--net', '--range', 'base..master', '--extensions', 'cs', '--existing', '-0', $gitrecentRepo) `
            -Validate { param($r)
                $r.StdOut.EndsWith("src/App.cs`0", [StringComparison]::Ordinal) -and
                    $r.StdOut.Split([char]0).Length -eq 2 -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--net 按新增筛选变更明细' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--net', '--range', 'base..master', '--renames', '--status', 'A', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.renames -eq $true -and $o.result.status -ceq 'A' -and
                    $o.result.change_count -eq 2 -and $o.result.changes[0].status -ceq 'A' -and
                    $o.result.changes[0].path -ceq 'docs/guide.md' -and $o.result.changes[1].path -ceq 'src/App.cs' -and
                    $null -eq $o.result.changes[1].old_path -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--net 状态清单只写路径' -Exe $Gitrecent -Expect 0 -UseArgumentList `
            -CliArgs @('--net', '--range', 'master..base', '--status', 'D', '--files-only', '-0', '--extensions', 'cs', $gitrecentRepo) `
            -Validate { param($r)
                $r.StdOut.EndsWith("src/App.cs`0", [StringComparison]::Ordinal) -and
                    $r.StdOut.Split([char]0).Length -eq 2 -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--net 拒绝未知状态' -Exe $Gitrecent -Expect 3 `
            -CliArgs @('--net', '--range', 'base..master', '--status', 'X', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.error.code -ceq 'invalid_status' -and $r.StdErr.Length -eq 0
            }

        Invoke-Case -Name '--files-only 空范围写零字节' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--files-only', '--zero', '--range', 'base..base', $gitrecentRepo) `
            -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Length -eq 0 }

        Invoke-Case -Name '--zero 缺少清单选项' -Exe $Gitrecent -Expect 2 `
            -CliArgs @('--zero', $gitrecentRepo) `
            -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Contains('--files-only') }

        Invoke-Case -Name '--range quiet 仍只列文件' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('-q', '--range', 'base..master', $gitrecentRepo) `
            -Validate { param($r)
                $r.Exit -eq 0 -and $r.StdOut -match 'src/App.cs' -and $r.StdOut -notmatch 'status'
            }

        Write-GitRecentFile -Relative 'src/App.cs' -Content "class Staged {}`n"
        Invoke-GitRecentGit @('add', '--', 'src/App.cs')
        Write-GitRecentFile -Relative 'src/App.cs' -Content "class Working {}`n"
        Write-GitRecentFile -Relative '未跟踪 文件.txt' -Content "text`n"
        Invoke-Case -Name '--staged 已暂存修改' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--staged', $gitrecentRepo) `
            -Validate { param($r)
                $r.StdOut.TrimEnd() -ceq "已暂存 1 项`nM`t`"src/App.cs`"" -and $r.StdErr.Length -eq 0
            }
        Invoke-Case -Name '--staged-content 只读取暂存内容' -Exe $Gitrecent -Expect 0 -UseArgumentList `
            -CliArgs @('--repo', $gitrecentRepo, '--staged-content', 'src/App.cs') `
            -Validate { param($r) $r.StdOut -ceq "class Staged {}`n" -and $r.StdErr.Length -eq 0 }
        Invoke-Case -Name '--staged-content 缺失项' -Exe $Gitrecent -Expect 4 -UseArgumentList `
            -CliArgs @('--repo', $gitrecentRepo, '--staged-content', 'missing') `
            -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Contains('索引') }
        Invoke-Case -Name '--unstaged 同一路径继续修改' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--unstaged', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.result.source -ceq 'unstaged' -and $o.result.change_count -eq 1 -and
                    $o.result.changes[0].status -ceq 'M' -and $o.result.changes[0].path -ceq 'src/App.cs' -and $r.StdErr.Length -eq 0
            }
        Invoke-Case -Name '--untracked 仅列未跟踪普通文件' -Exe $Gitrecent -Expect 0 -UseArgumentList `
            -CliArgs @('--untracked', '--files-only', '--existing', '-0', $gitrecentRepo) `
            -Validate { param($r)
                $r.StdOut.EndsWith("未跟踪 文件.txt`0", [StringComparison]::Ordinal) -and
                    $r.StdOut.Split([char]0).Length -eq 2 -and $r.StdErr.Length -eq 0
            }
        Invoke-Case -Name '提交前来源互斥' -Exe $Gitrecent -Expect 2 `
            -CliArgs @('--staged', '--unstaged', $gitrecentRepo) `
            -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Contains('--staged') }
    }
    finally {
        foreach ($name in $gitrecentEnvNames) {
            $value = $gitrecentSavedEnv[$name]
            if ([string]::IsNullOrEmpty($value)) {
                Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
            }
            else {
                Set-Item -LiteralPath "Env:$name" -Value $value
            }
        }
        foreach ($path in @($gitrecentRepo, $gitrecentTemplate, $gitrecentHome)) {
            if (Test-Path -LiteralPath $path) {
                Get-ChildItem -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue |
                    ForEach-Object { $_.Attributes = 'Normal' }
                Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        if (Test-Path -LiteralPath $gitrecentConfig) {
            Remove-Item -LiteralPath $gitrecentConfig -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
