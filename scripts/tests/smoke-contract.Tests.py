"""smoke 拆分兼容回归：冻结原件结构保全 + 隔离进程差分；不是产品验收。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys


REPO = Path(__file__).resolve().parents[2]
BASELINE = "65874dfc5893b0f090286cf4ec021c953c9528dc"
FOOTER = "# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。\n$SmokeCaseCompleted = $true\n"
MARKER = r"^# -+ ([a-z]+) 用例\n"
WATCHFILE_OLD_WRITE = '            [System.IO.File]::WriteAllText($keep, "line1`nCHANGED_LINE`nline3`n")\n'
WATCHFILE_NEW_WRITE = """            # 打开已有文件并一次写入更长内容，避免 Create 先截断触发空文件事件。
            $diffBytes = [System.Text.UTF8Encoding]::new($false).GetBytes("line1`nCHANGED_LINE`nline3`n")
            $diffStream = [System.IO.File]::Open($keep, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite)
            try {
                $diffStream.Write($diffBytes, 0, $diffBytes.Length)
                $diffStream.Flush()
            }
            finally { $diffStream.Dispose() }
"""
# 冻结入口之后已发布的版本断言。只允许指定版本和出现次数，其他字节仍逐字核对。
VERSION_UPDATES = {
    "proctree": (r"0\.6\.0", r"0\.7\.1", 1),
    "diffline": ("0.6.0", "0.6.5", 13),
    "dnsx": ("0.12.0", "0.12.4", 14),
    "driftx": ("0.7.0", "0.11.1", 7),
    "emptyx": ("0.4.4", "0.5.2", 2),
    "encx": ("0.12.0", "0.13.1", 3),
    "envx": ("0.6.0", "0.8.0", 2),
    "gitrecent": ("0.7.0", "0.12.0", 5),
    "gitwhy": ("0.6.0", "0.8.1", 6),
    "hashx": (r"0\.13\.0", r"0\.14\.1", 2),
    "headx": (r"0\.14\.2", r"0\.16\.0", 1),
    "jsoncheck": ("0.8.0", "0.14.0", 5),
    "kvx": ("0.8.0", "0.11.1", 5),
    "linex": ("0.6.0", "0.7.1", 4),
    "newerx": ("0.5.0", "0.5.3", 3),
    "ownx": (r"0\.10\.2", r"0\.12\.1", 1),
    "pathx": ("0.8.3", "0.8.7", 1),
    "pidofx": (r"0\.6\.3", r"0\.7\.1", 1),
    "portcheck": ("0.4.1", "0.4.3", 3),
    "recentx": ("0.5.2", "0.7.2", 2),
    "retryx": ("0.4.0", "0.4.3", 2),
    "runx": ("0.7.1", "0.11.1", 8),
    "sizex": ("0.8.1", "0.9.3", 3),
    "timex": ("0.6.0", "0.7.1", 2),
    "urlx": ("0.9.3", "0.11.0", 4),
    "waitx": ("0.10.1", "0.11.1", 1),
    "watchfile": (r"0\.8\.1", r"0\.8\.5", 1),
    "whichx": ("0.7.0", "0.7.4", 1),
    "logx": ("0.11.3", "0.17.0", 14),
    "exitx": ("0.4.2", "0.5.0", 5),
}
REPORT_SCENARIOS = {
    "selected", "uppercase", "all", "default-all", "generate", "executor", "timeout",
    "development-debug", "development-release", "development-go-skip", "development-cpp-skip",
    "build-dotnet", "build-go", "build-cpp", "build-cpp-configure-fail",
}
NO_REPORT_SCENARIOS = {
    "invalid", "missing-fixtures", "missing-explicit", "build-conflict", "early-case-exit",
    "real-retryx-helper-fail", "real-portcheck-helper-fail", "real-dnsx-helper-fail",
    "development-dotnet-missing", "build-dotnet-fail", "build-go-fail",
}


def read(path):
    return Path(path).read_text(encoding="utf-8-sig").replace("\r\n", "\n")


def sections(original):
    marks = list(re.finditer(MARKER, original, re.M))
    end = original.index("# ---------------------------------------------------------------- 汇总")
    return {m[1]: original[m.start():marks[i + 1].start() if i + 1 < len(marks) else end]
            for i, m in enumerate(marks)}


def verify_structure(original, run):
    chunks = sections(original)
    assert len(chunks) == 30
    actual = set(p.stem for p in (REPO / "scripts/smoke/cases").glob("*.ps1"))
    assert actual == set(chunks), (actual, set(chunks))
    hashes = {}
    expected_hashes = {}
    for name, chunk in chunks.items():
        expected_chunk = chunk
        if name in VERSION_UPDATES:
            old, new, count = VERSION_UPDATES[name]
            assert chunk.count(old) == count, name
            expected_chunk = chunk.replace(old, new)
        if name == "diffline":
            anchor = '        # 原始字节进 stdin。不用 PowerShell 文本管道，避免改编码或换行。\n'
            assert expected_chunk.count(anchor) == 1
            extra = r"""        $difflineMovedLeft = Join-Path $difflineTmp 'moved-left.txt'
        $difflineMovedRight = Join-Path $difflineTmp 'moved-right.txt'
        [IO.File]::WriteAllText($difflineMovedLeft, "A`nB`nC`nD", $utf8NoBom)
        [IO.File]::WriteAllText($difflineMovedRight, "C`nD`nA`nB", $utf8NoBom)
        Invoke-Case -Name '交叉移动保留并列选择' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflineMovedLeft, $difflineMovedRight) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $h = $o.result.hunks
                $o.error.code -ceq 'different' -and $h.Count -eq 2 -and
                    $h[0].kind -ceq 'delete' -and $h[0].left_start -eq 1 -and $h[0].left_count -eq 2 -and
                    $h[1].kind -ceq 'add' -and $h[1].right_start -eq 3 -and $h[1].right_count -eq 2 -and
                    $r.StdErr.Length -eq 0
            }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "driftx":
            # 保留原用例，逐字核对本版新增断言和场景。
            old_help = " -match '变量原值' }"
            assert expected_chunk.count(old_help) == 1
            expected_chunk = expected_chunk.replace(old_help, " -match '变量原值' -and $r.StdOut.Contains('--env-state-only') }")
            anchor = "        Invoke-Case @captureCase -Name 'diff 忽略不存在的 vars-file' -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""        $requirements = Join-Path $driftxTmp 'requirements.json'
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
            -CliArgs @('snapshot', '--scope', 'env', '--env-state-only', '--vars-file', $varsFile, '--json', $stateSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $raw = [IO.File]::ReadAllText($stateSnap)
                $disk = $raw | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -ceq '0.11.1' -and $o.result.env_total -eq 19 -and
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
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "        Invoke-Case @differCase -Name 'check JSON 有差异' -Expect 1 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""        Invoke-Case @differCase -Name '状态基线不比较非空值变化' -Expect 0 `
            -CliArgs @('check', '--scope', 'env', '--vars-file', $varsFile, '-v', $stateSnap) `
            -Validate { param($r)
                $r.StdOut.Contains('未比较原值') -and $r.StdOut.Contains('identical  true') -and
                    ($r.StdOut + $r.StdErr) -notmatch 'home-other'
            }
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "emptyx":
            # 保留原用例，逐字核对本版新增断言和场景。
            anchor = "                $s.Contains('没有找到空项仍算成功') -and\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""                $s.Contains('emptyx -0 --kind file .') -and
                $s.Contains('-0, --zero') -and $s.Contains('NUL') -and
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "    $emptyxTmp = Join-Path ([System.IO.Path]::GetTempPath()) (\"emptyx-smoke-\" + [guid]::NewGuid().ToString('N'))\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    Invoke-Case -Name '--zero 零命中写零字节' -Exe $Emptyx -Expect 0 -UseArgumentList `
        -CliArgs @('--zero', $Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Length -eq 0 }

    Invoke-Case -Name '--zero 与 --json 互斥' -Exe $Emptyx -Expect 2 `
        -CliArgs @('--zero', '--json', $Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -ceq 'usage_error' -and
                $r.StdErr.Contains('--json') -and $r.StdErr.Contains('--zero')
        }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "        Invoke-Case -Name '临时树：空文件、空目录与非空项' -Exe $Emptyx -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""        Invoke-Case -Name '-0 完整路径，逐项 NUL 终止' -Exe $Emptyx -Expect 0 -UseArgumentList `
            -CliArgs @('-0', '--kind', 'file', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $paths = @(
                    (Join-Path $emptyxTmp 'build/empty.txt')
                    (Join-Path $emptyxTmp 'sub/inner.txt')
                    (Join-Path $emptyxTmp 'z.txt')
                )
                $want = ($paths -join "`0") + "`0"
                $r.StdOut.Equals($want, [StringComparison]::Ordinal) -and $r.StdErr.Length -eq 0
            }
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "        Invoke-Case -Name '-L --json 进入目录链接' -Exe $Emptyx -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""        $linkRoot = $emptyxFollowLink + [IO.Path]::DirectorySeparatorChar
        Invoke-Case -Name '尾分隔符不能绕过默认跳过链接' -Exe $Emptyx -Expect 0 -UseArgumentList `
            -CliArgs @('-0', $linkRoot) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr.Length -eq 0 }

        Invoke-Case -Name '-L --zero -q 进入带尾分隔符的链接根' -Exe $Emptyx -Expect 0 -UseArgumentList `
            -CliArgs @('-L', '--zero', '-q', $linkRoot) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $want = (Join-Path $emptyxFollowLink 'z.txt') + "`0"
                $r.StdOut.Equals($want, [StringComparison]::Ordinal) -and $r.StdErr.Length -eq 0
            }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "encx":
            anchor = "    Invoke-Case -Name '-V 输出版本'"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    $listFile = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($encxMain + [char]0))
        Invoke-Case -Name '只读 NUL 路径清单' -Exe $Encx -Expect 0 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.files.Count -eq 1 -and $o.result.files[0].path -ceq $encxMain
            }
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($encxMain))
        Invoke-Case -Name '拒绝截断 NUL 清单' -Exe $Encx -Expect 3 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.error.code -eq 'invalid_path' -and $null -eq $o.result
            }
    } finally {
        [System.IO.File]::Delete($listFile)
    }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            # 版本和 man 同时使用正则，另三处 JSON 字符串在上表中精确校验。
            assert expected_chunk.count(r"0\.12\.0") == 2
            expected_chunk = expected_chunk.replace(r"0\.12\.0", r"0\.13\.1")
        if name == "envx":
            # 仅在框架依赖 apphost 下传入明确的私有运行时根，Windows 与 Linux 同一规则。
            before = "if (-not $IsWindows -and (Test-Path -LiteralPath ([System.IO.Path]::ChangeExtension($exeFull,"
            assert expected_chunk.count(before) == 1
            expected_chunk = expected_chunk.replace(before, before.replace("-not $IsWindows -and ", ""))
            expected_chunk = expected_chunk.replace("# Linux 私有运行时的框架依赖 apphost", "# 私有运行时的框架依赖 apphost")
            anchor = "    $envxStdin = "
            assert expected_chunk.count(anchor) == 1
            extra = r"""    Invoke-EnvxIsolated -Name '名称清单汇总重复项与缺失项' -Exe $Envx -Expect 1 `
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

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "gitrecent":
            anchor = "        Invoke-Case -Name '--range quiet 仍只列文件' -Exe $Gitrecent -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""        Invoke-Case -Name '--files-only --existing -0 按扩展名导出' -Exe $Gitrecent -Expect 0 -UseArgumentList `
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

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "    }\n    finally {\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""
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
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "gitwhy":
            anchor = "        Invoke-Case -Name '--history 2 临时路径' -Exe $Gitwhy -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""        Invoke-Case -Name '--show-files 按首行归属取文件' -Exe $Gitwhy -Expect 0 `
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

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "hashx":
            # 首例改用用户在工作目录准备的文件，仍精确匹配整条摘要命令。
            first_example = "hashx samples/fixtures/tree/src/main.cpp"
            assert expected_chunk.count(first_example) == 1
            expected_chunk = expected_chunk.replace(first_example, r"hashx before\.txt")
            anchor = "        Invoke-Case -Name 'verify 缺省忽略多余文件' -Exe $Hashx -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""        Invoke-Case -Name 'manifest --directories 记录目录结构' -Exe $Hashx -Expect 0 `
            -CliArgs @('manifest', '--directories', '--json', $hashxStrictTmp) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.schema -ceq 'hashx/manifest/v2' -and
                    $o.result.directory_count -eq 1 -and $o.result.directories[0] -ceq 'tree'
            }

        Invoke-Case -Name 'diff --manifests 只比较历史清单' -Exe $Hashx -Expect 0 `
            -CliArgs @('diff', '--manifests', '--renames', '--json', $manFile, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.mode -ceq 'manifests' -and
                    $o.result.unchanged_count -eq 1 -and $o.result.added_count -eq 0 -and
                    @($o.result.rename_candidates).Count -eq 0 -and $r.StdErr.Length -eq 0
            }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "headx":
            anchor = "    Invoke-Case -Name '-V 输出版本'"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    $listFile = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($headxMain + [char]0))
        Invoke-Case -Name '只读 NUL 路径清单' -Exe $Headx -Expect 0 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.files.Count -eq 1 -and $o.result.files[0].path -ceq $headxMain
            }
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($headxMain))
        Invoke-Case -Name '拒绝截断 NUL 清单' -Exe $Headx -Expect 3 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.error.code -eq 'invalid_path' -and $null -eq $o.result
            }
    } finally {
        [System.IO.File]::Delete($listFile)
    }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "    # 最小 PNG"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    $emptyZip = Join-Path $headxTmp 'empty.zip'
    [byte[]]$endRecord = [byte[]]::new(22)
    ([byte[]](0x50, 0x4B, 0x05, 0x06)).CopyTo($endRecord, 0)
    [IO.File]::WriteAllBytes($emptyZip, $endRecord)
    Invoke-Case -Name '区分可读目录与空 ZIP' -Exe $Headx -Expect 0 `
        -CliArgs @('--entries', '--diagnose', '--json', $headxZip, $emptyZip) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $files = ($r.StdOut | ConvertFrom-Json).result.files
            $files.Count -eq 2 -and $files[0].zip.diagnostic.status -eq 'complete' -and
                $files[1].zip.diagnostic.status -eq 'empty' -and $files[1].zip.entries.Count -eq 0
        }
    Invoke-Case -Name '诊断需要条目检查' -Exe $Headx -Expect 2 `
        -CliArgs @('--diagnose', '--json', $headxZip) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).error.code -eq 'usage_error' }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            # 同一用例同时断言正则版本和 JSON 字符串，只更新各一处。
            assert expected_chunk.count("0.14.2") == 1
            expected_chunk = expected_chunk.replace("0.14.2", "0.16.0")
        if name == "jsoncheck":
            anchor = "\n    Invoke-Case -Name '非法 JSON（结果为否）'"
            assert expected_chunk.count(anchor) == 1
            extra = r"""
    Invoke-Case -Name '--assert 节点存在且为 null' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', '--assert', '/ok', '--assert', 'null:/ok', '-') `
        -StdIn @('{"ok":null}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $items = $o.result.assertions
            $o.ok -eq $true -and $items.Count -eq 2 -and $items[0].passed -eq $true -and
                $null -eq $items[0].expected_type -and $items[0].actual_type -ceq 'null' -and
                $items[1].expected_type -ceq 'null' -and $items[1].passed -eq $true
        }

    Invoke-Case -Name '--assert 缺失、类型不符后仍检查根' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--json', '--assert', '/missing', '--assert', 'number:/ok', '--assert', 'object:', '-') `
        -StdIn @('{"ok":null}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $items = $o.result.assertions
            $o.ok -eq $false -and $o.error.code -ceq 'assertion_failed' -and $items.Count -eq 3 -and
                $items[0].error_code -ceq 'not_found' -and $null -eq $items[0].actual_type -and
                $items[1].error_code -ceq 'type_mismatch' -and $items[1].actual_type -ceq 'null' -and
                $items[2].pointer -ceq '' -and $items[2].passed -eq $true
        }

    Invoke-Case -Name '质量汇总限制样本并隐藏输入值' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--input-format', 'jsonl', '--quality', '--assert', 'boolean:/ok', '--sample-limit', '1', '--json', '-') `
        -StdIn @('{"ok":true}', '{"ok":"quality-private"}', '{}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -ceq 'quality' -and $o.error.code -ceq 'quality_failed' -and
                $o.result.invalid -eq 2 -and $o.result.pointers[0].missing -eq 1 -and
                $o.result.samples.Count -eq 1 -and $o.result.samples[0].record_line -eq 2 -and
                $o.result.omitted -eq 1 -and $r.StdOut -notmatch 'quality-private' -and $r.StdErr -eq ''
        }

    $qualityRules = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($qualityRules, '{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status"]}')
        Invoke-Case -Name '复用质量规则区分字符串与数字' -Exe $Jsoncheck -Expect 1 `
            -CliArgs @('--input-format', 'jsonl', '--quality', '--rules', $qualityRules, '--json', '-') `
            -StdIn @('{"msg":"private","service":"api","status":503}', '{"service":"web","status":"503"}') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.StdErr -eq '' -and $o.command -ceq 'quality' -and $o.error.code -ceq 'quality_failed' -and
                    $o.result.valid -eq 1 -and $o.result.pointers[1].type_mismatches -eq 1 -and
                    $o.result.samples[0].record_line -eq 2 -and $r.StdOut -notmatch 'private|503'
            }

        [IO.File]::WriteAllText($qualityRules, '{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status","string:/msg"],"min_records":1,"non_empty":["/msg"],"enums":{"/service":["api","web"]}}')
        Invoke-Case -Name '整批行数达标，同一行空串和枚举不符只算一次失败' -Exe $Jsoncheck -Expect 1 `
            -CliArgs @('--input-format', 'jsonl', '--quality', '--rules', $qualityRules, '--json', '-') `
            -StdIn @('{"service":"api","status":200,"msg":"完成"}', '{"service":"private","status":503,"msg":""}') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.StdErr -eq '' -and $o.error.code -ceq 'quality_failed' -and $o.result.min_records_met -eq $true -and
                    $o.result.invalid -eq 1 -and $o.result.assertion_failures -eq 1 -and $o.result.valid -eq 1 -and
                    $o.result.pointers[0].enum_mismatches -eq 1 -and $o.result.pointers[2].empty_strings -eq 1 -and
                    $o.result.samples.Count -eq 2 -and $r.StdOut -notmatch 'private|api|web|503|完成'
            }

        [IO.File]::WriteAllText($qualityRules, '{"schema":"jsoncheck.rules.v1","assertions":["/private","number:/private"]}')
        Invoke-Case -Name '拒绝重复规则，隐藏指针并先于业务文件返回' -Exe $Jsoncheck -Expect 3 `
            -CliArgs @('--input-format', 'jsonl', '--quality', '--rules', $qualityRules, '--json', 'missing-private.jsonl') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.StdErr -eq '' -and $o.command -ceq 'quality' -and $o.error.code -ceq 'invalid_rules' -and
                    $null -eq $o.result -and $r.StdOut -notmatch 'private'
            }
    } finally {
        Remove-Item -LiteralPath $qualityRules -Force
    }

    Invoke-Case -Name '按基准逐行比较，坏行后继续' -Exe $Jsoncheck -Expect 3 `
        -CliArgs @('--baseline', $jsonObject, '--pointer', '/ok', '--input-format', 'jsonl', '--json', '-') `
        -RequiresPath $jsonObject `
        -StdIn @('{"ok":true}', '{', '{"ok":false}') `
        -Validate { param($r)
            $rows = @($r.StdOut.TrimEnd() -split "\r?\n" | ForEach-Object { $_ | ConvertFrom-Json })
            $rows.Count -eq 3 -and $rows[0].command -ceq 'baseline' -and $rows[0].result.equal -and
                $rows[1].error.code -ceq 'invalid_json' -and $rows[2].record_line -eq 3 -and $rows[2].ok
        }

    Invoke-Case -Name 'diff --structure 子树相同' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('diff', $jsonObject, $jsonCompact, '--structure', '--pointer', '/ok', '-q') `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut.TrimEnd() -ceq 'equal' }

    Invoke-Case -Name 'diff --structure 缺失数组' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('diff', $jsonObject, $jsonCompact, '--structure', '--json') `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -ceq 'diff' -and $o.ok -eq $false -and $o.error.code -ceq 'structure_mismatch' -and
                $o.result.equal -eq $false -and $o.result.changes.Count -eq 1 -and
                $o.result.changes[0].pointer -ceq '/tags' -and $o.result.changes[0].kind -ceq 'missing' -and
                $o.result.changes[0].before_type -ceq 'array' -and $null -eq $o.result.changes[0].after_type
        }
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "kvx":
            # 只允许在原比较用例前加入键结构检查，原有用例仍逐字核验。
            anchor = "    Invoke-Case -Name 'diff 有差异' -Exe $Kvx -Expect 1"
            assert expected_chunk.count(anchor) == 1
            key_cases = """    Invoke-Case -Name '只比键忽略不同值' -Exe $Kvx -Expect 0 `
        -CliArgs @('diff', '--keys-only', '--json', $devEnv, '-') `
        -StdIn @('DEBUG=kvx-private-a','DB_HOST=kvx-private-b','LOG_LEVEL=x','MOCK_SERVER=y') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $r.StdErr.Length -eq 0 -and $o.ok -eq $true -and $o.result.keys_only -eq $true -and
                $o.result.identical -eq $true -and $o.result.duplicates.Count -eq 0 -and
                $r.StdOut -notmatch 'kvx-private|localhost|127[.]0[.]0[.]1'
        }

    Invoke-Case -Name '只比键报告缺失和重复，不泄露原值' -Exe $Kvx -Expect 1 `
        -CliArgs @('-v', '--json', 'diff', '--keys-only', '-', $devEnv) `
        -StdIn @('DB_HOST=kvx-private-a','DB_HOST=kvx-private-b','NEW=kvx-private-c') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $d = $o.result
            $r.StdErr.Length -eq 0 -and $o.ok -eq $false -and $o.error.code -ceq 'not_identical' -and
                $d.keys_only -eq $true -and $d.identical -eq $false -and
                ($d.only_left -join ',') -ceq 'NEW' -and ($d.only_right -join ',') -ceq 'DEBUG,LOG_LEVEL,MOCK_SERVER' -and
                $d.duplicates.Count -eq 1 -and $d.duplicates[0].key -ceq 'DB_HOST' -and
                $d.duplicates[0].left_count -eq 2 -and $d.duplicates[0].right_count -eq 1 -and
                $r.StdOut -notmatch 'kvx-private|localhost|127[.]0[.]0[.]1|"different"|"value"'
        }

    $kvxRules = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($kvxRules, '{"required":["PORT"],"types":{"PORT":"integer"}}', [Text.UTF8Encoding]::new($false))
        Invoke-Case -Name '规则文件检查类型不显示原值' -Exe $Kvx -Expect 1 `
            -CliArgs @('check', '--rules', $kvxRules, '-', '--json') `
            -StdIn @('PORT=kvx-private-number') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.StdErr.Length -eq 0 -and $o.command -ceq 'check' -and $o.error.code -ceq 'check_failed' -and
                    $o.result.type_mismatches[0].key -ceq 'PORT' -and $o.result.type_mismatches[0].expected_type -ceq 'integer' -and
                    $r.StdOut -notmatch 'kvx-private'
            }
    } finally {
        Remove-Item -LiteralPath $kvxRules -Force
    }

    Invoke-Case -Name '模板检查通过且不显示值' -Exe $Kvx -Expect 0 `
        -CliArgs @('check', '--template', $devEnv, $devEnv, '--non-empty', '-q') `
        -Validate { param($r) $r.StdErr.Length -eq 0 -and $r.StdOut.TrimEnd() -ceq 'valid' }

    Invoke-Case -Name '模板检查缺失重复空值多余及类型' -Exe $Kvx -Expect 1 `
        -CliArgs @('check', '--template', $devEnv, '-', '--json', '-v', '--type', 'DEBUG:boolean', '--non-empty', '--reject-extra') `
        -StdIn @('DEBUG=kvx-private-a','DB_HOST=kvx-private-b','DB_HOST=','OTHER=kvx-private-c') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $d = $o.result
            $r.StdErr.Length -eq 0 -and $o.command -ceq 'check' -and $o.ok -eq $false -and
                $o.error.code -ceq 'check_failed' -and $d.valid -eq $false -and
                ($d.missing -join ',') -ceq 'LOG_LEVEL,MOCK_SERVER' -and
                ($d.empty -join ',') -ceq 'DB_HOST' -and ($d.extra -join ',') -ceq 'OTHER' -and
                $d.duplicates[0].key -ceq 'DB_HOST' -and $d.duplicates[0].actual_count -eq 2 -and
                $d.type_mismatches[0].key -ceq 'DEBUG' -and $d.type_mismatches[0].expected_type -ceq 'boolean' -and
                $r.StdOut -notmatch 'kvx-private|localhost|127[.]0[.]0[.]1|"value"'
        }

    Invoke-Case -Name '只比键拒绝显示完整值' -Exe $Kvx -Expect 2 `
        -CliArgs @('diff', '--keys-only', '--reveal', '--json', $devEnv, $prodEnv) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $r.StdErr.Length -eq 0 -and $null -eq $o.result -and $o.error.code -ceq 'usage' -and
                $r.StdOut -notmatch 'localhost|prod-secret|db[.]prod'
        }

