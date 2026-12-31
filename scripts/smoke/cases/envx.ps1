# ---------------------------------------------------------------- envx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只改 envx。
# 无 --file 的查询在隔离子进程里跑：清空继承环境，只设置合成变量和 stub PATH，
# 可执行文件用绝对路径。不修改当前进程或用户环境，不用无参数 envx 枚举真实环境。
# 原有覆盖（列出、PATH、未设置、--target process、--file 夹具）保留，只换安全数据源。

function Invoke-EnvxIsolated {
    param(
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $Exe,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]] $CliArgs,
        [Parameter(Mandatory)][int] $Expect,
        [byte[]] $StdinBytes,
        [scriptblock] $Validate
    )

    $exeFull = [System.IO.Path]::GetFullPath($Exe)
    $commandLine = Format-CommandLine -Exe $exeFull -CliArgs $CliArgs
    $stub = $IsWindows ? 'X:\envx-smoke-stub' : '/envx-smoke-stub'
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $exeFull
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    # 替换整个环境块，不读写当前进程的环境变量。
    $start.Environment.Clear()
    $start.Environment['PATH'] = $stub
    $start.Environment['ENVX_SMOKE_PRESENT'] = 'synthetic-present'
    # 私有运行时的框架依赖 apphost 需要启动根；只传入明确的引导路径，不继承宿主环境块。
    $runtimeRoot = $null
    if ((Test-Path -LiteralPath ([System.IO.Path]::ChangeExtension($exeFull, '.dll'))) -and $env:DOTNET_ROOT) {
        $runtimeRoot = $env:DOTNET_ROOT
        $start.Environment['DOTNET_ROOT'] = $runtimeRoot
    }
    foreach ($arg in @($CliArgs)) {
        $start.ArgumentList.Add([string]$arg)
    }

    $process = [System.Diagnostics.Process]::Start($start)
    if (-not $process) { throw "无法启动 $exeFull" }
    $stdout = ''
    $stderr = ''
    $actual = 124
    $note = ''
    try {
        try {
            if ($StdinBytes -and $StdinBytes.Length -gt 0) {
                $process.StandardInput.BaseStream.Write($StdinBytes, 0, $StdinBytes.Length)
                $process.StandardInput.BaseStream.Flush()
            }
            $process.StandardInput.Close()
        }
        catch [System.IO.IOException] {
            # 启动器提前失败时保留退出码与stderr，让该例正常记FAIL，不能因断管丢掉整份报告。
        }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $timeoutMs = 15000
        if (-not $process.WaitForExit($timeoutMs)) {
            try { $process.Kill($true) } catch { }
            $process.WaitForExit($timeoutMs)
            $actual = 124
            $stderr = 'envx 隔离子进程在期限内未退出'
        }
        elseif (-not [System.Threading.Tasks.Task]::WaitAll(@($stdoutTask, $stderrTask), $timeoutMs)) {
            try { $process.Kill($true) } catch { }
            $actual = 124
            $stderr = 'envx 隔离输出未在期限内排空'
        }
        else {
            $actual = $process.ExitCode
            $stdout = $stdoutTask.Result
            $stderr = $stderrTask.Result
        }
    }
    finally {
        $process.Dispose()
    }

    $stdout = $stdout -replace "`r`n", "`n"
    $status = if ($Expect -eq $actual) { 'PASS' } else { 'FAIL' }
    if ($status -eq 'PASS' -and $Validate) {
        $context = [pscustomobject]@{ Exit = $actual; StdOut = $stdout; StdErr = $stderr; StubPath = $stub; RuntimeRoot = $runtimeRoot }
        $ok = $false
        try { $ok = [bool](& $Validate $context) }
        catch { $ok = $false; $note = "输出校验异常：$($_.Exception.Message)" }
        if (-not $ok) {
            $status = 'FAIL'
            if (-not $note) { $note = '退出码正确但 stdout 内容校验失败' }
        }
    }

    $stdoutLines = @($stdout -split "`n")
    $firstOut = (@($stdoutLines) | Where-Object { $_ -and $_.ToString().Trim() } | Select-Object -First 1)
    $summary = if ($firstOut) { [string]$firstOut }
        elseif ($stderr) { 'stderr: ' + (($stderr -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1) }
        else { '(无输出)' }

    $script:Results.Add([pscustomobject]@{
        Name = $Name; Command = $commandLine; Expected = [string]$Expect
        Actual = [string]$actual; Status = $status; Summary = $summary
        Note = $note; StdOut = $stdout; StdErr = $stderr
    })
}

