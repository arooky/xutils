# ---------------------------------------------------------------- driftx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只改 driftx。
# snapshot / probe-version / check 使用自建 stub 与清空后的子进程环境，不读取真实环境，不运行真实 git/go。
# Invoke-Case 的 -Environment 仅在本段传入；其他工具不传，仍继承原环境。

if ($needDriftx) {
    function New-DriftxSmokeStubBin {
        param([Parameter(Mandatory)][string] $Root)
        $src = Join-Path $Root 'stubsrc'
        $bin = Join-Path $Root 'bin'
        New-Item -ItemType Directory -Force -Path $src, $bin | Out-Null
        $code = @'
package main

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

func main() {
	name := strings.TrimSuffix(strings.ToLower(filepath.Base(os.Args[0])), ".exe")
	if len(os.Args) > 1 && (os.Args[1] == "--version" || os.Args[1] == "version") {
		fmt.Printf("driftx-stub %s 1.0.0\n", name)
		return
	}
	os.Exit(2)
}
'@
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText((Join-Path $src 'main.go'), $code, $utf8)
        Push-Location $src
        try {
            & go mod init example.com/driftxstub | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "driftx stub: go mod init 失败（$LASTEXITCODE）" }
            $out = Join-Path $bin ($(if ($IsWindows) { 'stub.exe' } else { 'stub' }))
            & go build -trimpath -o $out .
            if ($LASTEXITCODE -ne 0) { throw "driftx stub: go build 失败（$LASTEXITCODE）" }
        }
        finally {
            Pop-Location
        }
        $ext = $IsWindows ? '.exe' : ''
        foreach ($name in @('git', 'go', 'python', 'python3', 'node', 'dotnet', 'cmake', 'gcc', 'docker', 'pwsh')) {
            $dest = Join-Path $bin ($name + $ext)
            Copy-Item -LiteralPath $out -Destination $dest -Force
            if (-not $IsWindows) {
                & chmod +x $dest
                if ($LASTEXITCODE -ne 0) { throw "chmod $dest 失败" }
            }
        }
        return $bin
    }

    function New-DriftxSmokeEnv {
        param([Parameter(Mandatory)][string] $StubBin, [Parameter(Mandatory)][string] $Root)
        $homeDir = Join-Path $Root 'home'
        $tempDir = Join-Path $Root 'tmp'
        New-Item -ItemType Directory -Force -Path $homeDir, $tempDir | Out-Null
        $map = @{
            'PATH'               = $StubBin
            'HOME'               = $homeDir
            'USERPROFILE'        = $homeDir
            'USER'               = 'driftx-smoke'
            'USERNAME'           = 'driftx-smoke'
            'TEMP'               = $tempDir
            'TMP'                = $tempDir
            'GOPATH'             = (Join-Path $Root 'gopath')
            'DRIFTX_SMOKE_SYNTH' = '1'
        }
        if ($IsWindows) {
            $map['PATHEXT'] = '.COM;.EXE;.BAT;.CMD'
            foreach ($key in @('SYSTEMROOT', 'WINDIR', 'SYSTEMDRIVE')) {
                $val = [System.Environment]::GetEnvironmentVariable($key)
                if ($val) { $map[$key] = $val }
            }
        }
        return $map
    }

    Write-Section 'driftx'

    $driftxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("driftx-smoke-" + [guid]::NewGuid().ToString('N'))
    $driftxEnv = $null
    $driftxStub = $null
    try {
        [void](New-Item -ItemType Directory -Path $driftxTmp -Force)
        $driftxReady = $Driftx -and (Test-Path -LiteralPath $Driftx)
        if ($driftxReady) {
            if (-not (Get-Command go -ErrorAction SilentlyContinue)) {
                $driftxReady = $false
                $DriftxSkipReason = '无法构建 driftx 合成 stub（go 不可用），不读取真实环境'
            }
            else {
                $driftxStub = New-DriftxSmokeStubBin -Root $driftxTmp
                $driftxEnv = New-DriftxSmokeEnv -StubBin $driftxStub -Root $driftxTmp
            }
        }
        $driftxCase = @{ Exe = $Driftx; RequiresPath = $Driftx; SkipReason = $DriftxSkipReason }
        if ($null -ne $driftxEnv) { $driftxCase.Environment = $driftxEnv }

        Invoke-Case @driftxCase -Name '--version 输出' -Expect 0 `
            -CliArgs @('--version') `
            -Validate { param($r) $r.StdOut.TrimEnd() -eq 'driftx 0.13.0' }

        Invoke-Case @driftxCase -Name '--help 含任务示例' -Expect 0 `
            -CliArgs @('--help') `
            -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'driftx snapshot env.json' -and $r.StdOut -match 'driftx check env.json' -and $r.StdOut -match 'driftx snapshot --help' -and $r.StdOut -match '变量原值' -and $r.StdOut.Contains('--env-state-only') }

        Invoke-Case @driftxCase -Name 'snapshot 帮助含采集示例' -Expect 0 `
            -CliArgs @('snapshot', 'env.json', '--help') `
            -Validate { param($r) $r.StdOut -match 'driftx snapshot --scope path env.json' -and $r.StdOut -match 'driftx snapshot --scope tools --probe-version env.json' -and $r.StdOut -match 'driftx snapshot --scope tools --tools-file extra.txt env.json' -and $r.StdOut -match 'driftx snapshot --scope env --vars-file vars.txt env.json' }

        Invoke-Case @driftxCase -Name 'diff 帮助含比较示例' -Expect 0 `
            -CliArgs @('diff', 'before.json', 'after.json', '--help') `
            -Validate { param($r) $r.StdOut -match 'driftx diff before.json after.json' -and $r.StdOut -match 'driftx diff --scope path before.json after.json' -and $r.StdOut -notmatch '--probe-version' }

        Invoke-Case @driftxCase -Name 'check 帮助含对照示例' -Expect 0 `
            -CliArgs @('check', 'env.json', '--help') `
            -Validate { param($r) $r.StdOut -match 'driftx check env.json' -and $r.StdOut -match 'driftx check --scope path env.json' -and $r.StdOut -match '不会从空数组猜测' -and $r.StdOut -match 'driftx check --scope env --vars-file vars.txt env.json' -and $r.StdOut -notmatch '--dry-run' }
        $captureCase = @{ Exe = $Driftx; RequiresPath = $Driftx; SkipReason = $DriftxSkipReason }
        if ($null -ne $driftxEnv) {
            $captureCase.Environment = $driftxEnv
        }
        else {
            $captureCase.RequiresPath = Join-Path $driftxTmp 'driftx-stub-missing'
            $captureCase.SkipReason = '无合成 stub，跳过会读取环境的 driftx 用例'
        }
        $driftxLeftHash = $null
        $left = Join-Path $driftxTmp 'before.json'
        $right = Join-Path $driftxTmp 'after.json'
        if ($null -ne $driftxEnv) { Push-Location $driftxEnv['HOME'] }
        try {
        $snap = Join-Path $driftxTmp 'env.json'
        Invoke-Case @captureCase -Name 'snapshot 写出 JSON' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--env-values', $snap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $user = @($o.result.snapshot.env) | Where-Object { $_.name -eq 'USERNAME' } | Select-Object -First 1
                $git = @($o.result.snapshot.tools) | Where-Object { $_.name -eq 'git' } | Select-Object -First 1
                $o.ok -eq $true -and $o.tool -eq 'driftx' -and $o.command -eq 'snapshot' -and
                    $o.version -eq '0.13.0' -and $null -eq $o.error -and
                    $o.result.written -eq $true -and $o.result.snapshot.schema -eq 'driftx.snapshot.v1' -and
                    (@($o.result.scope) -join ',') -eq 'path,tools,env' -and
                    @($o.result.snapshot.path).Count -eq 1 -and @($o.result.snapshot.path)[0] -eq $driftxStub -and
                    $user.set -eq $true -and $user.value -eq 'driftx-smoke' -and
                    $git.found -eq $true -and $null -eq $git.version -and
                    (Test-Path -LiteralPath $snap)
            }

        $snapshotHash = (Get-FileHash -LiteralPath $snap -Algorithm SHA256).Hash
        Invoke-Case @captureCase -Name '预览拒绝已有快照' -Expect 3 `
            -CliArgs @('--json', 'snapshot', '--dry-run', $snap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.error.code -ceq 'snapshot_conflict' -and $null -eq $o.result -and
                    (Get-FileHash -LiteralPath $snap -Algorithm SHA256).Hash -eq $snapshotHash
            }
        Invoke-Case @captureCase -Name '重复保存保留原快照' -Expect 3 `
            -CliArgs @('snapshot', '--scope', 'path', $snap) `
            -Validate { param($r)
                $r.StdErr.Contains('新文件名') -and
                    (Get-FileHash -LiteralPath $snap -Algorithm SHA256).Hash -eq $snapshotHash
            }

        Invoke-Case @captureCase -Name 'snapshot before.json' -Expect 0 `
            -CliArgs @('snapshot', '--env-values', $left)
        Invoke-Case @captureCase -Name 'snapshot after.json' -Expect 0 `
            -CliArgs @('snapshot', '--env-values', $right)
        Invoke-Case @captureCase -Name 'diff 无差异退出 0' -Expect 0 `
            -CliArgs @('diff', $left, $right) `
            -Validate { param($r) $r.StdOut -match 'identical  true' }

        $scoped = Join-Path $driftxTmp 'scoped.json'
        Invoke-Case @captureCase -Name 'snapshot --scope path' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--scope', 'path', $scoped) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.13.0' -and
                    (@($o.result.scope) -join ',') -eq 'path' -and
                    @($o.result.snapshot.tools).Count -eq 0 -and
                    @($o.result.snapshot.env).Count -eq 0
            }

        if ($driftxReady -and (Test-Path -LiteralPath $right)) {
            $rightDoc = Get-Content -Raw -LiteralPath $right | ConvertFrom-Json
            if ($rightDoc.env -and @($rightDoc.env).Count -gt 0) {
                $rightDoc.env[0].set = $true
                $rightDoc.env[0].value = 'driftx-smoke-scope'
                $utf8 = New-Object System.Text.UTF8Encoding $false
                [System.IO.File]::WriteAllText($right, ($rightDoc | ConvertTo-Json -Depth 8), $utf8)
            }
        }
        Invoke-Case @captureCase -Name 'diff --scope path 忽略 env 差异' -Expect 0 `
            -CliArgs @('diff', '--scope', 'path', $left, $right) `
            -Validate { param($r) $r.StdOut -match 'identical  true' }
        Invoke-Case @captureCase -Name 'diff 全开检出 env 差异退出 1' -Expect 1 `
            -CliArgs @('diff', $left, $right)

        $probeSnap = Join-Path $driftxTmp 'tools-version.json'
        Invoke-Case @captureCase -Name 'snapshot --scope tools --probe-version' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--scope', 'tools', '--probe-version', $probeSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                if (-not ($o.ok -eq $true -and $o.version -eq '0.13.0' -and (@($o.result.scope) -join ',') -eq 'tools')) {
                    return $false
                }
                $tools = @($o.result.snapshot.tools)
                $gitTool = $tools | Where-Object { $_.name -eq 'git' } | Select-Object -First 1
                $goTool = $tools | Where-Object { $_.name -eq 'go' } | Select-Object -First 1
                return [bool]($gitTool -and $gitTool.found -eq $true -and "$($gitTool.version)" -eq 'driftx-stub git 1.0.0' -and
                    $goTool -and $goTool.found -eq $true -and "$($goTool.version)" -eq 'driftx-stub go 1.0.0')
            }

        $toolsFile = Join-Path $driftxTmp 'extra.txt'
        $utf8NoBom = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText($toolsFile, "# smoke extra`r`n`r`ngit`r`n", $utf8NoBom)
        $toolsSnap = Join-Path $driftxTmp 'tools-file.json'
        Invoke-Case @captureCase -Name 'snapshot --scope tools --tools-file 含 git' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--scope', 'tools', '--tools-file', $toolsFile, $toolsSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                if (-not ($o.ok -eq $true -and $o.version -eq '0.13.0' -and (@($o.result.scope) -join ',') -eq 'tools')) {
                    return $false
                }
                $tools = @($o.result.snapshot.tools)
                $gitTool = $tools | Where-Object { $_.name -eq 'git' } | Select-Object -First 1
                return [bool]($gitTool -and $gitTool.found -eq $true -and $null -eq $gitTool.version -and $tools.Count -eq 10)
            }
        $varsFile = Join-Path $driftxTmp 'vars.txt'
        [System.IO.File]::WriteAllText($varsFile, "# synthetic variables`r`nDRIFTX_SMOKE_SYNTH`r`nDRIFTX_SMOKE_EMPTY`r`nDRIFTX_SMOKE_UNSET`r`nDRIFTX_SMOKE_SYNTH`r`n", $utf8NoBom)
        if ($null -ne $driftxEnv) { $driftxEnv['DRIFTX_SMOKE_EMPTY'] = '' }
        $varsSnap = Join-Path $driftxTmp 'vars.json'
        Invoke-Case @captureCase -Name 'snapshot --vars-file 追加合成变量' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--env-values', '--scope', 'env', '--vars-file', $varsFile, $varsSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $entries = @($o.result.snapshot.env)
                $o.ok -eq $true -and $o.version -eq '0.13.0' -and $entries.Count -eq 19 -and
                    $entries[16].name -eq 'DRIFTX_SMOKE_SYNTH' -and $entries[16].value -eq '1' -and
                    $entries[17].set -eq $true -and $entries[17].value -eq '' -and
                    $entries[18].set -eq $false -and $null -eq $entries[18].value
            }
        Invoke-Case @captureCase -Name 'check --vars-file 相同且不写盘' -Expect 0 `
            -CliArgs @('--json', 'check', '--scope', 'env', '--vars-file', $varsFile, $varsSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.diff.identical -eq $true -and $o.result.diff.right -eq 'current'
            }
        $requirements = Join-Path $driftxTmp 'requirements.json'
        [IO.File]::WriteAllText($requirements, '{"schema":"driftx.requirements.v1","tools":[{"name":"git","version":"driftx-stub git 1.0.0"}],"env":[{"name":"DRIFTX_SMOKE_SYNTH","state":"nonempty"}]}')
        Invoke-Case @captureCase -Name '只读要求默认不执行工具' -Expect 1 `
            -CliArgs @('verify', '--json', $requirements) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.error.code -ceq 'requirements_not_met' -and $o.result.failed -eq 1 -and
                    $o.result.checks[0].status -ceq 'version_not_probed' -and $o.result.checks[1].status -ceq 'ok'
            }
        Invoke-Case @captureCase -Name '只对明确授权的内置工具验证版本' -Expect 0 `
            -CliArgs @('verify', '--json', '--probe-version', $requirements) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.result.satisfied -and $o.result.failed -eq 0 -and
                    @($o.result.checks).Count -eq 2 -and ($r.StdOut + $r.StdErr) -notmatch 'driftx-stub|"value"'
            }
        $stateSnap = Join-Path $driftxTmp 'states.json'
        Invoke-Case @captureCase -Name '状态快照只保留合成变量名称和三态' -Expect 0 `
            -CliArgs @('snapshot', '--scope', 'env', '--vars-file', $varsFile, '--json', $stateSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $raw = [IO.File]::ReadAllText($stateSnap)
                $disk = $raw | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -ceq '0.13.0' -and $o.result.env_total -eq 19 -and
                    $o.result.snapshot.schema -ceq 'driftx.snapshot.v2' -and $disk.schema -ceq 'driftx.snapshot.v2' -and
                    @($disk.env).Count -eq 0 -and @($disk.env_states).Count -eq 19 -and
                    $disk.env_states[16].name -ceq 'DRIFTX_SMOKE_SYNTH' -and $disk.env_states[16].state -ceq 'nonempty' -and
                    $disk.env_states[17].state -ceq 'empty' -and $disk.env_states[18].state -ceq 'unset' -and
                    ($raw + $r.StdOut + $r.StdErr) -notmatch '"value"|driftx-smoke"'
            }
        Invoke-Case @captureCase -Name '复用状态快照名单，不加载原清单或探测版本' -Expect 0 `
            -CliArgs @('check', '--use-snapshot-scope', '--json', $stateSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.use_snapshot_scope -eq $true -and
                    ($o.result.scope -join ',') -ceq 'env' -and $o.result.probe_version -eq $false -and
                    $o.result.diff.env_comparison -ceq 'state_only' -and $o.result.diff.identical -eq $true -and
                    @($o.result.diff.env).Count -eq 0 -and $r.StdErr.Length -eq 0
            }
        Invoke-Case @captureCase -Name '复用范围拒绝旧快照' -Expect 3 `
            -CliArgs @('check', '--use-snapshot-scope', '--json', $varsSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -ceq 'invalid_snapshot'
            }
        Invoke-Case @captureCase -Name '旧新混比自动降为状态比较' -Expect 0 `
            -CliArgs @('diff', '--scope', 'env', '--json', $varsSnap, $stateSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.identical -eq $true -and $o.result.env_comparison -ceq 'state_only' -and
                    @($o.result.env).Count -eq 0 -and $r.StdErr.Length -eq 0
            }
        Invoke-Case @captureCase -Name '状态模式须选择 env' -Expect 2 `
            -CliArgs @('snapshot', '--scope', 'tools', '--env-state-only', '--json', $stateSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -ceq 'usage_error'
            }
        Invoke-Case @captureCase -Name 'diff 忽略不存在的 vars-file' -Expect 0 `
            -CliArgs @('diff', '--vars-file', (Join-Path $driftxTmp 'missing-vars.txt'), $varsSnap, $varsSnap)
        $badVars = Join-Path $driftxTmp 'bad-vars.txt'
        [System.IO.File]::WriteAllText($badVars, 'PATH', $utf8NoBom)
        Invoke-Case @captureCase -Name 'env scope 关闭仍校验 vars-file' -Expect 3 `
            -CliArgs @('snapshot', '--scope', 'path', '--vars-file', $badVars, (Join-Path $driftxTmp 'unused-vars.json'))
        Invoke-Case @captureCase -Name 'vars-file 显式空路径退出 3' -Expect 3 `
            -CliArgs @('snapshot', '--vars-file=', (Join-Path $driftxTmp 'unused-empty-vars.json'))

        $missingTools = Join-Path $driftxTmp 'no-such-tools.txt'
        Invoke-Case @captureCase -Name 'snapshot --tools-file 缺文件退出 4' -Expect 4 `
            -CliArgs @('snapshot', '--scope', 'tools', '--tools-file', $missingTools, (Join-Path $driftxTmp 'unused.json'))

        if (Test-Path -LiteralPath $left) {
            $driftxLeftHash = (Get-FileHash -LiteralPath $left -Algorithm SHA256).Hash
        }
        Invoke-Case @captureCase -Name 'check 人类轨相同' -Expect 0 `
            -CliArgs @('check', $left) `
            -Validate { param($r) $r.StdOut -match 'baseline' -and $r.StdOut -match 'current    current' -and $r.StdOut -match 'identical  true' }
        Invoke-Case @captureCase -Name 'check JSON 相同' -Expect 0 `
            -CliArgs @('--json', 'check', $left) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'check' -and $o.version -eq '0.13.0' -and
                    $o.result.probe_version -eq $false -and $o.result.diff.right -eq 'current' -and
                    $o.result.diff.identical -eq $true -and $null -eq $o.error
            }
        Invoke-Case @captureCase -Name 'check quiet 相同' -Expect 0 `
            -CliArgs @('-q', 'check', $left) `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
        $differ = $null
        if ($null -ne $driftxEnv) {
            $differ = @{}
            foreach ($key in $driftxEnv.Keys) { $differ[$key] = $driftxEnv[$key] }
            $differ['HOME'] = Join-Path $driftxTmp 'home-other'
        }
        $differCase = @{ Exe = $Driftx; RequiresPath = $captureCase.RequiresPath; SkipReason = $captureCase.SkipReason }
        if ($null -ne $differ) { $differCase.Environment = $differ }
        Invoke-Case @differCase -Name '状态基线不比较非空值变化' -Expect 0 `
            -CliArgs @('check', '--scope', 'env', '--vars-file', $varsFile, '-v', $stateSnap) `
            -Validate { param($r)
                $r.StdOut.Contains('未比较原值') -and $r.StdOut.Contains('identical  true') -and
                    ($r.StdOut + $r.StdErr) -notmatch 'home-other'
            }
        Invoke-Case @differCase -Name 'check JSON 有差异' -Expect 1 `
            -CliArgs @('--json', 'check', $left) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $hit = @($o.result.diff.env) | Where-Object { $_.name -eq 'HOME' } | Select-Object -First 1
                $o.ok -eq $false -and $o.command -eq 'check' -and $o.error.code -eq 'not_identical' -and
                    $null -ne $o.result -and $o.result.diff.right -eq 'current' -and $null -ne $hit
            }
        Invoke-Case @differCase -Name 'check quiet 有差异' -Expect 1 `
            -CliArgs @('-q', 'check', $left) `
            -Validate { param($r) $r.StdOut -match 'env HOME' }
        $bad = Join-Path $driftxTmp 'bad.json'
        [System.IO.File]::WriteAllText($bad, '{')
        Invoke-Case @captureCase -Name 'check 坏基线退出 3' -Expect 3 `
            -CliArgs @('check', '--tools-file', $missingTools, $bad)
        Invoke-Case @captureCase -Name 'check 缺基线退出 4' -Expect 4 `
            -CliArgs @('check', (Join-Path $driftxTmp 'missing-baseline.json'))
        Invoke-Case @captureCase -Name 'check 目录退出 3' -Expect 3 `
            -CliArgs @('check', $driftxTmp)
        Invoke-Case @captureCase -Name 'check 缺参退出 2' -Expect 2 `
            -CliArgs @('check')
        }
        finally {
            if ($null -ne $driftxEnv) { Pop-Location }
        }
        if ($driftxLeftHash -and (Test-Path -LiteralPath $left)) {
            $afterHash = (Get-FileHash -LiteralPath $left -Algorithm SHA256).Hash
            if ($afterHash -ne $driftxLeftHash) { throw 'driftx check 改写了基线' }
        }
        if (Test-Path -LiteralPath (Join-Path $driftxTmp 'current')) {
            throw 'driftx check 把 current 写成了文件'
        }
    }
    finally {
        if (Test-Path -LiteralPath $driftxTmp) {
            Remove-Item -LiteralPath $driftxTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