"""
            expected_chunk = expected_chunk.replace(anchor, key_cases + anchor, 1)
        if name == "linex":
            anchor = "    Invoke-Case -Name '单文件行统计' -Exe $Linex"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    $linexList = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllBytes($linexList, [Text.Encoding]::UTF8.GetBytes("$linexMain`0$linexMain`0"))
        Invoke-Case -Name 'NUL 路径清单去重' -Exe $Linex -Expect 0 `
            -CliArgs @('--files0-from', $linexList, '--json') `
            -RequiresPath $linexMain `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.result.files -eq 1 -and $o.result.lines -eq 1
            }
    }
    finally { Remove-Item -LiteralPath $linexList -Force }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "logx":
            anchor = "    Invoke-Case -Name 'JSONL 标准字段与级别过滤' -Exe $Logx -Expect 0"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    Invoke-Case -Name '跟随总时限显式为空' -Exe $Logx -Expect 3 `
        -CliArgs @('-f','--timeout=','--idle-timeout','500ms','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'invalid_input' -and $o.error.message.Contains('--timeout')
        }
    Invoke-Case -Name '非跟随误用空闲时限' -Exe $Logx -Expect 2 `
        -CliArgs @('--idle-timeout=','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }
    Invoke-Case -Name 'JSONL 服务与状态组合排名' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--group-with','status','--top','1','--json','-') `
        -StdIn @('{"service":"api","status":503,"msg":"重试"}','{"service":"api","status":503,"msg":"重试"}',
                 '{"service":"api","status":200,"msg":"完成"}','{"service":"web","status":503,"msg":"重试"}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $p = $o.result.stats.by_pair
            $g = $p.groups[0]
            $o.ok -and $o.result.matched -eq 4 -and $p.fields[0] -ceq 'service' -and $p.fields[1] -ceq 'status' -and
                $p.top -eq 1 -and $p.distinct -eq 3 -and $p.omitted -eq 2 -and $p.groups.Count -eq 1 -and $g.count -eq 2 -and
                $g.values[0].type -ceq 'string' -and $g.values[0].value -ceq 'api' -and
                $g.values[1].type -ceq 'number' -and $g.values[1].value -is [string] -and $g.values[1].value -ceq '503'
        }
    Invoke-Case -Name 'JSONL 双字段不与时间桶混用' -Exe $Logx -Expect 2 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--group-with','status','--bucket','5m','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }
    Invoke-Case -Name 'JSONL 按服务统计 503 占比' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--ratio-field','status=503','--json','-') `
        -StdIn @('{"service":"api","status":503,"msg":"重试"}','{"service":"api","status":503,"msg":"重试"}',
                 '{"service":"api","status":200,"msg":"完成"}','{"service":"web","status":503,"msg":"重试"}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.stats.by_field
            $a, $w = $f.groups
            $o.ok -and $o.result.matched -eq 4 -and $f.ratio_key -ceq 'status' -and $f.groups.Count -eq 2 -and
                $a.value -ceq 'api' -and $a.count -eq 3 -and $a.ratio_count -eq 2 -and $a.ratio_pct -eq 66.67 -and
                $w.value -ceq 'web' -and $w.count -eq 1 -and $w.ratio_count -eq 1 -and $w.ratio_pct -eq 100
        }
    Invoke-Case -Name 'JSONL 占比不与双字段混用' -Exe $Logx -Expect 2 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--ratio-field','status=503','--group-with','status','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "    Invoke-Case -Name '--version 输出' -Exe $Logx -Expect 0"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    Invoke-Case -Name 'JSONL 原始级别分组' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','level','--top','5','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.stats.by_field
            $o.ok -and $o.result.matched -eq 1 -and $o.result.stats.by_level.warn -eq 1 -and
                $f.field -ceq 'level' -and $f.top -eq 5 -and $f.distinct -eq 1 -and $f.omitted -eq 0 -and
                $f.groups[0].type -ceq 'string' -and $f.groups[0].value -ceq 'WARN' -and $f.groups[0].count -eq 1
        }

    Invoke-Case -Name 'JSONL 缺失字段与重复来源' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--json',(Join-Path $structured 'app.jsonl'),(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.stats.by_field
            $o.ok -and $o.result.matched -eq 2 -and $f.distinct -eq 1 -and $null -eq $f.top -and
                $f.groups[0].type -ceq 'missing' -and $null -eq $f.groups[0].value -and $f.groups[0].count -eq 2
        }

    Invoke-Case -Name 'JSONL 比较两窗并识别新增组' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--compare-window','2026-11-19/2026-11-20','--compare-window','2026-11-20/2026-11-21','--group-by','level','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $c = $o.result.stats.comparison
            $o.ok -and $o.result.matched -eq 1 -and $c.baseline.seconds -eq 86400 -and $c.current.seconds -eq 86400 -and
                $c.totals.baseline_count -eq 0 -and $c.totals.current_count -eq 1 -and $c.totals.count_delta -eq 1 -and
                $null -eq $c.totals.rate_change_pct -and $null -eq $c.totals.count_change_pct -and
                $c.by_field.added -eq 1 -and $c.by_field.removed -eq 0 -and
                $c.by_field.groups[0].value -ceq 'WARN' -and $c.by_field.groups[0].status -ceq 'added'
        }

    Invoke-Case -Name '比较窗口重叠' -Exe $Logx -Expect 3 `
        -CliArgs @('--stats','--compare-window','2026-11-19/2026-11-21','--compare-window','2026-11-20/2026-11-22','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'invalid_input'
        }

    Invoke-Case -Name 'JSONL 时间桶与桶内排名' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--stats','--bucket','5m','--group-by','level','--top','1','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $t = $o.result.stats.by_time
            $o.ok -and $t.seconds -eq 300 -and $t.untimed -eq 0 -and @($t.buckets).Count -eq 1 -and
                $r.StdOut.Contains('"2026-11-20T00:00:00Z"') -and $t.buckets[0].count -eq 1 -and
                $t.buckets[0].by_field.groups[0].value -ceq 'WARN'
        }

    Invoke-Case -Name 'JSONL 分组上限非法' -Exe $Logx -Expect 3 `
        -CliArgs @('--input-format','jsonl','--stats','--group-by','service','--top','0','--json',$logxApp) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $null -eq $o.result -and $o.error.code -ceq 'invalid_input'
        }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "ownx":
            # 保留原用例，逐字核对本版新增断言和场景。
            old_help = " -match 'ownx 0\\.12\\.1' }"
            assert expected_chunk.count(old_help) == 1
            expected_chunk = expected_chunk.replace(old_help, ".TrimEnd() -ceq 'ownx 0.12.1' -and $r.StdErr.Length -eq 0 }")
            anchor = "\n    Invoke-Case -Name '-V 输出版本' -Exe $Ownx -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""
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
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "\n        Invoke-Case -Name '无人听退出 1' -Exe $Ownx -Expect 1 `\n            -CliArgs @(\"$idlePort\") `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""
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
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
            anchor = "            Invoke-Case -Name '本机监听退出 0' -Exe $Ownx -Expect 0 `\n"
            assert expected_chunk.count(anchor) == 1
            extra = r"""            Invoke-Case -Name '帮助示例诊断确认自建监听者' -Exe $Ownx -Expect 0 `
                -CliArgs @('--diagnostics', '--json', 'port', "$ownxPort") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $d = $o.diagnostics
                    $r.StdErr.Length -eq 0 -and $o.ok -eq $true -and $o.version -ceq '0.12.1' -and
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
                    $r.StdErr.Length -eq 0 -and $o.ok -and $e.matches -eq $o.result.listener_count -and
                        $e.confirmed_pids -contains $PID -and $e.unresolved -eq 0 -and
                        $e.source -ceq $(if ($IsWindows) { 'ip_helper' } else { 'proc_net_fd' }) -and
                        $e.explanation.Length -gt 0 -and $e.limitation.Length -gt 0
                }
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "pidofx":
            # 旧 --parent 仍须省略状态字段，只有显式诊断才展示状态。
            parent = "$null -ne $o.result.processes[0].ppid"
            anchor = "\n    Invoke-Case -Name '--json --paths envelope'"
            assert expected_chunk.count(parent) == expected_chunk.count(anchor) == 1
            expected_chunk = expected_chunk.replace(
                parent, parent + " -and\n                $o.result.processes[0].PSObject.Properties.Name -notcontains 'ppid_status'")
            extra = r"""
    Invoke-Case -Name '--parent --diagnostics 标明读取状态' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--parent', '--diagnostics', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -ceq '0.7.1' -and $o.result.match_count -ge 1 -and
                @($o.result.processes | Where-Object { $_.ppid_status -ceq 'available' }).Count -ge 1 -and
                @($o.result.processes | Where-Object {
                    ($_.ppid -isnot [long] -and $_.ppid -isnot [int]) -or
                    $_.ppid_status -cnotin 'available', 'unavailable' -or
                    ($_.ppid_status -ceq 'unavailable' -and $_.ppid -ne 0)
                }).Count -eq 0
        }

    Invoke-Case -Name '--diagnostics 缺少 --parent 退出 2' -Exe $Pidofx -Expect 2 `
        -CliArgs @('--json', '--diagnostics', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "proctree":
            anchor = "    Invoke-Case -Name '无参数退出 0'"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    Invoke-Case -Name '精简 JSONL 只附内存与字段状态' -Exe $Proctree -Expect 0 `
        -CliArgs @('--name', 'proctree', '--json', '--minimal', '--show', 'memory', '--diagnostics', '--watch', '--once') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $line = $r.StdOut.Trim()
            $o = $line | ConvertFrom-Json
            $n = $o.result.roots[0]
            $line -notmatch '\n' -and $r.StdErr.Length -eq 0 -and $o.ok -and $o.result.query.minimal -and
                'dot' -notin $o.result.PSObject.Properties.Name -and 'cmdline' -notin $n.PSObject.Properties.Name -and
                'memory' -in $n.PSObject.Properties.Name -and $n.field_status.user -ceq 'not_requested' -and
                $n.field_status.cmdline -ceq $(if ($IsWindows) { 'not_applicable' } else { 'not_requested' })
        }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "recentx":
            # 固定第十条示例，现有夹具明确有三条以上命中。新增两个用例逐字校验。
            example = "-match 'recentx --group-by directory samples/fixtures/tree'"
            count = "@($o.result.files).Count -le 3"
            anchor = "\n    Invoke-Case -Name '--max-depth 1"
            assert all(expected_chunk.count(s) == 1 for s in (example, count, anchor))
            expected_chunk = expected_chunk.replace(
                example, example + " -and $r.StdOut.Contains('recentx --zero --top 3 samples/fixtures/tree')")
            expected_chunk = expected_chunk.replace(count, "@($o.result.files).Count -eq 3")
            extra = r"""
    Invoke-Case -Name '--zero 保留前三项完整路径及末尾 NUL' -Exe $Recentx -Expect 0 `
        -CliArgs @('--zero', '--top', '3', $Tree) -UseArgumentList `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $json = & $Recentx --json --top 3 $Tree | ConvertFrom-Json
            $paths = @($json.result.files.path)
            $LASTEXITCODE -eq 0 -and $json.ok -and $paths.Count -eq 3 -and
                $r.StdErr -ceq '' -and $r.StdOut.Equals(($paths -join "`0") + "`0", [StringComparison]::Ordinal)
        }

    Invoke-Case -Name '-0 与分组冲突退出 2' -Exe $Recentx -Expect 2 `
        -CliArgs @('-0', '--group', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr -match '--zero' }

    Invoke-Case -Name '按日期范围筛选且保留排他边界' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--since', '2026-12-01', '--until', '2026-12-12', '--type', 'file', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -and $r.StdOut -match '"since":\s*"2026-12-01T00:00:00' -and $r.StdOut -match '"until":\s*"2026-12-13T00:00:00'
        }

    Invoke-Case -Name '拒绝反向时间段' -Exe $Recentx -Expect 3 `
        -CliArgs @('--since', '12:00', '--until', '09:00', '--json', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).error.code -ceq 'invalid_time_range' }
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "runx":
            anchor = "        Invoke-Case -Name 'show 目录不存在' -Exe $Runx -Expect 4 `"
            mkdir = "        New-Item -ItemType Directory -Path $runxBad | Out-Null\n"
            assert expected_chunk.count(anchor) == expected_chunk.count(mkdir) == 1
            old = "$file.record_version -eq 1"
            assert expected_chunk.count(old) == 1
            expected_chunk = expected_chunk.replace(old, "$file.record_version -eq 2 -and $file.stdout_sha256 -cmatch '^[a-f0-9]{64}$' -and $file.stderr_sha256 -cmatch '^[a-f0-9]{64}$'").replace(mkdir, "")
            capture = "@('--json', '--out', $runxRecord"
            result = "-not $fileHasEnv -and $file.result.exit_code"
            assert expected_chunk.count(capture) == expected_chunk.count(result) == 1
            expected_chunk = expected_chunk.replace(capture, "@('--json', '--context', '--out', $runxRecord")
            expected_chunk = expected_chunk.replace(result,
                "-not $fileHasEnv -and $file.result.context.platform -eq $o.result.context.platform -and\n"
                "                    $o.result.context.path_source -in @('process_image','unavailable') -and $file.result.exit_code")
            extra = r"""        Invoke-Case -Name 'compare 同一记录' -Exe $Runx -Expect 0 `
            -CliArgs @('compare', $runxRecord, $runxRecord, '--text-diff', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.command -eq 'compare' -and $o.result.equal -and $o.result.context.platform_changed -eq $false -and
                    $o.result.stdout.text_diff.status -eq 'equal' -and $o.result.before.record_version -eq 2 -and
                    $null -eq $o.result.stdout.PSObject.Properties['byte_diff']
            }

        $runxDelta = Join-Path $runxRecord 'delta.json'
        $runxLookup = Join-Path $runxRecord 'lookup.json'
        [System.IO.File]::WriteAllText($runxDelta, '{"tool":"driftx","version":"0.11.0","command":"diff","ok":false,"error":{"code":"not_identical","message":"secret"},"result":{"left":"secret","right":"secret","identical":false,"scope":["path"],"os_changed":false,"arch_changed":false,"path":{"equal":false,"reordered":false,"added":["secret"],"removed":[]},"tools":[],"env":[]}}')
        [System.IO.File]::WriteAllText($runxLookup, '{"tool":"whichx","version":"0.7.0","command":"resolve","ok":true,"error":null,"result":{"command":"dotnet","selected":"/secret/dotnet","candidates":[{"path":"/secret/dotnet","directory":"/secret","path_index":2}]}}')
        Invoke-Case -Name 'compare 离线报告只显示诊断摘要' -Exe $Runx -Expect 0 `
            -CliArgs @('compare', $runxRecord, $runxRecord, '--byte-diff', '--drift-report', $runxDelta, '--which-before', $runxLookup, '--which-after', $runxLookup, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $d = $o.result.diagnostics
                $o.ok -and $o.result.equal -and $d.drift.path_added -eq 1 -and $null -eq $d.drift.env_changes -and
                    $d.resolution.before.path_index -eq 2 -and $d.resolution.selected_changed -eq $false -and
                    $null -eq $o.result.stdout.byte_diff.first_changed_offset -and $null -eq $o.result.stderr.byte_diff.first_changed_offset -and
                    -not $r.StdOut.Contains('secret') -and -not $r.StdErr.Contains('secret')
            }

        Invoke-Case -Name 'compare 拒绝将查找结果当成差异报告' -Exe $Runx -Expect 3 `
            -CliArgs @('compare', $runxRecord, $runxRecord, '--drift-report', $runxLookup, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $null -eq $o.result -and $o.error.code -eq 'invalid_report' -and -not $r.StdOut.Contains('secret')
            }

        Invoke-Case -Name '保存第二份记录' -Exe $Runx -Expect 0 `
            -CliArgs @('--out', $runxBad, '--', 'dotnet', '--list-sdks')

        Invoke-Case -Name 'compare 有差异' -Exe $Runx -Expect 1 `
            -CliArgs @('compare', $runxRecord, $runxBad, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'different' -and $o.result.argv_changed -and
                    $o.result.stdout.content_changed -and $o.result.equal -eq $false
            }

        Invoke-Case -Name 'compare 首差偏移与原始字节一致' -Exe $Runx -Expect 1 `
            -CliArgs @('compare', $runxRecord, $runxBad, '--byte-diff', '--text-diff', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $left = [IO.File]::ReadAllBytes((Join-Path $runxRecord 'stdout'))
                $right = [IO.File]::ReadAllBytes((Join-Path $runxBad 'stdout'))
                $i = 0
                while ($i -lt $left.Length -and $i -lt $right.Length -and $left[$i] -eq $right[$i]) { $i++ }
                $o.error.code -eq 'different' -and $o.result.stdout.content_changed -and
                    $i -eq $o.result.stdout.byte_diff.first_changed_offset -and
                    $null -eq $o.result.stderr.byte_diff.first_changed_offset -and
                    -not $r.StdOut.Contains('sha256') -and [string]::IsNullOrEmpty($r.StdErr)
            }

        $captured = Join-Path $runxRecord 'stdout'
        $bytes = [System.IO.File]::ReadAllBytes($captured)
        if ($bytes.Length -gt 0) {
            $bytes[0] = $bytes[0] -bxor 1
            [System.IO.File]::WriteAllBytes($captured, $bytes)
        }
        Invoke-Case -Name 'show 同长度篡改' -Exe $Runx -Expect 3 `
            -CliArgs @('show', $runxRecord, '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'invalid_record' -and $null -eq $o.result
            }

        Invoke-Case -Name 'compare 定位前拒绝损坏记录' -Exe $Runx -Expect 3 `
            -CliArgs @('compare', $runxBad, $runxRecord, '--byte-diff', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'invalid_record' -and $null -eq $o.result
            }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "sizex":
            anchor = "    Invoke-Case -Name '--jobs 2 对本仓小树' -Exe $Sizex -Expect 0"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    Invoke-Case -Name '清单排序保留重复项并汇总为一份 JSON' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--sort', '-') -StdIn @($SizexPlainFile, $Tree, $SizexPlainFile) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $paths = $o.result.paths
            $o.ok -eq $true -and $paths.Count -eq 3 -and
                $paths[0].path -eq $Tree -and $paths[0].bytes -gt $paths[1].bytes -and
                $paths[1].path -eq $SizexPlainFile -and $paths[2].path -eq $SizexPlainFile -and
                $paths[1].bytes -eq $paths[2].bytes
        }

    Invoke-Case -Name '清单末项不存在时整批失败' -Exe $Sizex -Expect 4 `
        -CliArgs @('--json', '-') -StdIn @($Tree, (Join-Path $Fixtures 'no-such-dir')) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'not_found'
        }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "timex":
            anchor = "    Invoke-Case -Name '单次 -- echo' -Exe $Timex -Expect 0"
            assert expected_chunk.count(anchor) == 1
            extra = r"""    Invoke-Case -Name '丢弃子进程输出后只显示 JSON' -Exe $Timex -Expect 0 `
        -CliArgs (@('--json', '--discard-child-output') + $timexEcho) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $r.StdErr.Length -eq 0 -and $o.ok -eq $true -and $o.result.timings[0].exit_code -eq 0
        }

    Invoke-Case -Name '拒绝同时丢弃和保存子进程输出' -Exe $Timex -Expect 2 `
        -CliArgs (@('--json', '--discard-child-output', '--child-output-dir', '.') + $timexEcho) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $r.StdErr.Length -eq 0 -and $null -eq $o.result -and $o.error.code -ceq 'usage_error'
        }