if ($needEnvx) {
    Write-Section 'envx'

    Invoke-Case -Name '--version 输出' -Exe $Envx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'envx 0.9.2' }

    Invoke-EnvxIsolated -Name '无参数列出' -Exe $Envx -Expect 0 -CliArgs @() -Validate {
        param($r)
        $expected = "ENVX_SMOKE_PRESENT`nPATH`n"
        if ($r.RuntimeRoot) { $expected = "DOTNET_ROOT`n" + $expected }
        $r.StdOut -eq $expected -and !$r.StdErr
    }

    Invoke-EnvxIsolated -Name '列出 JSON 不含值' -Exe $Envx -Expect 0 -CliArgs @('--json', '-v') -Validate {
        param($r)
        $items = ($r.StdOut | ConvertFrom-Json).result.variables
        $items.name -contains 'ENVX_SMOKE_PRESENT' -and ($r.StdOut + $r.StdErr) -notmatch '"value"|synthetic-present'
    }

    Invoke-EnvxIsolated -Name '显式列出全部值' -Exe $Envx -Expect 0 -CliArgs @('--reveal') -Validate {
        param($r)
        $expected = "ENVX_SMOKE_PRESENT=synthetic-present`nPATH=$($r.StubPath.Replace('\','\\'))`n"
        if ($r.RuntimeRoot) { $expected = "DOTNET_ROOT=$($r.RuntimeRoot.Replace('\','\\'))`n" + $expected }
        $r.StdOut -eq $expected
    }

    Invoke-EnvxIsolated -Name 'PATH 已设置' -Exe $Envx -Expect 0 -CliArgs @('PATH') -Validate {
        param($r)
        $r.StdOut -match 'exists\s+true' -and
            $r.StdOut -match ('(?m)^value\s+' + [regex]::Escape($r.StubPath.Replace('\','\\')) + '\s*$') -and
            $r.StdOut -notmatch 'synthetic-present'
    }

    Invoke-EnvxIsolated -Name '--json PATH 形状' -Exe $Envx -Expect 0 -CliArgs @('--json', 'PATH') -Validate {
        param($r)
        $o = $r.StdOut | ConvertFrom-Json
        $o.tool -eq 'envx' -and $o.version -eq '0.9.2' -and
            $o.command -eq 'envx' -and $o.ok -eq $true -and
            $o.result.exists -eq $true -and $o.result.value -eq $r.StubPath -and
            $o.result.target -eq 'process' -and $null -eq $o.result.file -and
            $o.result.name -eq 'PATH'
    }

    Invoke-EnvxIsolated -Name '变量未设置' -Exe $Envx -Expect 1 -CliArgs @('ENVX_SMOKE_NO_SUCH_VAR') -Validate {
        param($r)
        $r.StdOut -match 'exists\s+false' -and
            $r.StdOut -match 'ENVX_SMOKE_NO_SUCH_VAR' -and
            $r.StdOut -notmatch 'synthetic-present'
    }

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Envx -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-EnvxIsolated -Name '--target process PATH' -Exe $Envx -Expect 0 `
        -CliArgs @('--target', 'process', 'PATH') -Validate {
        param($r)
        $r.StdOut -match 'exists\s+true' -and
            $r.StdOut -match ('(?m)^value\s+' + [regex]::Escape($r.StubPath.Replace('\','\\')) + '\s*$')
    }

    Invoke-Case -Name '未知 target 退出 3' -Exe $Envx -Expect 3 `
        -CliArgs @('--target', 'no-such')

    $envxDotenv = Join-Path $EnvxDir '.env'
    Invoke-Case -Name '--file .env 列出' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', $envxDotenv) `
        -Validate { param($r) $r.StdOut -match '(?m)^FOO$' -and $r.StdOut -notmatch '=' }

    Invoke-Case -Name '--file .env 显式列出全部值' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', $envxDotenv, '--reveal') `
        -Validate { param($r) $r.StdOut -match '(?m)^FOO=bar' }

    Invoke-Case -Name '--file .env FOO 存在' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', $envxDotenv, 'FOO') `
        -Validate { param($r) $r.StdOut -match 'exists\s+true' }

    Invoke-Case -Name '--file .env 不存在键' -Exe $Envx -Expect 1 `
        -CliArgs @('--file', $envxDotenv, 'ENVX_SMOKE_NO_SUCH_KEY')

    Invoke-Case -Name '--file 缺文件退出 4' -Exe $Envx -Expect 4 `
        -CliArgs @('--file', (Join-Path $EnvxDir 'no-such.env'))

    Invoke-Case -Name '--file 与 --target 同现退出 2' -Exe $Envx -Expect 2 `
        -CliArgs @('--file', $envxDotenv, '--target', 'process', 'FOO')

    Invoke-EnvxIsolated -Name '列出时转义名称且隐藏值' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', '-', '--no-color') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("中文`e[31m`u{202e}=secret`n中文\x1b[31m\u202e=second`n")) `
        -Validate { param($r) $r.StdOut -ceq "中文\x1b[31m\u202e`n中文\\x1b[31m\\u202e`n" -and !$r.StdErr }
    Invoke-EnvxIsolated -Name '安静检查转义缺失名' -Exe $Envx -Expect 1 `
        -CliArgs @('--check', '--names-from', '-', '-q') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("缺失`e[31m`tX`n")) `
        -Validate { param($r) $r.StdOut -ceq "缺失\x1b[31m\tX`n" -and !$r.StdErr }

    Invoke-EnvxIsolated -Name '标准输入中按字面查询单减号键' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', '-', '--json', '--', '-') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("-=sample`n--demo=other`n")) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.name -eq '-' -and $o.result.value -eq 'sample' -and !$r.StdErr
        }
    Invoke-EnvxIsolated -Name '配置键含 NUL 时拒绝整份输入' -Exe $Envx -Expect 3 `
        -CliArgs @('--file', '-', '--json', '--check', 'ENTRY') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("ENTRY=ok`nENTRY`0ONE=do-not-print`n")) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'invalid_line' -and $o.error.message -match 'NUL' -and
                ($r.StdOut + $r.StdErr) -notmatch 'do-not-print|ENTRY'
        }

    Invoke-EnvxIsolated -Name '名称清单汇总重复项与缺失项' -Exe $Envx -Expect 1 `
        -CliArgs @('--check', '--names-from', '-', '--json') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("ENVX_SMOKE_PRESENT`r`nENVX_SMOKE_MISSING`nENVX_SMOKE_PRESENT")) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $s = $o.result.summary
            $s.total -eq 3 -and $s.missing -eq 1 -and $s.empty -eq 0 -and $s.passed -eq 2 -and
                $o.error.code -eq 'check_failed' -and ($r.StdOut + $r.StdErr) -notmatch 'synthetic-present'
        }
    Invoke-EnvxIsolated -Name '非法名称行不泄露值' -Exe $Envx -Expect 3 `
        -CliArgs @('--check', '--names-from', '-', '--json') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("ENVX_SMOKE_PRESENT`nBAD=do-not-print")) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'invalid_name' -and
                ($r.StdOut + $r.StdErr) -notmatch 'do-not-print|synthetic-present'
        }

    $envxStdin = [System.Text.UTF8Encoding]::new($false).GetBytes("FOO=synthetic-stdin`n")
    Invoke-EnvxIsolated -Name '--file - FOO 原始 stdin' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', '-', 'FOO') -StdinBytes $envxStdin -Validate {
        param($r)
        $r.StdOut -match 'exists\s+true' -and
            $r.StdOut -match 'synthetic-stdin' -and
            $r.StdOut -notmatch 'synthetic-present'
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
