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
function Ready { param($Task, [string]$Base, [switch]$Closeout)
    $head = Git @('rev-parse', 'HEAD') $Task.worktree
    $check = Run-Command 'git' @('diff', '--check', $Base, $head) $Task.worktree
    Assert ($check.code -eq 0) '合成提交空白检查'
    $evidence = Join-Path $script:Runtime "runs/tests/$head.log"
    Write-Text $evidence "SHA=$head`n本地真实 git diff --check $Base $head`nexit=$($check.code)`n"
    $request = Identity $Task; $request.stage = 'ready'; $request.baseMaster = $Base; $request.acceptedSha = $head
    $request.review = @{ sha = $head; reviewer = '复核者'; mode = 'independent'; summary = '核对合成仓库实际差异及门禁。' }
    $request.checks = @(@{ id = 'fixture'; platform = 'fixture-host'; sha = $head; status = 'passed'; exitCode = 0; command = "git diff --check $Base $head"; evidencePath = $evidence })
    if ($Closeout) { $request.scope = 'closeout' }
    return $request
}
function Commit { param([string]$At, [string]$Message)
    $null = Git @('add', '.') $At; $null = Git @('commit', '-m', $Message) $At
    return Git @('rev-parse', 'HEAD') $At
}
function Canonical { param($Value)
    if ($Value -is [System.Collections.IDictionary]) { return '{' + (@(foreach($key in @($Value.Keys | Sort-Object -CaseSensitive)) { ($key | ConvertTo-Json -Compress) + ':' + (Canonical $Value[$key]) }) -join ',') + '}' }
    if ($Value -is [array]) { return '[' + (@(foreach($item in $Value) { Canonical $item }) -join ',') + ']' }
    return ConvertTo-Json -InputObject $Value -Compress -Depth 30
}
function Snapshot { return [IO.File]::ReadAllText($script:StatePath) }
function Card { param([string]$Inside, [string]$Outside = '区域外保留')
    return "# 合成批次`n$Outside`n<!-- xutils-task:t03:begin -->`n$Inside`n<!-- xutils-task:t03:end -->`n<!-- xutils-task:other:begin -->`n其他任务原文`n<!-- xutils-task:other:end -->`n"
}
function Closeout-Identity { param($Task)
    $identity = Identity $Task; $identity.scope = 'closeout'; return $identity
}
function Fail-Unchanged { param([string]$Operation, $Request)
    $before = Snapshot; $master = Git @('rev-parse', 'master')
    $null = Invoke-Workflow $Operation $Request 1
    Assert ((Snapshot) -ceq $before -and (Git @('rev-parse', 'master')) -ceq $master) '拒绝操作不改变 state/Git'
}
function Check-ScalarNegatives { param($ReadyRequest)
    foreach ($field in @('sha', 'platform', 'status')) {
        foreach ($value in @(@{ value = @() }, @{ value = @($ReadyRequest.checks[0][$field], $ReadyRequest.checks[0][$field]) }, @{ value = @{ invalid = '对象' } })) {
            $bad = $ReadyRequest | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
            $bad.checks[0][$field] = $value.value; Fail-Unchanged 'Update' $bad
        }
    }
    foreach ($value in @(@{ value = $true }, @{ value = @() }, @{ value = @(0, 0) }, @{ value = @{ invalid = 0 } })) {
        $bad = $ReadyRequest | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
        $bad.checks[0].exitCode = $value.value; Fail-Unchanged 'Update' $bad
    }
}
function Make-DirectoryLink { param([string]$Path, [string]$Target)
    if ($IsWindows) { $null = New-Item -ItemType Junction -Path $Path -Target $Target }
    else { $null = [IO.Directory]::CreateSymbolicLink($Path, $Target) }
}
try {
    $null = Git @('init', '-b', 'master'); $null = Git @('config', 'user.name', '收尾协议测试'); $null = Git @('config', 'user.email', 'test@example.invalid')
    $null = Git @('config', 'commit.gpgSign', 'false'); $null = Git @('config', 'tag.gpgSign', 'false')
    Write-Text (Join-Path $script:Repo 'docs/workflow/batches/batch.md') (Card '初始区域')
    Write-Text (Join-Path $script:Repo 'docs/workflow/batches/20261130-maintenance-phase.md') (Card '阶段查询')
    Write-Text (Join-Path $script:Repo 'docs/workflow/baseline.md') (Card '八列表不变夹具')
    Write-Text (Join-Path $script:Repo '产品.txt') '初始产品'
    $initial = Commit $script:Repo '初始化'
    $tree = Join-Path $script:RunRoot '执行 树'; $branch = 'codex/xutils-workflow-test'
    $null = Git @('worktree', 'add', '-b', $branch, $tree)
    $script:Runtime = Join-Path (Git @('rev-parse', '--path-format=absolute', '--git-common-dir')) 'xutils-workflow'
    $script:StatePath = Join-Path $script:Runtime 'state.json'
    $request = @{ batchId = 'batch'; taskId = 'legacy'; tool = 'legacy'; owner = '旧执行者'; kind = 'workflow'; branch = $branch; worktree = $tree; coordinatorWorktree = $tree; taskRecord = (Join-Path $tree 'docs/workflow/batches/batch.md'); requiredChecks = @(@{ id = 'fixture'; platform = 'fixture-host' }) }
    $legacy = (Invoke-Workflow 'Claim' $request).task
    $abandon = Identity $legacy; $abandon.abandon = $true; $abandon.reason = '仅验证旧对象不转换'; $null = Invoke-Workflow 'Release' $abandon
    $legacyJson = Canonical $legacy
    $beforeClaim = Snapshot
    $request.taskId = 't03'; $request.tool = 't03'; $request.protocolVersion = 2
    $request.closeout = @{ requiredChecks = $request.requiredChecks; records = @(@{ path = 'docs/workflow/batches/batch.md'; region = 't03' }, @{ path = 'docs/workflow/batches/20261130-maintenance-phase.md'; region = 't03' }); cleanupResources = @(@{ path = (Join-Path $script:RunRoot '私有夹具'); disposition = 'remove' }, @{ path = (Join-Path $script:Runtime 'runs'); disposition = 'retain'; reason = '保存验收原件' }) }
    Write-Text (Join-Path $script:RunRoot '私有夹具/内容.txt') '仅自建夹具'
    $bad = $request | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable; $bad.closeout.records[0].path = 'docs/conventions.md'
    Fail-Unchanged 'Claim' $bad
    Assert (((Snapshot) | ConvertFrom-Json -AsHashtable).schemaVersion -eq 1) '失败认领不升级信封'
    foreach ($badText in @(
        ("<!-- xutils-task:outer:begin -->`n" + (Card '嵌套目标') + "<!-- xutils-task:outer:end -->`n"),
        ((Card '交叉目标').Replace('<!-- xutils-task:t03:end -->', '<!-- xutils-task:other:end -->'))
    )) {
        Write-Text (Join-Path $tree 'docs/workflow/batches/batch.md') $badText
        $null = Commit $tree '非法区域结构'; Fail-Unchanged 'Claim' $request
        Write-Text (Join-Path $tree 'docs/workflow/batches/batch.md') (Card '初始区域'); $null = Commit $tree '恢复顶层区域'
    }
    $batchDirectory = Join-Path $tree 'docs/workflow/batches'; $savedDirectory = "$batchDirectory-saved"
    [IO.Directory]::Move($batchDirectory, $savedDirectory); Make-DirectoryLink $batchDirectory $savedDirectory
    Fail-Unchanged 'Claim' $request
    [IO.Directory]::Delete($batchDirectory); [IO.Directory]::Move($savedDirectory, $batchDirectory)
    $task = (Invoke-Workflow 'Claim' $request).task
    $state = Snapshot | ConvertFrom-Json -AsHashtable
    Assert ($state.schemaVersion -eq 2 -and (Canonical $state.tasks.legacy) -ceq (Canonical (($beforeClaim | ConvertFrom-Json -AsHashtable).tasks.legacy))) '首次显式认领升级且旧任务对象不变'
    $stop = @{ acceptNewProtocolClaims = $false; reason = '验证持久停接' }; $null = Invoke-Workflow 'SetProtocolPolicy' $stop
    $probe = $request.Clone(); $probe.taskId = 'new-probe'; $probe.tool = 'new-probe'
    Fail-Unchanged 'Claim' $probe
    $null = Invoke-Workflow 'Recover' (Identity $task)
    $oldPath = Join-Path $script:RunRoot '旧读取器.ps1'
    $oldText = [IO.File]::ReadAllText($ScriptPath).Replace('$state.schemaVersion -notin @(1, 2)', '$state.schemaVersion -ne 1')
    Write-Text $oldPath $oldText
    Copy-Item -LiteralPath (Join-Path (Split-Path $ScriptPath) 'agent-workflow-closeout.ps1') -Destination (Join-Path $script:RunRoot 'agent-workflow-closeout.ps1')
    $currentScript = $ScriptPath; $ScriptPath = $oldPath
    Fail-Unchanged 'Update' ((Identity $task) + @{ stage = 'developing' }); $ScriptPath = $currentScript
    Pass 'v1显式升级v2；失败零副作用；旧对象保持；持久停接与旧读取器拒写'

    Write-Text (Join-Path $tree '产品.txt') '完整产品实现'
    $mainSha = Commit $tree '主交付'
    $ready = Ready $task $initial
    Check-ScalarNegatives $ready
    foreach ($mutation in @('skip', 'sha', 'missing', 'failed', 'platform', 'review')) {
        $bad = $ready | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
        switch ($mutation) {
            skip { $bad.checks[0].status = 'skipped' }; sha { $bad.checks[0].sha = $initial }; missing { $bad.checks[0].evidencePath += '.missing' }
            failed { $bad.checks[0].exitCode = 1 }; platform { $bad.checks[0].platform = '错误平台' }; review { $bad.review.sha = $initial }
        }
        Fail-Unchanged 'Update' $bad
    }
    $task = (Invoke-Workflow 'Update' $ready).task
    # 主 scope 合并前中断与恢复；注入真实签名失败，旧 pending 不会变成 closeout pending。
    $null = Git @('config', 'commit.gpgSign', 'true'); $null = Git @('config', 'gpg.program', (Join-Path $script:RunRoot '不存在'))
    $null = Invoke-Workflow 'Integrate' ((Identity $task) + @{ title = 'feat: 主交付支持双阶段' }) 1
    $null = Git @('merge', '--abort'); $null = Git @('config', 'commit.gpgSign', 'false'); $null = Git @('config', '--unset', 'gpg.program')
    $pendingState = Snapshot | ConvertFrom-Json -AsHashtable
    Assert ($null -ne $pendingState.tasks.t03.pending -and $null -eq $pendingState.tasks.t03.closeout.pending) '主 scope pending 隔离'
    $resume = Identity $task; $resume.resume = $true
    $task = (Invoke-Workflow 'Recover' $resume).task
    Assert ((Git @('show', '-s', '--format=%s', 'master')) -ceq 'feat: 主交付支持双阶段') '恢复未合入的主交付沿用显式标题'
    $original = @{}; foreach ($key in @('acceptedSha', 'baseMaster', 'checks', 'review', 'mergeCommit')) { $original[$key] = $task[$key] }
    Fail-Unchanged 'Update' ((Identity $task) + @{ stage = 'ready'; acceptedSha = $initial })
    Fail-Unchanged 'Release' (Identity $task)
    $proof = (Invoke-Workflow 'EvidenceSummary' (Identity $task)).summary
    Assert (($proof | ConvertTo-Json -Depth 30) -notmatch 'token|evidencePath|[A-Z]:[\\/]') '机器摘要无身份token/绝对路径'
    Assert ($proof.checks[0].evidenceRef -ceq "runs/tests/$mainSha.log") '证据标识使用正斜线'
    Pass '主验收冻结；门禁六负例；主scope合并前恢复；摘要绑定真实验收'

    # 主干已有其他产品变更；只比较本次master净差异。
    Write-Text (Join-Path $script:Repo '其他产品.txt') '另一任务已合入'
    $base = Commit $script:Repo '其他任务推进主干'
    $null = Git @('merge', '--no-edit', 'master') $tree
    $summaryText = $proof | ConvertTo-Json -Depth 30
    $inside = "主交付实际已合入；收尾待验收。`n<!-- xutils-evidence:begin -->`n$summaryText`n<!-- xutils-evidence:end -->"
    Write-Text (Join-Path $tree 'docs/workflow/batches/batch.md') (Card $inside)
    $closeSha = Commit $tree '受限记录'
    $closeReady = Ready $task $base -Closeout
    Check-ScalarNegatives $closeReady
    # 每个越界均保留有效负例，移除后增加新提交而非改断言。
    foreach ($case in @('source', 'outside', 'other-task', 'summary', 'future')) {
        switch ($case) {
            source { Write-Text (Join-Path $tree '产品.txt') '夹带源码' }
            outside { Write-Text (Join-Path $tree 'docs/workflow/batches/batch.md') (Card $inside '区域外被改') }
            other-task { Write-Text (Join-Path $tree 'docs/workflow/batches/batch.md') ((Card $inside).Replace('其他任务原文', '他人被改')) }
            summary { Write-Text (Join-Path $tree 'docs/workflow/batches/batch.md') (Card ($inside.Replace($mainSha, $initial))) }
            future { Write-Text (Join-Path $tree 'docs/workflow/batches/batch.md') (Card ($inside + "`ncomplete=true")) }
        }
        $null = Commit $tree "越界夹具$case"; Fail-Unchanged 'Update' (Ready $task $base -Closeout)
        $null = Git @('restore', '--source', $closeSha, '--', '产品.txt', 'docs/workflow/batches/batch.md') $tree
        $null = Commit $tree "恢复夹具$case"
    }
    Write-Text (Join-Path $tree 'docs/workflow/batches/20261130-maintenance-phase.md') (Card 'T03范围与查询入口')
    $closeSha = Commit $tree '合法阶段本任务区域'
    $task = (Invoke-Workflow 'Update' (Ready $task $base -Closeout)).task
    $stored = Snapshot | ConvertFrom-Json -AsHashtable
    foreach ($key in $original.Keys) { Assert ((Canonical $stored.tasks.t03[$key]) -ceq (Canonical $original[$key])) '主验收字段永久保持' }
    Pass '当前master净差异；源码/区域外/他任务/伪摘要/未来完成拒绝；阶段本区域合法'

    # closeout 合并前失败后回退重新验收，主交付保持；然后模拟合并后、写回前中断。
    $null = Git @('config', 'commit.gpgSign', 'true'); $null = Git @('config', 'gpg.program', (Join-Path $script:RunRoot '不存在'))
    $null = Invoke-Workflow 'Integrate' (Closeout-Identity $task) 1
    $null = Git @('merge', '--abort'); $null = Git @('config', 'commit.gpgSign', 'false'); $null = Git @('config', '--unset', 'gpg.program')
    $state = Snapshot | ConvertFrom-Json -AsHashtable
    Assert ($null -eq $state.tasks.t03.pending -and $null -ne $state.tasks.t03.closeout.pending) '收尾pending不串主scope'
    Assert ($state.tasks.t03.closeout.pending.title -ceq '合法阶段本任务区域（归档）') '收尾自动标记归档'
    $reset = Closeout-Identity $task; $reset.resetUnmerged = $true; $reset.reason = '签名失败重新验收'
    $null = Invoke-Workflow 'Recover' $reset
    Fail-Unchanged 'Update' (Ready $task $base -Closeout)
    Write-Text (Join-Path $tree 'docs/workflow/batches/20261130-maintenance-phase.md') (Card 'T03范围与任务查询入口，重新核查')
    $closeSha = Commit $tree '收尾重新验收'
    $task = (Invoke-Workflow 'Update' (Ready $task $base -Closeout)).task
    $null = Git @('config', 'commit.gpgSign', 'true'); $null = Git @('config', 'gpg.program', (Join-Path $script:RunRoot '不存在'))
    $null = Invoke-Workflow 'Integrate' (Closeout-Identity $task) 1
    $null = Git @('merge', '--abort'); $null = Git @('config', 'commit.gpgSign', 'false'); $null = Git @('config', '--unset', 'gpg.program')
    $null = Git @('merge', '--no-ff', '-m', '模拟合并成功后进程中断', $closeSha)
    $merge = Git @('rev-parse', 'master')
    $state = Snapshot | ConvertFrom-Json -AsHashtable
    $closeEvidence = $state.tasks.t03.closeout.checks[0].evidencePath
    $closeEvidenceBytes = [IO.File]::ReadAllBytes($closeEvidence); [IO.File]::Delete($closeEvidence)
    $resume = Closeout-Identity $task; $resume.resume = $true
    $null = Invoke-Workflow 'Recover' $resume
    [IO.File]::WriteAllBytes($closeEvidence, $closeEvidenceBytes)
    $null = Invoke-Workflow 'Integrate' (Closeout-Identity $task)
    Assert ((Git @('rev-parse', 'master')) -ceq $merge -and -not (Git @('tag', '--list'))) '收尾一次合入、重试幂等、不创建标签'
    Fail-Unchanged 'Update' (Ready $task $base -Closeout)
    Pass '收尾合并前回退/新SHA复验；合并后精确双亲恢复；幂等与scope隔离'

    $inspect = Invoke-Workflow 'Inspect'
    Assert ($inspect.portableProofs.Count -eq 1 -and $inspect.portableProofs[0].gitVerified -and $inspect.portableProofs[0].evidence[0].originalAvailable) '分层证明与原件可用'
    [IO.File]::Delete($closeEvidence)
    $inspect = Invoke-Workflow 'Inspect'; $runtimeTask = @($inspect.runtimeTasks | Where-Object taskId -CEQ t03)[0]
    Assert ($runtimeTask.evidenceAvailability[0].originalAvailable -and -not $runtimeTask.closeout.evidenceAvailability[0].originalAvailable -and $runtimeTask.closeout.deliveryProof.status -ceq 'integrated') '收尾缺原件实时降级，主验收原件不受影响'
    [IO.File]::WriteAllBytes($closeEvidence, $closeEvidenceBytes)
    [IO.File]::Delete($task.checks[0].evidencePath)
    $inspect = Invoke-Workflow 'Inspect'
    Assert (-not $inspect.portableProofs[0].evidence[0].originalAvailable -and $inspect.portableProofs[0].gitVerified) '缺原件不抹去历史但不能复查原日志'
    $stateText = Snapshot
    [IO.File]::Move($script:StatePath, "$($script:StatePath).saved")
    $inspect = Invoke-Workflow 'Inspect'
    Assert ($inspect.localStatus -ceq 'runtime-absent-ownership-unknown' -and $inspect.portableProofs[0].gitVerified -and -not [IO.File]::Exists($script:StatePath)) '缺runtime不推断无人执行、不初始化'
    Write-Text $script:StatePath '{"schemaVersion":2,"tasks":"坏数据"}'
    $inspect = Invoke-Workflow 'Inspect'; Assert ($inspect.localStatus -ceq 'runtime-invalid') '坏runtime保留'
    Write-Text $script:StatePath $stateText; [IO.File]::Delete("$($script:StatePath).saved")
    Fail-Unchanged 'Release' (Identity $task)
    $null = Git @('worktree', 'remove', $tree); Fail-Unchanged 'Release' (Identity $task)
    $null = Git @('branch', '-d', $branch); Fail-Unchanged 'Release' (Identity $task)
    # 只移除已知、自建夹具，绝不递归处理其他目录。
    [IO.File]::Delete((Join-Path $script:RunRoot '私有夹具/内容.txt')); [IO.Directory]::Delete((Join-Path $script:RunRoot '私有夹具'))
    $target = Join-Path $script:RunRoot '链接目标'; Write-Text (Join-Path $target '不可误删.txt') '保留目标'
    Make-DirectoryLink (Join-Path $script:RunRoot '私有夹具') $target
    Fail-Unchanged 'Release' (Identity $task)
    [IO.Directory]::Delete((Join-Path $script:RunRoot '私有夹具'))
    Assert ([IO.File]::Exists((Join-Path $target '不可误删.txt'))) '链接目标原文保留'
    $released = (Invoke-Workflow 'Release' (Identity $task)).task
    Assert ($released.stage -ceq 'released' -and $released.cleanupReceipt.verified) '清理回执在Release实际生成'
    $state = Snapshot | ConvertFrom-Json -AsHashtable
    foreach ($key in $original.Keys) { Assert ((Canonical $state.tasks.t03[$key]) -ceq (Canonical $original[$key])) '收尾释放后主验收仍保持' }
    $null = Git @('worktree', 'add', '-b', 'codex/xutils-workflow-reused', $tree, 'master')
    $reuse = $request.Clone(); $reuse.Remove('protocolVersion'); $reuse.Remove('closeout'); $reuse.branch = 'codex/xutils-workflow-reused'; $reuse.taskId = 'reused'; $reuse.tool = 'other'
    $null = Invoke-Workflow 'Claim' $reuse
    $inspect = Invoke-Workflow 'Inspect'
    $old = @($inspect.runtimeTasks | Where-Object taskId -CEQ t03)[0]
    Assert ($old.localCleanup.worktrees[0].reusedByOtherTask -and $old.localCleanup.worktrees[0].classification -ceq 'reused-by-other-task' -and $old.localCleanup.verified) '路径复用归属其他任务，不误删；清理结论实时可核实'
    $null = Invoke-Workflow 'Release' (Identity $task)
    Pass '缺runtime/坏runtime/缺原件分层；清理中断逐项拒绝；最终释放与路径复用'
    $sentinel = Join-Path $script:RunRoot '只读哨兵.txt'; Write-Text $sentinel '原文不能被Git输出选项覆盖'
    foreach ($value in @(@{ value = "--output=$sentinel" }, @{ value = @() }, @{ value = @{ invalid = '对象' } })) {
        $evil = $proof | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
        $evil.mergeCommit = $value.value
        $evilText = $evil | ConvertTo-Json -Depth 30
        Write-Text (Join-Path $script:Repo 'docs/workflow/batches/evil.md') (Card "<!-- xutils-evidence:begin -->`n$evilText`n<!-- xutils-evidence:end -->")
        $null = Commit $script:Repo '恶意摘要只读负例'
        $stateBefore = Snapshot; $inspect = Invoke-Workflow 'Inspect'
        Assert (([IO.File]::ReadAllText($sentinel)) -ceq '原文不能被Git输出选项覆盖' -and (Snapshot) -ceq $stateBefore) '恶意摘要不能把Inspect变为Git写文件动作'
        Assert (@($inspect.portableProofs | Where-Object { $_.Contains('error') }).Count -eq 1) '错误类型或选项SHA明确不可核实'
    }
    Pass '恶意摘要Git选项/空数组/对象拒绝且只读哨兵原文保持'
    $summary = @{ passed = $script:Passed.ToArray(); count = $script:Passed.Count; fixtureRoot = $script:RunRoot; productRepositoriesTouched = $false }
    Write-Text (Join-Path $script:RunRoot 'summary.json') ($summary | ConvertTo-Json -Depth 10)
    $summary | ConvertTo-Json -Depth 10; exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.ToString()); [Console]::Error.WriteLine("测试现场保留：$script:RunRoot"); exit 1
}