"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "urlx":
            # 独立生成脚本并拒绝与 URL 混用，保留原有业务用例逐字检查。
            example = "--set q=xutils' }"
            anchor = "\n    Invoke-Case -Name '分解 HTTPS 分量'"
            assert expected_chunk.count(example) == expected_chunk.count(anchor) == 1
            expected_chunk = expected_chunk.replace(
                example, "--set q=xutils' -and $r.StdOut.Contains('urlx --completion bash') }")
            extra = r"""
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
"""
            expected_chunk = expected_chunk.replace(anchor, extra + anchor)
        if name == "watchfile":
            # 唯一允许的夹具修正：精确替换这一条写入，其他字节仍逐字严格比较。
            assert chunk.count(WATCHFILE_OLD_WRITE) == 1
            expected_chunk = expected_chunk.replace(WATCHFILE_OLD_WRITE, WATCHFILE_NEW_WRITE, 1)
        assert read(REPO / f"scripts/smoke/cases/{name}.ps1") == expected_chunk + FOOTER, name
        expected_hashes[name] = hashlib.sha256(expected_chunk.encode("utf-8")).hexdigest()
        hashes[name] = hashlib.sha256(chunk.encode("utf-8")).hexdigest()
    begin = original.index("function Resolve-ExplicitBinary")
    end = original.index("# ---------------------------------------------------------------- 前置准备")
    assert read(REPO / "scripts/smoke/runtime.ps1") == original[begin:end] + "# 上述函数由入口 dot-source 后直接使用，不另建模块作用域。\n"
    begin = original.index("# ---- 夹具路径 ----")
    end = original.index('Write-Note "仓库根：')
    assert read(REPO / "scripts/smoke/fixtures.ps1") == original[begin:end] + "# 以上绑定在入口作用域供各工具用例共享。\n"
    # 连报告中每用例字段的次序/转换也逐字保留；工具路径登记由行为差分覆盖。
    begin = original.index("        summary      = [ordered]@{")
    report = read(REPO / "scripts/smoke/report.ps1")
    # 仅显式 -ReportPath 走新建分支。默认写法、字段和退出码仍对照冻结原件。
    start = report.index("    if ($newReport) {")
    stop = report.index('    Write-Note "结果已写入', start)
    write = report[start:stop].split("    } else {\n", 1)[1].removesuffix("    }\n")
    default = report[:start] + write.removeprefix("    ") + report[stop:]
    assert original[begin:] == default[default.index("        summary      = [ordered]@{"):]
    (run / "structure.json").write_text(json.dumps(dict(
        baseline=BASELINE, originalSha256=hashlib.sha256(original.encode()).hexdigest(),
        caseOrder=list(chunks), caseSha256=hashes, expectedCaseSha256=expected_hashes, runtime="逐字相同（统一换行）",
        fixtures="逐字相同（统一换行）", caseFooter=FOOTER, allowedVersionUpdates=VERSION_UPDATES,
        allowedFixtureChange=dict(tool="watchfile", old=WATCHFILE_OLD_WRITE, new=WATCHFILE_NEW_WRITE,
            expectedCaseSha256=expected_hashes["watchfile"])), ensure_ascii=False, indent=2), encoding="utf-8")
    return chunks


