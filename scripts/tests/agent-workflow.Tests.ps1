#requires -Version 7.0
<#!
.SYNOPSIS
在唯一临时 Git 仓库验证协调脚本。失败保留现场，成功也保留日志用于审阅。
#>
[CmdletBinding()]
param([string]$ScriptPath = (Join-Path $PSScriptRoot '../agent-workflow.ps1'))
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ScriptPath = [IO.Path]::GetFullPath($ScriptPath)
$script:Utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $script:Utf8
$OutputEncoding = $script:Utf8
$script:RunRoot = Join-Path ([IO.Path]::GetTempPath()) ('xutils-workflow-test-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($script:RunRoot) | Out-Null
$script:Repo = Join-Path $script:RunRoot '仓库 空格'
[IO.Directory]::CreateDirectory($script:Repo) | Out-Null
$script:Passed = [Collections.Generic.List[string]]::new()
$script:Counter = 0

function Start-Command { param([string]$Program, [string[]]$Arguments, [string]$At = $script:Repo)
    $start = [Diagnostics.ProcessStartInfo]::new($Program)
    $start.WorkingDirectory = $At; $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $script:Utf8; $start.StandardErrorEncoding = $script:Utf8
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    return @{ process = $process; stdout = $process.StandardOutput.ReadToEndAsync(); stderr = $process.StandardError.ReadToEndAsync() }
}
function Finish-Command { param($Running)
    try {
        if (-not $Running.process.WaitForExit(60000)) { $Running.process.Kill($true); throw '测试子进程超时。' }
        return @{ code = $Running.process.ExitCode; stdout = $Running.stdout.GetAwaiter().GetResult(); stderr = $Running.stderr.GetAwaiter().GetResult() }
    } finally { $Running.process.Dispose() }
}
function Run-Command { param([string]$Program, [string[]]$Arguments, [string]$At = $script:Repo)
    return Finish-Command (Start-Command $Program $Arguments $At)
}
function Git { param([string[]]$Arguments, [string]$At = $script:Repo)
    $result = Run-Command 'git' $Arguments $At
    if ($result.code -ne 0) { throw "测试 Git 失败（cwd=$At）：$($Arguments -join ' ')`n$($result.stderr)" }
    return $result.stdout.TrimEnd("`r", "`n")
}
function Write-Text { param([string]$Path, [string]$Text)
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    [IO.File]::WriteAllText($Path, $Text, $script:Utf8)
}
function Assert { param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw "断言失败：$Message" }
}
function Pass { param([string]$Name)
    $script:Passed.Add($Name); Write-Host "PASS $Name"
}
function Start-Workflow { param([string]$Operation, $Request, [string]$At = $script:Repo, [int]$Timeout = 5)
    $arguments = @('-NoProfile', '-File', $ScriptPath, '-Action', $Operation, '-RepoRoot', $At, '-LockTimeoutSeconds', "$Timeout")
    if ($null -ne $Request) {
        $script:Counter++
        $path = Join-Path $script:RunRoot "request-$($script:Counter).json"
        Write-Text $path ($Request | ConvertTo-Json -Depth 30)
        $arguments += @('-RequestPath', $path)
    }
    return Start-Command 'pwsh' $arguments
}
function Invoke-Workflow { param([string]$Operation, $Request = $null, [int]$Expected = 0, [string]$At = $script:Repo)
    $result = Finish-Command (Start-Workflow $Operation $Request $At)
    $script:Counter++
    Write-Text (Join-Path $script:RunRoot "result-$($script:Counter).txt") ("exit=$($result.code)`n$($result.stdout)`n$($result.stderr)")
    if ($result.code -ne $Expected) { throw "$Operation 期望 $Expected，实际 $($result.code)：$($result.stderr)" }
    if ($Expected -eq 0) { return $result.stdout | ConvertFrom-Json -AsHashtable }
    return $result
}
function Identity { param($Task)
    return @{ taskId = $Task.taskId; owner = $Task.owner; token = $Task.token }
}
function Bound-Receipt { param([string]$Name, $Data)
    $path = Join-Path $script:RunRoot ($Name + '.json')
    Write-Text $path ($Data | ConvertTo-Json -Depth 30)
    return @{ path = $path; sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
}
function Claim-Request { param([string]$Name, [string]$Owner = 'worker', [string]$Batch = 'batch1')
    return @{ batchId = $Batch; taskId = "$Batch-$Name-$Owner"; tool = $Name; owner = $Owner; kind = 'product'; targetVersion = '0.1.0'; branch = "feat/$Name-v0.1"; worktree = (Join-Path $script:RunRoot "$Name 工作树"); coordinatorWorktree = $script:Coord; taskRecord = (Join-Path $script:Coord "docs/workflow/batches/$Batch.md"); requiredChecks = @(@{ id = 'fixture'; platform = 'fixture-host' }) }
}
function Ready-Request { param($Task, [string]$Base)
    $head = Git @('rev-parse', 'HEAD') $Task.worktree
    $diff = Run-Command 'git' @('diff', '--check', $Base, $head) $Task.worktree
    Assert ($diff.code -eq 0) '模拟工具 diff 检查通过'
    if ($Task.kind -ceq 'coordination') {
        Assert (([IO.File]::ReadAllText((Join-Path $Task.worktree 'docs/workflow/baseline.md'))).Contains('完成')) '协调交付记录已写入'
    } else { Assert (([IO.File]::ReadAllText((Join-Path $Task.worktree "$($Task.tool).txt"))).Contains('完成')) '模拟工具功能已写入' }
    $evidence = Join-Path $script:RunRoot ("evidence-$($Task.taskId)-$head.txt")
    Write-Text $evidence ("SHA=$head`nplatform=fixture-host`n检查模拟工具文件包含完成标记；git diff --check $Base $head`nexit=0`n$($diff.stdout)")
    $request = Identity $Task
    $request.stage = 'ready'; $request.baseMaster = $Base; $request.acceptedSha = $head
    $request.review = @{ sha = $head; reviewer = 'reviewer'; mode = 'independent'; summary = '测试代理已检查模拟工具文件与差异，无未解决问题。' }
    $request.checks = @(@{ id = 'fixture'; sha = $head; platform = 'fixture-host'; command = "检查模拟工具内容；git diff --check $Base $head"; exitCode = 0; status = 'passed'; evidencePath = $evidence })
    return $request
}

try {
    $null = Git @('init', '-b', 'master')
    $null = Git @('config', 'user.name', '工作流测试')
    $null = Git @('config', 'user.email', 'workflow-test@example.invalid')
    $null = Git @('config', 'commit.gpgSign', 'false')
    $null = Git @('config', 'tag.gpgSign', 'false')
    foreach ($name in @('alpha', 'beta', 'gamma')) {
        Write-Text (Join-Path $script:Repo "docs/tools/$name.md") "# $name`n`n> 版本目标：0.1.0`n"
        Write-Text (Join-Path $script:Repo "xutils-go/internal/$name/core/report.go") "package core`nconst (`n Version = `"0.1.0`"`n)`n"
        Write-Text (Join-Path $script:Repo "$name.txt") "初始`n"
    }
    foreach ($batch in @('batch1', 'batch2')) { Write-Text (Join-Path $script:Repo "docs/workflow/batches/$batch.md") "# 模拟批次`n用户授权仅修改本临时仓库。`n" }
    $null = Git @('add', '.')
    $null = Git @('commit', '-m', 'test: 初始化模拟工具')
    $initial = Git @('rev-parse', 'HEAD')
    $script:Coord = Join-Path $script:RunRoot '协调 工作树'
    $null = Git @('worktree', 'add', '-b', 'codex/xutils-workflow-batch1', $script:Coord)
    foreach ($name in @('alpha', 'beta', 'gamma')) { $null = Git @('worktree', 'add', '-b', "feat/$name-v0.1", (Join-Path $script:RunRoot "$name 工作树")) }
    $common = Git @('rev-parse', '--path-format=absolute', '--git-common-dir')
    $runtime = Join-Path $common 'xutils-workflow'
    $statePath = Join-Path $runtime 'state.json'
    $inspect = Invoke-Workflow 'Inspect'
    Assert ($inspect.commit -ceq $initial -and $inspect.tools.Count -eq 3) 'Inspect 读取指定提交和工具'
    Assert (-not (Test-Path -LiteralPath $runtime)) 'Inspect 不创建运行态'
    $secondInspect = Invoke-Workflow -Operation 'Inspect' -At (Join-Path $script:RunRoot 'alpha 工作树')
    Assert ($secondInspect.commonDir -ceq $inspect.commonDir) '两个工作树共享 common dir'
    Pass 'Inspect 只读；中文空格路径；共同 Git 目录'

    $a1 = Claim-Request 'alpha' 'worker-a'
    $a2 = Claim-Request 'alpha' 'worker-b'
    $running1 = Start-Workflow 'Claim' $a1
    $running2 = Start-Workflow 'Claim' $a2
    $race1 = Finish-Command $running1; $race2 = Finish-Command $running2
    Assert (@($race1.code, $race2.code | Where-Object { $_ -eq 0 }).Count -eq 1) '同工具只有一次认领成功'
    Assert (@($race1.code, $race2.code | Where-Object { $_ -ne 0 }).Count -eq 1) '同工具并发另一认领失败'
    $alpha = (($(if ($race1.code -eq 0) { $race1.stdout } else { $race2.stdout })) | ConvertFrom-Json -AsHashtable).task
    $beta = (Invoke-Workflow 'Claim' (Claim-Request 'beta' 'worker-beta')).task
    $gammaProbe = (Invoke-Workflow 'Claim' (Claim-Request 'gamma' 'worker-gamma')).task
    $abandonProbe = Identity $gammaProbe; $abandonProbe.abandon = $true; $abandonProbe.reason = '仅验证同批第三个任务可以认领；工作树保留，稍后由完整负责人认领。'
    $null = Invoke-Workflow 'Release' $abandonProbe
    Pass '并发同工具互斥；同批第三个工具可认领；显式释放保留现场'

    $runtimeView = Invoke-Workflow 'Inspect'
    Assert ($runtimeView.runtimeTasks.Count -eq 3 -and -not $runtimeView.runtimeTasks[0].Contains('token')) 'Inspect 提供无token的接续索引，保留已释放任务'
    $originalState = [IO.File]::ReadAllText($statePath)
    Write-Text $statePath '{"schemaVersion":1,"tasks":"损坏夹具"}'
    $brokenView = Invoke-Workflow 'Inspect'
    Assert ($null -ne $brokenView.runtimeError -and $brokenView.tools.Count -eq 3) '坏运行态不妨碍基础取证'
    Assert (([IO.File]::ReadAllText($statePath)) -ceq '{"schemaVersion":1,"tasks":"损坏夹具"}') 'Inspect 保留坏运行态'
    Write-Text $statePath $originalState
    # 强制读写重叠，不依赖 Inspect 扫描 Git 后恰好撞上短暂替换窗口。
    # 持有与 Inspect 相同共享方式的旧快照句柄，实际调用 Update 完成原子替换。
    $snapshotStream = [IO.File]::Open($statePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    $snapshotReader = [IO.StreamReader]::new($snapshotStream, $script:Utf8)
    try {
        $validation = Identity $alpha; $validation.stage = 'validating'
        $alpha = (Invoke-Workflow 'Update' $validation).task
        $oldSnapshot = $snapshotReader.ReadToEnd() | ConvertFrom-Json -AsHashtable
        $newSnapshot = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json -AsHashtable
        Assert ($oldSnapshot.tasks[$alpha.taskId].stage -ceq 'claimed') '旧打开句柄仍读取替换前快照'
        Assert ($newSnapshot.tasks[$alpha.taskId].stage -ceq 'validating') '新路径读取替换后完整快照'
    } finally { $snapshotReader.Dispose() }
    # Inspect 与状态更新并行；读取只得到原子替换前或替换后的完整快照。
    $inspectRunning = Start-Workflow 'Inspect' $null
    $development = Identity $alpha; $development.stage = 'developing'
    $alpha = (Invoke-Workflow 'Update' $development).task
    $concurrentInspect = Finish-Command $inspectRunning
    Assert ($concurrentInspect.code -eq 0) 'Inspect 与 Update 可以并行'
    Assert ($null -eq (($concurrentInspect.stdout | ConvertFrom-Json -AsHashtable).runtimeError)) '并发读取状态完整'
    Pass '运行态接续索引无token；坏状态保留；强制重叠原子替换；Inspect 与 Update 并行'

    $rogue = Claim-Request 'gamma' 'worker-rogue' 'batch2'
    $rogue.worktree = Join-Path $script:RunRoot '未登记目录'
    [IO.Directory]::CreateDirectory($rogue.worktree) | Out-Null
    Write-Text (Join-Path $rogue.worktree '用户文件.txt') '保留'
    $null = Invoke-Workflow 'Claim' $rogue 1
    Assert ([IO.File]::Exists((Join-Path $rogue.worktree '用户文件.txt'))) '未登记目录保留'
    $externalRecord = Join-Path $script:RunRoot '外部任务.md'
    Write-Text $externalRecord '不能作为持久批次记录'
    $badRecord = Claim-Request 'gamma' 'external-record' 'batch2'
    $badRecord.taskRecord = $externalRecord
    $null = Invoke-Workflow 'Claim' $badRecord 1
    $otherRepo = Join-Path $script:RunRoot '其他仓库'
    [IO.Directory]::CreateDirectory($otherRepo) | Out-Null
    $null = Git @('init', '-b', 'master') $otherRepo
    $badCoordinator = Claim-Request 'gamma' 'other-repo' 'batch2'
    $badCoordinator.coordinatorWorktree = $otherRepo
    $null = Invoke-Workflow 'Claim' $badCoordinator 1
    $missingGates = Claim-Request 'gamma' 'missing-gates' 'batch2'
    $missingGates.requiredChecks = @()
    $null = Invoke-Workflow 'Claim' $missingGates 1
    $wrong = Identity $alpha; $wrong.token = 'wrong'; $wrong.stage = 'developing'
    $null = Invoke-Workflow 'Update' $wrong 1
    Pass '未登记目录保留；外部记录和他仓协调拒绝；缺门禁拒绝；owner/token 校验'

    # 自建锁持有者只操作本测试锁；终止它验证系统释放句柄，不删除锁文件。
    $holderPath = Join-Path $script:RunRoot 'hold-lock.ps1'
    Write-Text $holderPath @'
param([string]$LockPath, [string]$ReadyPath)
$handle = [IO.File]::Open($LockPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
[IO.File]::WriteAllText($ReadyPath, 'ready')
try { while ($true) { Start-Sleep -Milliseconds 100 } } finally { $handle.Dispose() }
'@
    $readyPath = Join-Path $script:RunRoot 'lock-ready.txt'
    $holder = Start-Command 'pwsh' @('-NoProfile', '-File', $holderPath, '-LockPath', (Join-Path $runtime 'coordination.lock'), '-ReadyPath', $readyPath)
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while (-not (Test-Path -LiteralPath $readyPath) -and $watch.Elapsed.TotalSeconds -lt 10) { Start-Sleep -Milliseconds 50 }
        Assert (Test-Path -LiteralPath $readyPath) '锁持有者已启动'
        $blocked = Finish-Command (Start-Workflow 'Recover' (Identity $alpha) $script:Repo 0)
        Assert ($blocked.code -eq 1) '持锁时不能进入恢复临界区'
    } finally {
        $holder.process.Kill($true)
        $null = Finish-Command $holder
    }
    $stateBefore = [IO.File]::ReadAllBytes($statePath)
    $recovered = Invoke-Workflow 'Recover' (Identity $alpha)
    Assert ($recovered.task.owner -ceq $alpha.owner) '进程退出后任务仍归原owner'
    Assert ([Convert]::ToBase64String($stateBefore) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($statePath))) '只读恢复不改变状态'
    $badResume = Identity $alpha
    $badResume.resume = 'true'; $badResume.newOwner = 'must-not-take-over'; $badResume.previousOwnerStopped = $true
    $null = Invoke-Workflow 'Recover' $badResume 1
    Assert ([Convert]::ToBase64String($stateBefore) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($statePath))) '字符串 resume 在接管或集成前拒绝，状态不变'
    Assert ((Git @('rev-parse', 'master')) -ceq $initial) '非法 resume 不修改 Git'
    $null = Invoke-Workflow 'Claim' (Claim-Request 'alpha' 'new-worker' 'batch2') 1
    $takeover = Identity $alpha; $takeover.newOwner = 'replacement'
    $null = Invoke-Workflow 'Recover' $takeover 1
    $takeover.previousOwnerStopped = $true
    $oldToken = $alpha.token
    $alpha = (Invoke-Workflow 'Recover' $takeover).task
    Assert ($alpha.token -cne $oldToken) '显式接管轮换token'
    Pass '锁异常退出恢复；不自动抢占；只读恢复；显式接管'

    foreach ($task in @($alpha, $beta)) {
        Write-Text (Join-Path $task.worktree "$($task.tool).txt") "完成 $($task.tool)`n"
        $null = Git @('add', "$($task.tool).txt") $task.worktree
        $null = Git @('commit', '-m', "feat($($task.tool)): 模拟完整功能") $task.worktree
    }
    $alphaReady = Ready-Request $alpha $initial
    $invalid = $alphaReady | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
    $invalid.checks[0].status = 'skipped'
    $null = Invoke-Workflow 'Update' $invalid 1
    $invalid.checks[0].status = 'failed'; $invalid.checks[0].exitCode = 1
    $null = Invoke-Workflow 'Update' $invalid 1
    $invalid.checks[0].exitCode = 0
    $invalid.checks[0].status = 'passed'; $invalid.review.sha = $initial
    $null = Invoke-Workflow 'Update' $invalid 1
    $invalid = $alphaReady | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
    $invalid.checks[0].evidencePath = Join-Path $script:RunRoot 'missing.log'
    $null = Invoke-Workflow 'Update' $invalid 1
    Write-Text (Join-Path $alpha.worktree '未提交.txt') '保留'
    $null = Invoke-Workflow 'Update' $alphaReady 1
    Assert ([IO.File]::Exists((Join-Path $alpha.worktree '未提交.txt'))) '脏工作树文件保留'
    # 删除的仅是本测试刚创建的单个文件，保留模拟用户文件的行为已验证。
    [IO.File]::Delete((Join-Path $alpha.worktree '未提交.txt'))
    $alpha = (Invoke-Workflow 'Update' $alphaReady).task
    $beta = (Invoke-Workflow 'Update' (Ready-Request $beta $initial)).task
    Pass '验收跳过、旧复核、缺日志拒绝；脏工作树保留'

    $null = Git @('config', 'commit.gpgSign', 'true')
    $null = Git @('config', 'gpg.program', (Join-Path $script:RunRoot '不存在的签名程序'))
    $preMergeFailure = Invoke-Workflow 'Integrate' (Identity $beta) 1
    Assert ((Git @('rev-parse', 'master')) -ceq $initial) '签名失败发生在 merge 提交之前'
    $betaPending = Invoke-Workflow 'Recover' (Identity $beta)
    Assert ($betaPending.task.stage -ceq 'integrating' -and $null -ne $betaPending.task.pending -and $betaPending.delivery.status -ceq 'not-merged') '真实 merge 前失败留下 pending'
    $mergeMarker = Git @('rev-parse', '--path-format=absolute', '--git-path', 'MERGE_HEAD')
    Assert (Test-Path -LiteralPath $mergeMarker) 'Git 保留进行中的合并'
    $resetBeta = Identity $beta; $resetBeta.resetUnmerged = $true; $resetBeta.reason = '自建仓库合并签名失败后需同步新主干重新验收。'
    $beforeReject = [IO.File]::ReadAllText($statePath)
    $null = Invoke-Workflow 'Recover' $resetBeta 1
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeReject) '进行中的合并拒绝回退且不写状态'
    $null = Git @('status', '--porcelain')
    $null = Git @('merge', '--abort')
    $null = Git @('config', 'commit.gpgSign', 'false')
    $null = Git @('config', '--unset', 'gpg.program')
    Pass '真实 merge 前签名失败留下 pending；进行中的 merge 拒绝回退'

    # 仅在临时仓库配置不存在的签名程序，让真实 git tag 在 merge 成功后失败。
    $null = Git @('config', 'tag.gpgSign', 'true')
    $null = Git @('config', 'gpg.program', (Join-Path $script:RunRoot '不存在的签名程序'))
    $failedIntegration = Invoke-Workflow 'Integrate' (Identity $alpha) 1
    $alphaMerge = Git @('rev-parse', 'master')
    Assert ($alphaMerge -cne $initial) '合并已发生'
    Assert ((Git @('show', '-s', '--format=%B', $alphaMerge)) -ceq "feat(alpha): 模拟完整功能`n`n任务 ID：$($alpha.taskId)") '默认保留非合并提交标题，任务标识写入正文'
    $pendingState = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json -AsHashtable
    Assert ($null -ne $pendingState.tasks[$alpha.taskId].pending) '中断留下待恢复记录'
    $check = Invoke-Workflow 'Recover' (Identity $alpha)
    Assert ($check.delivery.status -ceq 'merged-awaiting-tag') '恢复识别已合并未打标签'
    $resetMerged = Identity $alpha; $resetMerged.resetUnmerged = $true; $resetMerged.reason = '禁止撤销已发生的合并'
    $beforeReject = [IO.File]::ReadAllText($statePath)
    $null = Invoke-Workflow 'Recover' $resetMerged 1
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeReject -and (Git @('rev-parse', 'master')) -ceq $alphaMerge) '已合并未打标签拒绝回退，状态与 master 保留'
    $null = Git @('config', 'tag.gpgSign', 'false')
    $null = Git @('config', '--unset', 'gpg.program')
    $resume = Identity $alpha; $resume.resume = $true
    $alpha = (Invoke-Workflow 'Recover' $resume).task
    Assert ((Git @('rev-parse', 'alpha-v0.1.0^{}')) -ceq $alphaMerge) '恢复标签指向原合并提交'
    $tagObject = Git @('rev-parse', 'alpha-v0.1.0')
    $null = Invoke-Workflow 'Integrate' (Identity $alpha)
    Assert ((Git @('rev-parse', 'alpha-v0.1.0')) -ceq $tagObject -and (Git @('rev-parse', 'master')) -ceq $alphaMerge) '正确标签重试不重建、不移动master'
    Pass '真实合并后标签失败；显式恢复；正确标签幂等'

    $null = Invoke-Workflow 'Integrate' (Identity $beta) 1
    Assert ((Git @('rev-parse', 'master')) -ceq $alphaMerge) 'master前进时拒绝直接集成第二任务'
    $beforeReset = [IO.File]::ReadAllText($statePath)
    $check = Invoke-Workflow 'Recover' (Identity $beta)
    Assert ($check.delivery.status -ceq 'not-merged' -and ([IO.File]::ReadAllText($statePath)) -ceq $beforeReset) '另一任务推进 master 后默认 Recover 字节只读'
    foreach ($invalidReset in @(
        @{ resetUnmerged = 'true' }, @{ resetUnmerged = 1 }, @{ resetUnmerged = $null },
        @{ resetUnmerged = $true }, @{ resetUnmerged = $true; reason = ' ' },
        @{ resetUnmerged = $true; reason = 42 }, @{ resetUnmerged = $true; reason = '冲突'; resume = $true },
        @{ resetUnmerged = $false; resume = 'false' }, @{ resetUnmerged = $true; reason = '接管非法'; previousOwnerStopped = 'true' }
    )) {
        $bad = Identity $beta
        foreach ($key in $invalidReset.Keys) { $bad[$key] = $invalidReset[$key] }
        $bad.newOwner = 'must-not-take-over'
        if (-not $bad.Contains('previousOwnerStopped')) { $bad.previousOwnerStopped = $true }
        $null = Invoke-Workflow 'Recover' $bad 1
        Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeReset) '非法回退请求在接管或状态写入前拒绝'
    }
    $falseReset = Identity $beta; $falseReset.resetUnmerged = $false; $falseReset.resume = $false
    $null = Invoke-Workflow 'Recover' $falseReset
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeReset) '显式 false 仍仅检查'
    $null = Git @('tag', '-a', 'beta-v0.1.0', $initial, '-m', '自建异常标签')
    $badResetTag = Git @('rev-parse', 'beta-v0.1.0')
    $null = Invoke-Workflow 'Recover' $resetBeta 1
    Assert ((Git @('rev-parse', 'beta-v0.1.0')) -ceq $badResetTag -and ([IO.File]::ReadAllText($statePath)) -ceq $beforeReset) '异常附注标签阻止回退且保留'
    $null = Git @('tag', '-d', 'beta-v0.1.0')
    foreach ($tree in @($script:Repo, $beta.worktree, $script:Coord)) {
        $dirtyFile = Join-Path $tree '回退脏文件.txt'
        Write-Text $dirtyFile '仅本测试夹具'
        $null = Invoke-Workflow 'Recover' $resetBeta 1
        Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeReset -and [IO.File]::Exists($dirtyFile)) '脏相关工作树拒绝回退且保留内容'
        [IO.File]::Delete($dirtyFile)
    }
    $lockHandle = [IO.File]::Open((Join-Path $runtime 'coordination.lock'), [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        $blockedReset = Finish-Command (Start-Workflow 'Recover' $resetBeta $script:Repo 0)
        Assert ($blockedReset.code -eq 1 -and ([IO.File]::ReadAllText($statePath)) -ceq $beforeReset) '显式回退遵守并发短锁'
    } finally { $lockHandle.Dispose() }
    $oldBeta = $betaPending.task
    $beta = (Invoke-Workflow 'Recover' $resetBeta).task
    Assert ($beta.stage -ceq 'validating' -and $null -eq $beta.pending) '显式回退到 validating 并清除本任务 pending'
    $history = $beta.recoveryHistory[0]
    Assert ($history.acceptedSha -ceq $oldBeta.acceptedSha -and $history.baseMaster -ceq $initial -and $history.masterAtReset -ceq $alphaMerge) '历史保留旧 SHA 与实际新 master'
    Assert ($history.reason -ceq $resetBeta.reason -and $history.pending.acceptedSha -ceq $oldBeta.acceptedSha -and $history.review.sha -ceq $oldBeta.acceptedSha -and $history.checks[0].evidencePath -ceq $oldBeta.checks[0].evidencePath) '旧 pending、原因、复核与日志引用完整保留'
    Assert ($history.lastIntegrationFailure.phase -ceq 'merge' -and $history.lastIntegrationFailure.acceptedSha -ceq $oldBeta.acceptedSha -and $history.lastIntegrationFailure.message.Contains('Git 失败')) '真实失败诊断及 SHA 保留'
    $stateAfter = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json -AsHashtable
    $stateBeforeReset = $beforeReset | ConvertFrom-Json -AsHashtable
    foreach ($id in @($alpha.taskId, $gammaProbe.taskId)) { Assert (($stateAfter.tasks[$id] | ConvertTo-Json -Depth 30 -Compress) -ceq ($stateBeforeReset.tasks[$id] | ConvertTo-Json -Depth 30 -Compress)) '回退不改变其他任务' }
    Assert (-not $beta.Contains('acceptedSha') -and -not $beta.Contains('review') -and -not $beta.Contains('checks')) '旧证据不留在当前放行字段'
    $afterReset = [IO.File]::ReadAllText($statePath)
    $null = Invoke-Workflow 'Recover' $resetBeta 1
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $afterReset) '重复回退拒绝且不追加历史'
    $staleReady = Identity $beta; $staleReady.stage = 'ready'
    $null = Invoke-Workflow 'Update' $staleReady 1
    $null = Invoke-Workflow 'Update' (Ready-Request $beta $initial) 1
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $afterReset) '旧证据或旧 SHA 不能重新 ready'
    $null = Git @('rebase', 'master') $beta.worktree
    $null = Invoke-Workflow 'Integrate' (Identity $beta) 1
    $newReady = Ready-Request $beta $alphaMerge
    $staleEvidence = $newReady | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
    $staleEvidence.review = $oldBeta.review; $staleEvidence.checks = $oldBeta.checks
    $null = Invoke-Workflow 'Update' $staleEvidence 1
    $beta = (Invoke-Workflow 'Update' $newReady).task
    Pass '未合并回退严格类型与互斥；异常标签/脏树/短锁保护；保留历史；旧证据不放行；同步及新验收'
    $null = Git @('tag', 'beta-v0.1.0', $initial)
    $badTag = Git @('rev-parse', 'beta-v0.1.0')
    $null = Invoke-Workflow 'Integrate' (Identity $beta) 1
    Assert ((Git @('rev-parse', 'beta-v0.1.0')) -ceq $badTag) '异常标签没有被覆盖'
    Assert ((Git @('rev-parse', 'master')) -ceq $alphaMerge) '异常标签阻止合并'
    # 该错误标签是本测试刚创建的夹具，不属于产品或用户标签。
    $null = Git @('tag', '-d', 'beta-v0.1.0')
    $beforeTitle = [IO.File]::ReadAllText($statePath)
    foreach ($badTitle in @(' ', 42, "越界`n`n伪造正文", "隐藏`u{202e}指令")) {
        $null = Invoke-Workflow 'Integrate' ((Identity $beta) + @{ title = $badTitle }) 1
        Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeTitle -and (Git @('rev-parse', 'master')) -ceq $alphaMerge) '非法标题拒绝，不写 pending 或主干'
    }
    $customTitle = 'fix(beta): 支持 "$path" 与 --no-commit 参数'
    $beta = (Invoke-Workflow 'Integrate' ((Identity $beta) + @{ title = $customTitle })).task
    Assert ((Git @('show', '-s', '--format=%s', 'master')) -ceq $customTitle) '显式标题作为数据保留引号和参数文本'
    $betaMerge = Git @('rev-parse', 'master')
    Assert ((Git @('show', '-s', '--format=%P', $betaMerge)).Split(' ').Count -eq 2) '第二任务保留双亲合并边界'
    Assert ((Git @('rev-parse', 'beta-v0.1.0^{}')) -ceq $betaMerge) '第二任务标签准确'
    $null = Invoke-Workflow 'Release' (Identity $alpha)
    $null = Invoke-Workflow 'Release' (Identity $beta)
    Assert ([IO.Directory]::Exists($alpha.worktree) -and [IO.Directory]::Exists($beta.worktree)) 'Release只解除占用不删除工作树'
    Pass '第二任务同步复验再集成；异常标签保留；释放与工作树清理分开'

    # 第三个任务由同一完整负责人实现、自审、集成、打标签和清理，不等待外部协调者。
    $gamma = (Invoke-Workflow 'Claim' (Claim-Request 'gamma' 'standalone-owner')).task
    $null = Git @('rebase', 'master') $gamma.worktree
    Write-Text (Join-Path $gamma.worktree 'gamma.txt') "完成 gamma，由完整负责人收口。`n"
    $null = Git @('add', 'gamma.txt') $gamma.worktree
    $null = Git @('commit', '-m', 'feat(gamma): 模拟完整负责人交付') $gamma.worktree
    $gammaReady = Ready-Request $gamma $betaMerge
    $gammaReady.review = @{ sha = $gammaReady.acceptedSha; reviewer = $gamma.owner; mode = 'self-review'; summary = '同一测试负责人分轮检查模拟工具内容及差异；未声称独立审查。' }
    $gamma = (Invoke-Workflow 'Update' $gammaReady).task
    $gamma = (Invoke-Workflow 'Integrate' (Identity $gamma)).task
    $gammaMerge = Git @('rev-parse', 'master')
    Assert ((Git @('cat-file', '-t', 'gamma-v0.1.0')) -ceq 'tag') '第三任务创建附注标签'
    Assert ((Git @('rev-parse', 'gamma-v0.1.0^{}')) -ceq $gammaMerge) '第三任务标签指向集成提交'
    Assert ([IO.Path]::GetFullPath($gamma.worktree) -ceq [IO.Path]::GetFullPath((Join-Path $script:RunRoot 'gamma 工作树'))) '只清理本测试创建的第三工具工作树'
    Assert ([string]::IsNullOrEmpty((Git @('status', '--porcelain') $gamma.worktree))) '清理前第三工作树干净'
    $null = Git @('merge-base', '--is-ancestor', $gamma.acceptedSha, 'master')
    $null = Git @('worktree', 'remove', $gamma.worktree)
    $null = Git @('branch', '-d', $gamma.branch)
    $gamma = (Invoke-Workflow 'Release' (Identity $gamma)).task
    Assert ($gamma.stage -ceq 'released' -and -not [IO.Directory]::Exists($gamma.worktree)) '完整负责人完成磁盘清理及占用释放'
    Pass '第三任务完整负责人自审、提交、集成、附注标签、工作树及分支清理、释放'

    # 产品完成后，协调收尾只归档基线和本批记录，不夹带其他实现。
    $null = Git @('rebase', 'master') $script:Coord
    Write-Text (Join-Path $script:Coord 'docs/workflow/baseline.md') "# 交付基线`n三个模拟工具完成。`n"
    Write-Text (Join-Path $script:Coord 'docs/workflow/batches/batch1.md') "# 批次完成`nalpha、beta 和 gamma 已完成。`n"
    Write-Text (Join-Path $script:Coord '不允许的实现.txt') '额外实现'
    $null = Git @('add', '.') $script:Coord
    $null = Git @('commit', '-m', 'test: 验证协调范围拒绝越界') $script:Coord
    $coordRequest = @{ batchId = 'batch1'; taskId = 'batch1-coordination'; tool = 'coordination'; owner = 'coordinator'; kind = 'coordination'; branch = 'codex/xutils-workflow-batch1'; worktree = $script:Coord; coordinatorWorktree = $script:Coord; taskRecord = (Join-Path $script:Coord 'docs/workflow/batches/batch1.md'); requiredChecks = @(@{ id = 'fixture'; platform = 'fixture-host' }) }
    $coordTask = (Invoke-Workflow 'Claim' $coordRequest).task
    $null = Invoke-Workflow 'Update' (Ready-Request $coordTask $gammaMerge) 1
    [IO.File]::Delete((Join-Path $script:Coord '不允许的实现.txt'))
    $null = Git @('add', '-u') $script:Coord
    $null = Git @('commit', '-m', 'test: 移除越界夹具') $script:Coord
    $coordTask = (Invoke-Workflow 'Update' (Ready-Request $coordTask $gammaMerge)).task
    $coordTask = (Invoke-Workflow 'Integrate' (Identity $coordTask)).task
    Assert ((Git @('show', '-s', '--format=%s', 'master')) -ceq 'test: 移除越界夹具（归档）') '协调合入标记归档，取最后一条提交标题'
    $null = Invoke-Workflow 'Release' (Identity $coordTask)
    Assert ((Git @('tag', '--list')).Split("`n").Count -eq 3) '协调收口不创建产品标签'
    $againCoord = $coordRequest.Clone(); $againCoord.taskId = 'batch1-coordination-again'
    $null = Invoke-Workflow 'Claim' $againCoord 1
    Pass '产品完成后协调文档收口；协调越界拒绝；每批唯一协调任务'

    foreach ($mergeMode in @('fast-forward', 'cherry-pick')) {
        $name = if ($mergeMode -ceq 'fast-forward') { 'delta' } else { 'epsilon' }
        $unknownBase = Git @('rev-parse', 'master')
        $unknownRequest = Claim-Request $name "owner-$name"
        $null = Git @('worktree', 'add', '-b', $unknownRequest.branch, $unknownRequest.worktree, 'master')
        $unknown = (Invoke-Workflow 'Claim' $unknownRequest).task
        Write-Text (Join-Path $unknown.worktree "$name.txt") "完成 $name`n"
        $null = Git @('add', "$name.txt") $unknown.worktree
        $null = Git @('commit', '-m', "test($name): 未知合入夹具") $unknown.worktree
        $unknown = (Invoke-Workflow 'Update' (Ready-Request $unknown $unknownBase)).task
        $null = Git @('config', 'commit.gpgSign', 'true')
        $null = Git @('config', 'gpg.program', (Join-Path $script:RunRoot '不存在的签名程序'))
        $null = Invoke-Workflow 'Integrate' (Identity $unknown) 1
        $null = Git @('status', '--porcelain')
        $null = Git @('merge', '--abort')
        $null = Git @('config', 'commit.gpgSign', 'false')
        $null = Git @('config', '--unset', 'gpg.program')
        if ($mergeMode -ceq 'fast-forward') { $null = Git @('merge', '--ff-only', $unknown.acceptedSha) }
        else {
            Write-Text (Join-Path $script:Repo '主干独立推进.txt') "完成新主干`n"
            $null = Git @('add', '主干独立推进.txt')
            $null = Git @('commit', '-m', 'test: 推进临时主干')
            $null = Git @('cherry-pick', $unknown.acceptedSha)
        }
        $unknownMaster = Git @('rev-parse', 'master')
        $unknownBefore = [IO.File]::ReadAllText($statePath)
        $resetUnknown = Identity $unknown; $resetUnknown.resetUnmerged = $true; $resetUnknown.reason = '未知合入必须保留'
        $null = Invoke-Workflow 'Recover' $resetUnknown 1
        Assert (([IO.File]::ReadAllText($statePath)) -ceq $unknownBefore -and (Git @('rev-parse', 'master')) -ceq $unknownMaster) '未知合入不回退、不改 Git 或状态'
    }
    Pass '非预期 fast-forward 及等价 cherry-pick 合入拒绝回退'

    foreach ($case in @(
        @{ name = 'validcpp'; fallback = '0.1.0'; inject = $true; value = '0.1.0' },
        @{ name = 'driftcpp'; fallback = '0.0.9'; inject = $true; value = '0.1.0' },
        @{ name = 'nofallback'; fallback = $null; inject = $true; value = '0.1.0' },
        @{ name = 'badfallback'; fallback = 'UNKNOWN_TOKEN'; inject = $true; value = '0.1.0' },
        @{ name = 'noinject'; fallback = $null; inject = $false; value = '0.1.0' },
        @{ name = 'novalue'; fallback = $null; inject = $true; value = $null }
    )) {
        $macro = $case.name.ToUpperInvariant() + '_VERSION'
        Write-Text (Join-Path $script:Repo "docs/tools/$($case.name).md") "# $($case.name)`n`n> 版本目标：0.1.0`n"
        $cmakeText = if ($null -ne $case.value) { "set($($macro)_VALUE `"$($case.value)`")`n" } else { '' }
        if ($case.inject) { $cmakeText += 'target_compile_definitions(app PRIVATE ' + $macro + '="${' + $macro + '_VALUE}")' + "`n" }
        Write-Text (Join-Path $script:Repo "xutils-cpp/apps/$($case.name)/CMakeLists.txt") $cmakeText
        $headerText = "#ifndef $macro`n"
        if ($null -eq $case.fallback) { $headerText += "#error 缺少版本注入`n// #define $macro `"0.0.1`"`n/*`n#define $macro `"0.0.2`"`n*/`n" }
        elseif ($case.name -ceq 'badfallback') { $headerText += "#define $macro UNKNOWN_TOKEN`n" }
        else { $headerText += "#define $macro `"$($case.fallback)`"`n" }
        $headerText += "#endif`n"
        Write-Text (Join-Path $script:Repo "xutils-cpp/apps/$($case.name)/src/version.hpp") $headerText
    }
    $null = Git @('add', 'docs/tools', 'xutils-cpp')
    $null = Git @('commit', '-m', 'test: C++ 版本来源矩阵')
    $versionInspect = Invoke-Workflow 'Inspect'
    foreach ($name in @('validcpp', 'driftcpp', 'nofallback', 'badfallback', 'noinject', 'novalue')) {
        $tool = @($versionInspect.tools | Where-Object tool -CEQ $name)[0]
        $fallbacks = @($tool.versionSources | Where-Object role -CEQ fallback)
        switch ($name) {
            'validcpp' { Assert ($fallbacks.Count -eq 1 -and $fallbacks[0].version -ceq '0.1.0' -and @($tool.issues | Where-Object { $_ -match '版本来源' }).Count -eq 0) '合法 fallback 与有效版本一致' }
            'driftcpp' { Assert ($fallbacks.Count -eq 1 -and @($tool.issues | Where-Object { $_ -match '版本来源不一致' }).Count -eq 1) '真实过期 fallback 仍告警' }
            'nofallback' { Assert ($fallbacks.Count -eq 0 -and $tool.effectiveVersion -ceq '0.1.0' -and @($tool.issues | Where-Object { $_ -match '版本来源' }).Count -eq 0) '无 fallback 的 #error 头及注释不构成第二来源' }
            'badfallback' { Assert ($fallbacks.Count -eq 1 -and $null -eq $fallbacks[0].version -and @($tool.issues | Where-Object { $_ -match '版本来源无法提取' }).Count -eq 1) '存在但不可解析的宏仍告警' }
            'noinject' { Assert ($null -eq $tool.effectiveVersion -and @($tool.issues | Where-Object { $_ -match '实际注入关系' }).Count -eq 1) 'CMake 未注入仍告警' }
            'novalue' { Assert ($null -eq $tool.effectiveVersion -and @($tool.issues | Where-Object { $_ -match '无法确定构建版本' }).Count -eq 1) '有效宏值缺失仍告警' }
        }
    }
    Pass 'C++ 合法/漂移/无 fallback/不可解析宏/CMake 缺注入或有效值矩阵'

    $mediumRequest = Claim-Request 'medium' 'medium-owner'
    $mediumRequest.kind = 'workflow'; $mediumRequest.branch = 'codex/medium'; $mediumRequest.Remove('targetVersion')
    $null = Git @('worktree', 'add', '-b', $mediumRequest.branch, $mediumRequest.worktree)
    $medium = (Invoke-Workflow 'Claim' $mediumRequest).task
    $mediumBase = Git @('rev-parse', 'master')
    Write-Text (Join-Path $medium.worktree 'medium.txt') '完成等价本地验收'
    $null = Git @('add', 'medium.txt') $medium.worktree
    $null = Git @('commit', '-m', 'test: 执行介质替代夹具') $medium.worktree
    $oldReady = Ready-Request $medium $mediumBase
    $oldReady.stage = 'validating'; $oldReady.checks[0].status = 'failed'; $oldReady.checks[0].exitCode = 1
    $medium = (Invoke-Workflow 'Update' $oldReady).task
    $amend = Identity $medium
    $amend.reason = '用户明确要求同能力同平台本地验收替代远端'
    $amend.replaceRequiredCheck = @{ from = 'fixture'; to = 'local-fixture'; platform = 'fixture-host' }
    $amend.authorization = Bound-Receipt 'medium-approval' @{ taskId = $medium.taskId; change = 'replaceRequiredCheck'; approved = $true; from = 'fixture'; to = 'local-fixture'; platform = 'fixture-host' }
    $amend.equivalenceEvidence = Bound-Receipt 'medium-evidence' @{ ok = $true; sha = $oldReady.acceptedSha; platform = 'fixture-host' }
    $beforeAmend = [IO.File]::ReadAllText($statePath)
    $invalidAmendments = @(
        @{ authorization = @{ path = $amend.authorization.path; sha256 = ('0' * 64) } },
        @{ replaceRequiredCheck = @{ from = 'fixture'; to = 'local-fixture'; platform = 'one-platform' } },
        @{ replaceRequiredCheck = @{ from = 'fixture'; to = 'fixture'; platform = 'fixture-host' } },
        @{ equivalenceEvidence = (Bound-Receipt 'medium-wrong-sha' @{ ok = $true; sha = $mediumBase; platform = 'fixture-host' }) },
        @{ equivalenceEvidence = (Bound-Receipt 'medium-not-passed' @{ ok = $false; sha = $oldReady.acceptedSha; platform = 'fixture-host' }) },
        @{ resume = $true }, @{ reopenAbandoned = $true }, @{ reopenAbandoned = 'false' }
    )
    foreach ($mutation in $invalidAmendments) {
        $bad = $amend | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
        foreach ($key in $mutation.Keys) { $bad[$key] = $mutation[$key] }
        $null = Invoke-Workflow 'Recover' $bad 1
        Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeAmend) '非法介质替代拒绝且状态字节不变'
    }
    $badUpdate = Identity $medium; $badUpdate.stage = 'validating'; $badUpdate.requiredChecks = @(@{ id = 'local-fixture'; platform = 'fixture-host' })
    $null = Invoke-Workflow 'Update' $badUpdate 1
    $medium = (Invoke-Workflow 'Recover' $amend).task
    Assert ($medium.stage -ceq 'validating' -and $medium.requiredChecks[0].id -ceq 'local-fixture' -and -not $medium.Contains('acceptedSha')) '替代后只到validating且验收清空'
    Assert ($medium.contractRecoveryHistory[0].previous.checks[0].status -ceq 'failed' -and $medium.contractRecoveryHistory[0].previous.requiredChecks[0].id -ceq 'fixture') '原门禁与真实失败完整保留'
    $newMediumReady = Ready-Request $medium $mediumBase; $newMediumReady.checks[0].id = 'local-fixture'
    $medium = (Invoke-Workflow 'Update' $newMediumReady).task
    $readyState = [IO.File]::ReadAllText($statePath)
    $null = Invoke-Workflow 'Recover' $amend 1
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $readyState) 'ready任务不能再替代门禁'
    $originalEvidence = [IO.File]::ReadAllBytes($amend.equivalenceEvidence.path)
    Write-Text $amend.equivalenceEvidence.path '{"ok":true}'
    $null = Invoke-Workflow 'Integrate' (Identity $medium) 1
    Assert ((Git @('rev-parse', 'master')) -ceq $mediumBase -and ([IO.File]::ReadAllText($statePath)) -ceq $readyState) 'ready后证据篡改阻断集成且不改Git/runtime'
    [IO.File]::WriteAllBytes($amend.equivalenceEvidence.path, $originalEvidence)
    Pass '旧workflow显式同平台介质替代；批准/hash/SHA/失败/类型/互斥拒绝；历史保留；ready与集成不绕过'

    $reopenCoordTree = Join-Path $script:RunRoot '恢复协调树'
    $null = Git @('worktree', 'add', '-b', 'codex/xutils-workflow-reopen', $reopenCoordTree)
    Write-Text (Join-Path $reopenCoordTree 'docs/workflow/batches/reopen.md') '# 用户重新授权完成原批次'
    $null = Git @('add', 'docs/workflow/batches/reopen.md') $reopenCoordTree
    $null = Git @('commit', '-m', 'test: 恢复原协调任务') $reopenCoordTree
    $reopenCoordRequest = @{ batchId = 'reopen'; taskId = 'reopen-coordination'; tool = 'coordination'; owner = 'original-coordinator'; kind = 'coordination'; branch = 'codex/xutils-workflow-reopen'; worktree = $reopenCoordTree; coordinatorWorktree = $reopenCoordTree; taskRecord = (Join-Path $reopenCoordTree 'docs/workflow/batches/reopen.md'); requiredChecks = @(@{ id = 'fixture'; platform = 'fixture-host' }) }
    $reopenCoord = (Invoke-Workflow 'Claim' $reopenCoordRequest).task
    $stop = Identity $reopenCoord; $stop.abandon = $true; $stop.reason = '用户此前明确停止'
    $reopenCoord = (Invoke-Workflow 'Release' $stop).task
    $reopenRequest = Identity $reopenCoord; $reopenRequest.reopenAbandoned = $true; $reopenRequest.reason = '用户重新要求完成原批次'
    $reopenRequest.newOwner = 'replacement-coordinator'; $reopenRequest.previousOwnerStopped = $true
    $reopenRequest.authorization = Bound-Receipt 'reopen-approval' @{ taskId = $reopenCoord.taskId; change = 'reopenAbandoned'; approved = $true }
    $beforeReopen = [IO.File]::ReadAllText($statePath)
    Write-Text (Join-Path $reopenCoordTree '未提交.txt') '必须保留'
    $null = Invoke-Workflow 'Recover' $reopenRequest 1
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $beforeReopen) '脏原树不能重开'
    [IO.File]::Delete((Join-Path $reopenCoordTree '未提交.txt'))
    $reopenCoord = (Invoke-Workflow 'Recover' $reopenRequest).task
    Assert ($reopenCoord.stage -ceq 'validating' -and $reopenCoord.owner -ceq 'replacement-coordinator' -and $reopenCoord.token -cne $stop.token -and $reopenCoord.contractRecoveryHistory[0].previous.releaseReason -ceq '用户此前明确停止') '恢复同task并轮换token，保留原放弃事实'
    $reopenBeforeAgain = [IO.File]::ReadAllText($statePath)
    $againReopen = Identity $reopenCoord; $againReopen.reopenAbandoned = $true; $againReopen.reason = $reopenRequest.reason; $againReopen.authorization = $reopenRequest.authorization
    $null = Invoke-Workflow 'Recover' $againReopen 1
    Assert (([IO.File]::ReadAllText($statePath)) -ceq $reopenBeforeAgain) '不能重复重开或覆盖现任务'
    Pass '原批唯一放弃协调task显式恢复；脏树拒绝；token轮换；旧事实保留；重复拒绝'

    $summary = @{ passed = $script:Passed.ToArray(); count = $script:Passed.Count; fixtureRoot = $script:RunRoot; master = (Git @('rev-parse', 'master')); productRepositoriesTouched = $false }
    Write-Text (Join-Path $script:RunRoot 'summary.json') ($summary | ConvertTo-Json -Depth 10)
    $summary | ConvertTo-Json -Depth 10
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.ToString())
    [Console]::Error.WriteLine("测试现场保留：$script:RunRoot")
    exit 1
}