def run_command(command, cwd, env, prefix, timeout=120):
    result = subprocess.run([str(x) for x in command], cwd=cwd, env=env,
                            capture_output=True, timeout=timeout)
    prefix.with_suffix(".stdout").write_bytes(result.stdout)
    prefix.with_suffix(".stderr").write_bytes(result.stderr)
    prefix.with_suffix(".command.json").write_text(json.dumps(dict(
        command=[str(x) for x in command], cwd=str(cwd), exitCode=result.returncode),
        ensure_ascii=False, indent=2), encoding="utf-8")
    return result


def build_stub(run, env):
    """本任务合成原生产物，避免依赖真实工具或安装；同时作为伪工具链。"""
    source = run / "stub-source"
    source.mkdir()
    (source / "SmokeStub.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
        '<TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
        '</PropertyGroup></Project>', encoding="utf-8")
    (source / "Program.cs").write_text(r'''
using System.Text;
Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);
var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath).ToLowerInvariant();
if (new[] { "dotnet", "go", "cmake", "ninja", "vcpkg" }.Contains(name)) {
    File.AppendAllText(Environment.GetEnvironmentVariable("SMOKE_BUILD_LOG"), name + " " + string.Join("|", args) + "\n");
    return int.Parse(Environment.GetEnvironmentVariable("SMOKE_BUILD_EXIT") ?? "0");
}
switch (args.FirstOrDefault()) {
    case "isolated-stdin":
        if (Environment.GetEnvironmentVariable("SMOKE_SHOULD_NOT_INHERIT") != null) return 9;
        goto case "stdin";
    case "stdin": Console.Write(Console.In.ReadToEnd()); Console.Error.Write("诊断中文"); return 0;
    case "sleep":
        if (Environment.GetEnvironmentVariable("SMOKE_SHOULD_NOT_INHERIT") != null) return 9;
        Thread.Sleep(30000); return 0;
    case "arguments": Console.Write(string.Join("|", args.Skip(1))); return 0;
    case "exit": return int.Parse(args[1]);
    default: Console.WriteLine("输出中文"); Console.Error.Write("诊断中文"); return 0;
}
''', encoding="utf-8")
    output = run / "stub-bin"
    result = run_command([shutil.which("dotnet"), "build", source / "SmokeStub.csproj",
                          "-c", "Release", "-o", output, "--nologo"], REPO, env, run / "build-stub")
    assert result.returncode == 0, result.stderr.decode("utf-8", "replace")
    return output


def install_stub(stub, destination, name):
    destination.mkdir(parents=True, exist_ok=True)
    for p in stub.iterdir():
        if p.is_file():
            shutil.copy2(p, destination / p.name)
    target = destination / (name + (".exe" if os.name == "nt" else ""))
    shutil.copy2(stub / ("SmokeStub.exe" if os.name == "nt" else "SmokeStub"), target)
    return target


def synthetic_case(name):
    # 路径绑定/每工具分派通过原准备流程；有效断言的保全由 verify_structure 另行证明。
    return f'''# ---------------------------------------------------------------- {name} 用例
if ($need{name}) {{
    Write-Section '{name}'
    $bound = Get-Variable -Name '{name}' -ValueOnly
    if (-not $bound) {{ $bound = Join-Path $RepoRoot 'missing-{name}' }}
    if ($env:SMOKE_CASE_EXIT -eq '{name}') {{ exit 1 }}
    $localMarker = '闭包-{name}'
    function Get-SmokeLocalValue {{ return $localMarker }}
    Invoke-Case -Name '{name} 路由与闭包' -Exe $bound -CliArgs @('pass') -Expect 0 -RequiresPath $bound `
        -Validate {{ param($r) (Get-SmokeLocalValue) -eq '闭包-{name}' -and $Tree -eq (Join-Path $Fixtures 'tree') -and $r.StdOut -eq '输出中文' -and $r.StdErr.Trim() -eq '诊断中文' }}
    if ($env:SMOKE_PROBE -and '{name}' -eq 'logx') {{
        Invoke-Case -Name 'stdin 双流' -Exe $bound -CliArgs @('stdin') -StdIn @('输入中文', 'second') -Expect 0 `
            -Validate {{ param($r) $r.StdOut -eq "输入中文`nsecond" -and $r.StdErr.Trim() -eq '诊断中文' }}
        Invoke-Case -Name '隔离环境 stdin 双流' -Exe $bound -CliArgs @('isolated-stdin') -StdIn @('输入中文', 'second') -Expect 0 -Environment @{{ DOTNET_ROOT = $env:SMOKE_STUB_DOTNET_ROOT; DOTNET_ROOT_X64 = $env:SMOKE_STUB_DOTNET_ROOT }} `
            -Validate {{ param($r) $r.StdOut.Replace("`r`n", "`n").TrimEnd("`n") -eq "输入中文`nsecond" -and $r.StdErr -eq '诊断中文' }}
        Invoke-Case -Name '空参数' -Exe $bound -CliArgs @('arguments', '', 'a b') -UseArgumentList -Expect 0 `
            -Validate {{ param($r) $r.StdOut -eq '|a b' }}
        Invoke-Case -Name '不存在前置条件' -Exe $bound -CliArgs @('pass') -Expect 0 -RequiresPath (Join-Path $RepoRoot 'missing')
        Invoke-Case -Name '退出码失败' -Exe $bound -CliArgs @('exit', '3') -Expect 0
        Invoke-Case -Name '断言异常' -Exe $bound -CliArgs @('pass') -Expect 0 -Validate {{ throw '合成异常' }}
        Invoke-Case -Name '断言不通过' -Exe $bound -CliArgs @('pass') -Expect 0 -Validate {{ return $false }}
    }}
    if ($env:SMOKE_TIMEOUT -and '{name}' -eq 'logx') {{
        Invoke-Case -Name '20秒隔离环境超时' -Exe $bound -CliArgs @('sleep') -Expect 124 -Environment @{{ DOTNET_ROOT = $env:SMOKE_STUB_DOTNET_ROOT; DOTNET_ROOT_X64 = $env:SMOKE_STUB_DOTNET_ROOT }}
    }}
}}

'''


def create_repo(path, original, chunks, stub, modern):
    scripts = path / "scripts"
    scripts.mkdir(parents=True)
    if modern:
        shutil.copy2(REPO / "scripts/smoke.ps1", scripts / "smoke.ps1")
        shutil.copytree(REPO / "scripts/smoke", scripts / "smoke")
        for name in chunks:
            (scripts / f"smoke/cases/{name}.ps1").write_text(synthetic_case(name) + FOOTER, encoding="utf-8")
    else:
        for name, chunk in chunks.items():
            original = original.replace(chunk, synthetic_case(name))
        (scripts / "smoke.ps1").write_text(original, encoding="utf-8")
    samples = path / "samples"
    samples.mkdir()
    (samples / "fixtures").mkdir()
    (samples / "fixtures/env-snapshot.json").write_text("{}", encoding="utf-8")
    (samples / "generate.ps1").write_text(
        'param([string]$OutputRoot)\nNew-Item -ItemType Directory -Force $OutputRoot | Out-Null\n'
        '[IO.File]::WriteAllText((Join-Path $OutputRoot "env-snapshot.json"), "{}")\n', encoding="utf-8")
    install_stub(stub, path / "only-logx", "logx")
    for name in chunks:
        install_stub(stub, path / "explicit", name)
    # 旧定位/报告顺序从冻结原件提取，避免用新登记作为自身的测试 oracle。
    for var, project, name in re.findall(r"\$(\w+) = Resolve-ToolPath -Project '(\w+)' -Executable '(\w+)'", original):
        install_stub(stub, path / f"xutils-dotnet/src/{project}/bin/Debug/net10.0", name)
        install_stub(stub, path / f"xutils-dotnet/src/{project}/bin/Release/net10.0", name)
    for name in chunks:
        if f"$need{name}".lower() not in original.lower():
            raise AssertionError(name)
    for name in re.findall(r"Resolve-GoToolPath -Name (\w+)", original):
        install_stub(stub, path / "xutils-go/dist", name)
    for name in re.findall(r"Resolve-CppToolPath -Name (\w+)", original):
        install_stub(stub, path / f"xutils-cpp/build/apps/{name}", name)
    (path / "away").mkdir()


def normalize(value, repo):
    if isinstance(value, dict):
        return {k: normalize(v, repo) for k, v in value.items() if k != "generated_at"}
    if isinstance(value, list):
        return [normalize(v, repo) for v in value]
    if isinstance(value, str):
        return value.replace(str(repo), "<repo>").replace(str(repo).replace("\\", "/"), "<repo>")
    return value


def verify_report(report, names):
    assert list(report) == ["generated_at", "tool", *names, "fixtures", "summary", "cases"]
    assert isinstance(report["tool"], str) and isinstance(report["fixtures"], str)
    assert isinstance(report["generated_at"], str)
    for name in names:
        assert report[name] is None or isinstance(report[name], str)
    assert list(report["summary"]) == ["total", "passed", "failed", "skipped"]
    assert all(type(v) is int for v in report["summary"].values())
    assert type(report["cases"]) is list
    for case in report["cases"]:
        assert list(case) == ["name", "command", "expected", "actual", "status", "summary", "note", "stdout", "stderr"]
        assert all(type(v) is str for v in case.values()), case


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True, type=Path, help="全新私有证据目录，不覆盖旧失败")
    parser.add_argument("--original", type=Path, help="冻结旧入口；默认从稳定 Git 基线读取")
    args = parser.parse_args()
    run = args.run.resolve()
    run.mkdir(parents=True, exist_ok=False)
    temp = run / "temp"
    temp.mkdir()
    env = dict(os.environ, TEMP=str(temp), TMP=str(temp), TMPDIR=str(temp),
               DOTNET_CLI_HOME=str(run / "dotnet-home"), DOTNET_NOLOGO="1",
               DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1", NUGET_PACKAGES=str(run / "nuget"))
    original = read(args.original) if args.original else subprocess.check_output(
        ["git", "show", BASELINE + ":scripts/smoke.ps1"], cwd=REPO).decode("utf-8").replace("\r\n", "\n")
    (run / "original-smoke.ps1").write_text(original, encoding="utf-8")
    chunks = verify_structure(original, run)
    report_names = re.findall(r"^        ([a-z]+)\s+= \$[A-Z]", original[original.index("# ---------------------------------------------------------------- 汇总"):], re.M)
    report_names = [n for n in report_names if n not in ("tool", "fixtures")]
    # 从真实 SDK 的运行时清单定位根目录，兼容 mise/shim 与非全局安装。
    # 仅显式提供合成 AppHost 的运行时位置，不把父环境带入隔离执行器。
    runtime_result = run_command([shutil.which("dotnet"), "--list-runtimes"], REPO, env, run / "dotnet-runtimes")
    assert runtime_result.returncode == 0
    runtime_paths = re.findall(r"^Microsoft\.NETCore\.App 10\.[^ ]+ \[(.+)\]$", runtime_result.stdout.decode("utf-8-sig").replace("\r", ""), re.M)
    assert runtime_paths, runtime_result.stdout.decode("utf-8", "replace")
    runtime_root = Path(runtime_paths[-1]).resolve().parents[1]
    assert (runtime_root / "shared/Microsoft.NETCore.App").is_dir(), runtime_root
    env["SMOKE_STUB_DOTNET_ROOT"] = str(runtime_root)
    env["SMOKE_SHOULD_NOT_INHERIT"] = "父环境隔离负例"
    stub = build_stub(run, env)
    # 完整新文件集都必须能被原生 PowerShell 解析。
    parse = "$bad=@(); Get-ChildItem -Recurse -Filter *.ps1 '" + str(REPO / "scripts/smoke") + "' | ForEach-Object { $e=$null; $t=$null; [Management.Automation.Language.Parser]::ParseFile($_.FullName,[ref]$t,[ref]$e)>$null; $bad += $e }; $bad; if($bad.Count){exit 1}"
    assert run_command([shutil.which("pwsh"), "-NoProfile", "-Command", parse], REPO, env, run / "parse").returncode == 0
    repos = [run / "old", run / "new"]
    for repo, modern in zip(repos, [False, True]):
        create_repo(repo, original, chunks, stub, modern)
    # TabExpansion2 实际消费候选；覆盖 all、logx、大小写前缀和未知前缀。
    # 日志名在大小写不敏感的磁盘上也要唯一，保留每条原命令和双流。
    completion_cases = (("", "all"), ("lo", "lower"), ("Lo", "mixed"), ("a", "a"), ("invalid", "invalid"))
    assert len({name.casefold() for _, name in completion_cases}) == len(completion_cases)
    for repo in repos:
        for prefix, name in completion_cases:
            completion = "$line='& ''" + str(repo / 'scripts/smoke.ps1').replace("'", "''") + "'' -Tool " + prefix + "'; $matches=@((TabExpansion2 -inputScript $line -cursorColumn $line.Length).CompletionMatches | ForEach-Object CompletionText); ConvertTo-Json -InputObject $matches -Compress"
            result = run_command([shutil.which("pwsh"), "-NoProfile", "-Command", completion],
                                 repo / "away", env, run / f"completion-{name}-{repo.name}")
            assert result.returncode == 0
            expected = {n for n in set(chunks) | {"all"} if n.lower().startswith(prefix.lower())}
            assert set(json.loads(result.stdout.decode("utf-8-sig"))) == expected, (repo.name, prefix, result.stdout)
    # 受控 PATH 只放自建工具链；不继承本机 Go/CMake，缺失时不会意外补建产品。
    toolchain = run / "toolchain"
    for name in ("dotnet", "go", "cmake", "ninja", "vcpkg"):
        install_stub(stub, toolchain, name)
    (toolchain / "scripts/buildsystems").mkdir(parents=True)
    (toolchain / "scripts/buildsystems/vcpkg.cmake").touch()
    clean_path = str(run / "empty-path")
    Path(clean_path).mkdir()
    scenarios = [
        ("selected", ["-Tool", "logx", "-BinariesRoot", "only-logx"], {}, 0),
        ("uppercase", ["-Tool", "LoGx", "-BinariesRoot", "only-logx"], {}, 0),
        ("all", ["-Tool", "all", "-BinariesRoot", "explicit"], {}, 0),
        ("default-all", ["-BinariesRoot", "explicit"], {}, 0),
        ("invalid", ["-Tool", "invalid"], {}, 1),
        ("missing-fixtures", ["-Tool", "logx", "-FixturesRoot", "missing"], {}, 2),
        ("generate", ["-Tool", "logx", "-Generate", "-FixturesRoot", "generated", "-BinariesRoot", "only-logx"], {}, 0),
        ("missing-explicit", ["-Tool", "logx", "-BinariesRoot", "empty"], {}, 1),
        ("build-conflict", ["-Tool", "logx", "-Build", "-BinariesRoot", "only-logx"], {}, 1),
        ("executor", ["-Tool", "logx", "-BinariesRoot", "only-logx"], {"SMOKE_PROBE": "1"}, 1),
        ("timeout", ["-Tool", "logx", "-BinariesRoot", "only-logx"], {"SMOKE_TIMEOUT": "1"}, 0),
        ("early-case-exit", ["-Tool", "logx", "-BinariesRoot", "only-logx"], {"SMOKE_CASE_EXIT": "logx"}, 1),
        ("real-retryx-helper-fail", ["-Tool", "retryx", "-BinariesRoot", "explicit"], {"PATH": str(toolchain), "SMOKE_BUILD_EXIT": "1"}, 1),
        ("real-portcheck-helper-fail", ["-Tool", "portcheck", "-BinariesRoot", "explicit"], {"PATH": str(toolchain), "SMOKE_BUILD_EXIT": "1"}, 1),
        ("real-dnsx-helper-fail", ["-Tool", "dnsx", "-BinariesRoot", "explicit"], {"PATH": str(toolchain), "SMOKE_BUILD_EXIT": "1"}, 1),
        ("development-debug", ["-Tool", "pathx"], {}, 0),
        ("development-release", ["-Tool", "pathx"], {}, 0),
        ("development-dotnet-missing", ["-Tool", "pathx"], {}, 2),
        ("development-go-skip", ["-Tool", "logx"], {}, 0),
        ("development-cpp-skip", ["-Tool", "pidofx"], {}, 0),
        ("build-dotnet", ["-Tool", "whichx", "-Build"], {"PATH": str(toolchain)}, 0),
        ("build-dotnet-fail", ["-Tool", "whichx", "-Build"], {"PATH": str(toolchain), "SMOKE_BUILD_EXIT": "1"}, 1),
        ("build-go", ["-Tool", "retryx", "-Build"], {"PATH": str(toolchain)}, 0),
        ("build-go-fail", ["-Tool", "retryx", "-Build"], {"PATH": str(toolchain), "SMOKE_BUILD_EXIT": "1"}, 1),
        ("build-cpp", ["-Tool", "ownx", "-Build"], {"PATH": str(toolchain)}, 0),
        ("build-cpp-configure-fail", ["-Tool", "ownx", "-Build"], {"PATH": str(toolchain), "SMOKE_BUILD_EXIT": "1"}, 0),
    ]
    assert not REPORT_SCENARIOS & NO_REPORT_SCENARIOS
    assert {item[0] for item in scenarios} == REPORT_SCENARIOS | NO_REPORT_SCENARIOS
    findings = []
    for scenario, flags, extra, expected in scenarios:
        reports = []
        for repo in repos:
            original_entry = None
            original_case = None
            if scenario.startswith("real-"):
                name = scenario.split("-")[1]
                if repo.name == "old":
                    original_entry = read(repo / "scripts/smoke.ps1")
                    (repo / "scripts/smoke.ps1").write_text(original_entry.replace(synthetic_case(name), chunks[name]), encoding="utf-8")
                else:
                    original_case = read(repo / f"scripts/smoke/cases/{name}.ps1")
                    (repo / f"scripts/smoke/cases/{name}.ps1").write_text(chunks[name] + FOOTER, encoding="utf-8")
            # 只有本测试创建的精确叶文件会移除；保留整个失败目录供诊断。
            if scenario.startswith("development-release"):
                (repo / ("xutils-dotnet/src/Pathx/bin/Debug/net10.0/pathx" + (".exe" if os.name == "nt" else ""))).unlink()
            if scenario == "development-dotnet-missing":
                (repo / ("xutils-dotnet/src/Pathx/bin/Release/net10.0/pathx" + (".exe" if os.name == "nt" else ""))).unlink()
            if scenario == "development-go-skip":
                (repo / ("xutils-go/dist/logx" + (".exe" if os.name == "nt" else ""))).unlink()
            if scenario == "development-cpp-skip":
                (repo / ("xutils-cpp/build/apps/pidofx/pidofx" + (".exe" if os.name == "nt" else ""))).unlink()
            report_path = repo / "scripts/smoke-report.json"
            report_path.unlink(missing_ok=True)
            current_env = dict(env, PATH=clean_path, VCPKG_ROOT=str(toolchain)) | extra
            current_env["SMOKE_BUILD_LOG"] = str(run / f"{scenario}-{repo.name}.build-log")
            absolute_flags = [str(repo / x) if x in ("only-logx", "explicit", "missing", "empty", "generated") else x for x in flags]
            result = run_command([shutil.which("pwsh"), "-NoProfile", "-File", repo / "scripts/smoke.ps1",
                                  *absolute_flags, "-Json"], repo / "away", current_env, run / f"{scenario}-{repo.name}")
            assert result.returncode == expected, (scenario, repo.name, result.returncode, result.stderr.decode("utf-8", "replace"))
            if original_entry is not None:
                (repo / "scripts/smoke.ps1").write_text(original_entry, encoding="utf-8")
            if original_case is not None:
                (repo / f"scripts/smoke/cases/{name}.ps1").write_text(original_case, encoding="utf-8")
            if scenario in REPORT_SCENARIOS:
                assert report_path.is_file(), (scenario, repo.name, "预期完成汇总但报告缺失，不能以两侧都无报告视为通过")
            else:
                assert scenario in NO_REPORT_SCENARIOS
                assert not report_path.exists(), (scenario, repo.name, "预期提前退出不能生成报告")
            report = None
            if report_path.exists():
                data = report_path.read_bytes()
                assert not data.startswith(b"\xef\xbb\xbf") and data.endswith(b"\n")
                report = json.loads(data)
                verify_report(report, report_names)
                shutil.copy2(report_path, run / f"{scenario}-{repo.name}.report.json")
                if scenario in ("all", "default-all"):
                    assert [c["name"].split()[0] for c in report["cases"]] == list(chunks)
                    assert report["summary"] == dict(total=30, passed=30, failed=0, skipped=0)
                if scenario == "executor":
                    assert [c["status"] for c in report["cases"]] == ["PASS"] * 4 + ["SKIP"] + ["FAIL"] * 3
                    assert "合成异常" in report["cases"][-2]["note"]
                if scenario == "timeout":
                    assert report["cases"][-1]["actual"] == "124"
                if scenario.endswith("skip"):
                    assert report["summary"] == dict(total=1, passed=0, failed=0, skipped=1)
                if scenario in ("selected", "uppercase"):
                    assert report["summary"] == dict(total=1, passed=1, failed=0, skipped=0)
                    assert all(report[n] is None for n in report_names if n != "logx")
            if scenario == "missing-explicit":
                assert "本次显式产物缺失" in result.stderr.decode("utf-8", "replace")
            reports.append(normalize(report, repo))
        assert reports[0] == reports[1], (scenario, reports)
        findings.append(dict(name=scenario, expectedExit=expected, oldNewEquivalent=True))
        (run / "results.json").write_text(json.dumps(findings, ensure_ascii=False, indent=2), encoding="utf-8")
        print(scenario + "：旧/新进程差分通过", flush=True)
    print(f"30 工具仅允许所列版本和 watchfile 夹具写入修正，其余字节与冻结入口一致；{len(findings)} 组旧/新进程差分通过。")


if __name__ == "__main__":
    main()
