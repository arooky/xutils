# 新协议扩展；仅由 agent-workflow.ps1 加载，不独立执行。
function Assert-NoLinks { param([string]$Path)
    $cursor = Full-Path $Path
    while ($cursor) {
        $item = Get-Item -LiteralPath $cursor -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "路径链包含链接，保留现场：$Path" }
        $parent = [IO.Path]::GetDirectoryName($cursor)
        if ($parent -ceq $cursor) { break }; $cursor = $parent
    }
}
function Get-Region { param([string]$Text, [string]$Id)
    $open = $null; $seen = @{}
    foreach ($marker in [regex]::Matches($Text, '<!-- xutils-task:([^\s:<>]+):(begin|end) -->')) {
        $markerId = $marker.Groups[1].Value; $kind = $marker.Groups[2].Value
        if ($kind -ceq 'begin') {
            if ($null -ne $open -or $seen.ContainsKey($markerId)) { throw '任务区域不能嵌套或重复。' }
            $open = $markerId; $seen[$markerId] = $true
        } else {
            if ($null -eq $open -or $open -cne $markerId) { throw '任务区域不能交叉或缺失起点。' }
            $open = $null
        }
    }
    if ($null -ne $open) { throw '任务区域缺少终点。' }
    $begin = "<!-- xutils-task:$($Id):begin -->"; $end = "<!-- xutils-task:$($Id):end -->"
    $a = $Text.IndexOf($begin, [StringComparison]::Ordinal); $b = $Text.IndexOf($end, [StringComparison]::Ordinal)
    if ($a -lt 0 -or $b -lt $a -or $Text.IndexOf($begin, $a + $begin.Length, [StringComparison]::Ordinal) -ge 0 -or $Text.IndexOf($end, $b + $end.Length, [StringComparison]::Ordinal) -ge 0) { throw "本任务区域缺失、重复或次序错误：$Id" }
    $inside = $Text.Substring($a + $begin.Length, $b - $a - $begin.Length)
    if ($inside.Contains('<!-- xutils-task:')) { throw '本任务区域不能嵌套其他任务区域。' }
    return @{ before = $Text.Substring(0, $a + $begin.Length); inside = $inside; after = $Text.Substring($b) }
}
function Read-StrictBlob { param([string]$Commit, [string]$Path)
    # 用原始字节并严格解码，避免无效 UTF-8 被替换后错误判定区域外字节相同。
    $start = [Diagnostics.ProcessStartInfo]::new('git'); $start.WorkingDirectory = $script:Root
    $start.UseShellExecute = $false; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true; $start.CreateNoWindow = $true
    foreach ($arg in @('show', "$Commit`:$Path")) { $start.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($start); $bytes = [IO.MemoryStream]::new()
    try {
        $errorText = $process.StandardError.ReadToEndAsync(); $process.StandardOutput.BaseStream.CopyTo($bytes); $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "记录 blob 无法读取：$($errorText.GetAwaiter().GetResult())" }
        return [Text.UTF8Encoding]::new($false, $true).GetString($bytes.ToArray())
    } finally { $process.Dispose(); $bytes.Dispose() }
}
function Hash-Text { param([string]$Text)
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($script:Utf8.GetBytes($Text))).ToLowerInvariant()
}
function Freeze-CheckEvidence { param($Task)
    foreach ($check in $Task.checks) {
        $path = Full-Path $check.evidencePath; Assert-NoLinks $path
        $runs = (Full-Path (Join-Path $script:Runtime 'runs')) + [IO.Path]::DirectorySeparatorChar
        $comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
        if (-not $path.StartsWith($runs, $comparison)) { throw '新协议证据必须位于 common dir 的 xutils-workflow/runs/。' }
        $check.evidenceRef = [IO.Path]::GetRelativePath($script:Runtime, $path).Replace('\', '/')
        $check.evidenceHash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
function Assert-FrozenEvidence { param($Task)
    foreach ($check in $Task.checks) {
        Assert-NoLinks $check.evidencePath
        if ((Get-FileHash -LiteralPath $check.evidencePath -Algorithm SHA256).Hash.ToLowerInvariant() -cne $check.evidenceHash) { throw '已验收日志内容发生变化，不能集成。' }
    }
}
function Get-EvidenceAvailability { param($Task)
    if (-not $Task.Contains('checks')) { return @() }
    return @(foreach ($check in $Task.checks) {
        $present = $false
        try {
            Assert-NoLinks $check.evidencePath
            $present = [IO.File]::Exists($check.evidencePath)
            if ($present -and $check.Contains('evidenceHash')) { $present = (Get-FileHash -LiteralPath $check.evidencePath -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $check.evidenceHash }
        } catch { $present = $false }
        @{ id = $check.id; originalAvailable = $present }
    })
}
function New-CloseoutPlan { param($Request, [string]$Tree, [string]$BatchId, [string]$TaskId)
    if ($Request -isnot [System.Collections.IDictionary]) { throw '新协议必须提供 closeout 对象。' }
    Validate-RequiredChecks $Request.requiredChecks
    if ($Request.records -isnot [array] -or $Request.records.Count -lt 1 -or $Request.records.Count -gt 3) { throw 'closeout.records 必须为本批卡及可选 baseline 精确区域。' }
    $seen = @{}; $recordPath = "docs/workflow/batches/$BatchId.md"
    foreach ($record in $Request.records) {
        $path = Require-Text $record 'path'; $region = Require-Text $record 'region'
        if ($path -cnotin @($recordPath, 'docs/workflow/baseline.md', 'docs/workflow/batches/20261130-maintenance-phase.md') -or $region -cne $TaskId -or $seen.ContainsKey($path)) { throw '收尾记录路径或本任务区域无效。' }
        $seen[$path] = $true; $absolute = Join-Path $Tree $path; Assert-NoLinks $absolute
        $null = Get-Region (Read-StrictBlob (Resolve-Commit "refs/heads/$($script:Request.branch)") $path) $TaskId
    }
    if (-not $seen.ContainsKey($recordPath)) { throw '收尾必须包含本批任务卡区域。' }
    if ($Request.cleanupResources -isnot [array]) { throw 'cleanupResources 必须为精确资源数组，可为空。' }
    $resources = @(); $paths = @{}
    foreach ($resource in $Request.cleanupResources) {
        $path = Full-Path (Require-Text $resource 'path'); Assert-NoLinks $path
        if ($path.IndexOfAny([char[]]'*?') -ge 0 -or (Same-Path $path ([IO.Path]::GetPathRoot($path))) -or (Same-Path $path $script:Root) -or (Same-Path $path $script:Common) -or $paths.ContainsKey($path)) { throw '清理资源必须是非根、唯一的精确路径。' }
        $paths[$path] = $true; $disposition = Require-Text $resource 'disposition'
        if ($disposition -cnotin @('remove', 'retain')) { throw '资源 disposition 必须为 remove 或 retain。' }
        $entry = @{ path = $path; disposition = $disposition }
        if ($disposition -ceq 'retain') { $entry.reason = Require-Text $resource 'reason' }
        $resources += $entry
    }
    return @{ requiredChecks = $Request.requiredChecks; records = $Request.records; cleanupResources = $resources; stage = 'claimed'; pending = $null }
}
function Get-EvidenceSummary { param($Task)
    if (-not $Task.Contains('protocolVersion') -or $Task.protocolVersion -ne 2 -or $Task.stage -cnotin @('integrated', 'released')) { throw '机器摘要要求新协议主交付已经集成。' }
    $delivery = Get-DeliveryState $Task
    if ($delivery.status -cne 'integrated' -or $delivery.mergeCommit -cne $Task.mergeCommit) { throw '主交付 Git 证明不符。' }
    $checks = @(foreach ($check in $Task.checks) {
        @{ id = $check.id; sha = $check.sha; platform = $check.platform; status = $check.status; exitCode = $check.exitCode; evidenceRef = $check.evidenceRef; evidenceHash = $check.evidenceHash; commandHash = (Hash-Text $check.command) }
    })
    return @{ schemaVersion = 1; taskId = $Task.taskId; kind = $Task.kind; tool = $Task.tool; targetVersion = $Task.targetVersion; tag = $(if ($Task.kind -ceq 'product') { "$($Task.tool)-v$($Task.targetVersion)" } else { $null }); tagCommit = $delivery.tagCommit; acceptedSha = $Task.acceptedSha; baseMaster = $Task.baseMaster; mergeCommit = $Task.mergeCommit; checks = $checks; review = @{ sha = $Task.review.sha; reviewer = $Task.review.reviewer; mode = $Task.review.mode; summaryHash = (Hash-Text $Task.review.summary) } }
}
function Canonical-Json { param($Value)
    if ($Value -is [System.Collections.IDictionary]) {
        $parts = @(foreach ($key in @($Value.Keys | Sort-Object -CaseSensitive)) { ($key | ConvertTo-Json -Compress) + ':' + (Canonical-Json $Value[$key]) }); return '{' + ($parts -join ',') + '}'
    }
    if ($Value -is [array]) { return '[' + (@(foreach ($item in $Value) { Canonical-Json $item }) -join ',') + ']' }
    return ConvertTo-Json -InputObject $Value -Compress -Depth 30
}
function Read-EvidenceBlock { param([string]$Text)
    $pattern = '(?s)<!-- xutils-evidence:begin -->\s*(.*?)\s*<!-- xutils-evidence:end -->'
    $matches = [regex]::Matches($Text, $pattern)
    if ($matches.Count -ne 1) { throw '任务区域必须包含一个机器验收摘要。' }
    $value = $matches[0].Groups[1].Value | ConvertFrom-Json -AsHashtable
    if ($value -isnot [System.Collections.IDictionary]) { throw '机器摘要必须为 JSON 对象。' }
    return $value
}
function Assert-CloseoutScope { param($ScopeTask)
    $original = $script:State.tasks[$ScopeTask.taskId]
    if ($ScopeTask.baseMaster -cne (Resolve-Commit 'refs/heads/master') -and (Get-DeliveryState $ScopeTask).status -ceq 'not-merged') { throw '收尾必须相对本次实际 master 重新验收。' }
    if (-not (Is-Ancestor $original.mergeCommit $ScopeTask.baseMaster)) { throw '收尾基线必须包含主交付。' }
    $changed = @((Git-Text @('diff', '--name-only', '--no-renames', '-z', $ScopeTask.baseMaster, $ScopeTask.acceptedSha)).Split([char]0) | Where-Object { $_ })
    if ($changed.Count -eq 0) { throw '收尾没有记录变更。' }
    foreach ($path in $changed) {
        $matches = @($original.closeout.records | Where-Object { $_.path -ceq $path })
        if ($matches.Count -ne 1) { throw "收尾越界路径：$path" }
        foreach ($commit in @($ScopeTask.baseMaster, $ScopeTask.acceptedSha)) {
            $mode = Git-Text @('ls-tree', $commit, '--', $path)
            if ($mode -cnotmatch '^100644 blob ') { throw '收尾记录必须是普通非可执行文件，不能增删或变为链接。' }
        }
        $before = Get-Region (Read-StrictBlob $ScopeTask.baseMaster $path) $ScopeTask.taskId
        $after = Get-Region (Read-StrictBlob $ScopeTask.acceptedSha $path) $ScopeTask.taskId
        if ($before.before -cne $after.before -or $before.after -cne $after.after) { throw '收尾修改了本任务区域外的字节。' }
        if ($after.inside -match '(?i)"?(?:complete|cleanup|released?|mergeSHA)"?\s*[:=]\s*(?:true|"?完成|"?[0-9a-f]{40})') { throw '收尾不能预填自身未来合入或清理完成状态。' }
    }
    $card = "docs/workflow/batches/$($original.batchId).md"
    $region = Get-Region (Read-StrictBlob $ScopeTask.acceptedSha $card) $ScopeTask.taskId
    $summary = Read-EvidenceBlock $region.inside
    if ((Canonical-Json $summary) -cne (Canonical-Json (Get-EvidenceSummary $original))) { throw '机器摘要与已验收运行态/Git 不符。' }
}
function Get-ScopeTask { param($Task)
    $view = @{ taskId = $Task.taskId; tool = $Task.tool; owner = $Task.owner; kind = 'workflow'; branch = $Task.branch; worktree = $Task.worktree; coordinatorWorktree = $Task.coordinatorWorktree; scope = 'closeout' }
    foreach ($key in $Task.closeout.Keys) { $view[$key] = $Task.closeout[$key] }
    return $view
}
function Save-TaskState { param($Task)
    if ($Task.Contains('scope') -and $Task.scope -ceq 'closeout') {
        $package = @{}
        foreach ($key in $Task.Keys) { if ($key -cnotin @('scope', 'taskId', 'tool', 'owner', 'kind', 'branch', 'worktree', 'coordinatorWorktree')) { $package[$key] = $Task[$key] } }
        $script:State.tasks[$Task.taskId].closeout = $package
    }
    Save-State
}
function Invoke-CloseoutAction { param($Task)
    if (-not $Task.Contains('protocolVersion') -or $Task.protocolVersion -ne 2 -or $Task.stage -cne 'integrated' -or (Get-DeliveryState $Task).status -cne 'integrated' -or $null -ne $Task.pending) { throw 'closeout 要求新协议主交付已经完成集成且无 pending。' }
    $view = Get-ScopeTask $Task
    switch ($Action) {
        'Update' {
            if ($view.stage -cin @('integrating', 'integrated')) { throw '收尾已经开始集成，不能替换验收。' }
            $stage = Require-Text $script:Request 'stage'
            if ($stage -cnotin @('developing', 'validating', 'ready', 'blocked')) { throw '收尾 Update 阶段无效。' }
            $candidate = $view | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
            foreach ($key in @('baseMaster', 'acceptedSha', 'review', 'checks', 'reason')) { if ($script:Request.Contains($key)) { $candidate[$key] = $script:Request[$key] } }
            $candidate.stage = $stage
            if ($stage -ceq 'ready') {
                if ($candidate.Contains('recoveryHistory')) {
                    foreach ($key in @('baseMaster', 'acceptedSha', 'review', 'checks')) { if (-not $script:Request.Contains($key)) { throw '收尾回退后必须显式重新提交全部验收。' } }
                    if (@($candidate.recoveryHistory | Where-Object { $_.acceptedSha -ceq $candidate.acceptedSha }).Count -gt 0) { throw '收尾回退后必须使用新 SHA。' }
                }
                Validate-Gates $candidate; Assert-TaskTree $candidate; Assert-CloseoutScope $candidate; Freeze-CheckEvidence $candidate
            }
            Save-TaskState $candidate
            return @{ task = $Task; closeout = $candidate }
        }
        'Integrate' { return Invoke-Integration $view }
        'Recover' {
            foreach ($key in @('resume', 'resetUnmerged')) { if ($script:Request.Contains($key) -and $script:Request[$key] -isnot [bool]) { throw "$key 必须为 JSON 布尔值。" } }
            if ($script:Request.Contains('newOwner')) { throw '接管身份请使用主 scope Recover，不在收尾局部更换身份。' }
            $resume = $script:Request.Contains('resume') -and $script:Request.resume
            $reset = $script:Request.Contains('resetUnmerged') -and $script:Request.resetUnmerged
            if ($resume -and $reset) { throw 'resume 与 resetUnmerged 互斥。' }
            $delivery = Get-DeliveryState $view
            if ($reset) { Reset-Unmerged $view $delivery (Require-Text $script:Request 'reason'); Save-TaskState $view }
            if ($resume) { return Invoke-Integration $view }
            return @{ task = $Task; closeout = $view; delivery = $delivery }
        }
        default { throw 'scope=closeout 仅支持 Update/Integrate/Recover。' }
    }
}
function Get-LocalCleanup { param($Task)
    $trees = @(Get-Worktrees); $resources = @()
    foreach ($path in @($Task.worktree, $Task.coordinatorWorktree) | Select-Object -Unique) {
        $others = @($script:InspectionTasks | Where-Object { $_.taskId -cne $Task.taskId -and $_.stage -cne 'released' -and ((Same-Path $_.worktree $path) -or (Same-Path $_.coordinatorWorktree $path)) })
        $attributed = $false
        if ($others.Count -eq 1 -and $others[0].branch -cne $Task.branch) {
            try { $null = Get-RegisteredTree $path $others[0].branch; Assert-NoLinks $path; $attributed = $true } catch {}
        }
        $linked = $false; try { Assert-NoLinks $path } catch { $linked = $true }
        $resources += @{ path = $path; registered = @($trees | Where-Object { Same-Path $_.path $path }).Count -gt 0; exists = Test-Path -LiteralPath $path; linked = $linked; reusedByOtherTask = $others.Count -gt 0; attributedToOtherTask = $attributed; classification = $(if ($attributed) { 'reused-by-other-task' } elseif ($linked) { 'linked-path-unknown' } elseif ((Test-Path -LiteralPath $path) -or @($trees | Where-Object { Same-Path $_.path $path }).Count -gt 0) { 'local-residue' } else { 'absent' }) }
    }
    $branch = Invoke-Git -Arguments @('show-ref', '--verify', '--quiet', "refs/heads/$($Task.branch)") -AllowFailure
    $declared = @()
    if ($Task.Contains('protocolVersion') -and $Task.protocolVersion -eq 2) {
        $declared = @(foreach ($resource in $Task.closeout.cleanupResources) {
            $linked = $false; try { Assert-NoLinks $resource.path } catch { $linked = $true }
            $reused = @($script:InspectionTasks | Where-Object { $_.taskId -cne $Task.taskId -and $_.stage -cne 'released' -and ((Same-Path $_.worktree $resource.path) -or (Same-Path $_.coordinatorWorktree $resource.path)) }).Count -gt 0
            @{ path = $resource.path; disposition = $resource.disposition; exists = Test-Path -LiteralPath $resource.path; linked = $linked; reusedByOtherTask = $reused; retainedReason = $(if ($resource.Contains('reason')) { $resource.reason } else { $null }) }
        })
    }
    $clean = $branch.code -ne 0 -and @($resources | Where-Object { $_.linked -or (-not $_.attributedToOtherTask -and ($_.registered -or $_.exists -or $_.reusedByOtherTask)) }).Count -eq 0 -and @($declared | Where-Object { $_.linked -or $_.reusedByOtherTask -or ($_.disposition -ceq 'remove' -and $_.exists) }).Count -eq 0
    return @{ worktrees = $resources; branchExists = $branch.code -eq 0; resources = $declared; verified = $clean; status = $(if ($clean) { 'local-cleanup-verified' } else { 'local-residue-or-unknown' }) }
}
function Assert-ReleaseCleanup { param($Task)
    $script:InspectionTasks = @($script:State.tasks.Values)
    $cleanup = Get-LocalCleanup $Task
    if ($cleanup.branchExists -or @($cleanup.worktrees | Where-Object { $_.linked -or (-not $_.attributedToOtherTask -and ($_.registered -or $_.exists -or $_.reusedByOtherTask)) }).Count -gt 0) { throw '新协议 Release 前必须清理本任务登记工作树、分支和磁盘路径；复用路径需先核实，不能误删。' }
    foreach ($resource in $cleanup.resources) {
        if ($resource.linked -or $resource.reusedByOtherTask -or ($resource.disposition -ceq 'remove' -and $resource.exists)) { throw '声明清理资源尚未完成或已复用/成为链接，保留现场。' }
    }
    $cleanup.verified = $true; return $cleanup
}
function Assert-PortableSummary { param($Summary)
    if ($Summary -isnot [System.Collections.IDictionary]) { throw '摘要必须为对象。' }
    $keys = @('schemaVersion', 'taskId', 'kind', 'tool', 'targetVersion', 'tag', 'tagCommit', 'acceptedSha', 'baseMaster', 'mergeCommit', 'checks', 'review')
    if ($Summary.Count -ne $keys.Count -or @($Summary.Keys | Where-Object { $_ -cnotin $keys }).Count -gt 0 -or ($Summary.schemaVersion -isnot [int] -and $Summary.schemaVersion -isnot [long]) -or $Summary.schemaVersion -ne 1) { throw '摘要 schema 不受支持。' }
    $null = Require-Id $Summary 'taskId'; $null = Require-Id $Summary 'tool'
    $kind = Require-Text $Summary 'kind'
    if ($kind -cnotin @('workflow', 'product')) { throw '摘要 kind 无效。' }
    foreach ($key in @('acceptedSha', 'baseMaster', 'mergeCommit')) {
        if ((Require-Text $Summary $key) -cnotmatch '^(?:[0-9a-f]{40}|[0-9a-f]{64})$') { throw '摘要 SHA 必须为完整十六进制提交。' }
    }
    if ($kind -ceq 'product') {
        if ((Require-Text $Summary 'targetVersion') -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$' -or $Summary.tool -cnotmatch '^[a-z][a-z0-9]*$' -or (Require-Text $Summary 'tag') -cne "$($Summary.tool)-v$($Summary.targetVersion)" -or (Require-Text $Summary 'tagCommit') -cne $Summary.mergeCommit) { throw '摘要产品身份/标签无效。' }
    } elseif ($null -ne $Summary.targetVersion -or $null -ne $Summary.tag -or $null -ne $Summary.tagCommit) { throw '流程摘要不能声明产品标签。' }
    if ($Summary.checks -isnot [array] -or $Summary.checks.Count -lt 1) { throw '摘要 checks 缺失。' }
    $ids = @{}
    foreach ($check in $Summary.checks) {
        $checkKeys = @('id', 'sha', 'platform', 'status', 'exitCode', 'evidenceRef', 'evidenceHash', 'commandHash')
        if ($check -isnot [System.Collections.IDictionary] -or $check.Count -ne $checkKeys.Count -or @($check.Keys | Where-Object { $_ -cnotin $checkKeys }).Count -gt 0) { throw '摘要门禁 schema 无效。' }
        $id = Require-Id $check 'id'
        if ($ids.ContainsKey($id)) { throw '摘要门禁重复。' }; $ids[$id] = $true
        $null = Require-Text $check 'platform'
        if ((Require-Text $check 'sha') -cne $Summary.acceptedSha -or (Require-Text $check 'status') -cne 'passed' -or ($check.exitCode -isnot [int] -and $check.exitCode -isnot [long]) -or $check.exitCode -ne 0) { throw '摘要门禁结果无效。' }
        foreach ($key in @('evidenceHash', 'commandHash')) { if ((Require-Text $check $key) -cnotmatch '^[0-9a-f]{64}$') { throw '摘要 hash 无效。' } }
        $relative = Require-Text $check 'evidenceRef'
        if (-not $relative.StartsWith('runs/', [StringComparison]::Ordinal) -or $relative -match '[\\\x00-\x1f:]' -or @($relative.Split('/') | Where-Object { $_ -cin @('', '.', '..') }).Count -gt 0) { throw '摘要证据标识无效。' }
    }
    $reviewKeys = @('sha', 'reviewer', 'mode', 'summaryHash'); $review = $Summary.review
    if ($review -isnot [System.Collections.IDictionary] -or $review.Count -ne $reviewKeys.Count -or @($review.Keys | Where-Object { $_ -cnotin $reviewKeys }).Count -gt 0) { throw '摘要 review schema 无效。' }
    $null = Require-Text $review 'reviewer'
    if ((Require-Text $review 'sha') -cne $Summary.acceptedSha -or (Require-Text $review 'mode') -cnotin @('independent', 'self-review') -or (Require-Text $review 'summaryHash') -cnotmatch '^[0-9a-f]{64}$') { throw '摘要复核无效。' }
}
function Get-PortableProofs { param([string]$Commit)
    $proofs = @()
    foreach ($path in @((Git-Text @('ls-tree', '-r', '--name-only', $Commit, '--', 'docs/workflow/batches')).Split("`n") | Where-Object { $_.EndsWith('.md') })) {
        $text = Read-Blob $Commit $path
        foreach ($match in [regex]::Matches($text, '(?s)<!-- xutils-evidence:begin -->\s*(.*?)\s*<!-- xutils-evidence:end -->')) {
            try {
                $summary = $match.Groups[1].Value | ConvertFrom-Json -AsHashtable
                Assert-PortableSummary $summary
                $region = Get-Region $text $summary.taskId
                if ((Canonical-Json (Read-EvidenceBlock $region.inside)) -cne (Canonical-Json $summary)) { throw '摘要不在自己的顶层区域。' }
                $parents = (Git-Text @('show', '-s', '--format=%P', '--end-of-options', $summary.mergeCommit)).Split(' ')
                $valid = $parents.Count -eq 2 -and $parents[0] -ceq $summary.baseMaster -and $parents[1] -ceq $summary.acceptedSha -and (Is-Ancestor $summary.mergeCommit (Resolve-Commit 'master'))
                if ($summary.kind -ceq 'product') { $valid = $valid -and $summary.tag -ceq "$($summary.tool)-v$($summary.targetVersion)" -and (Git-Text @('cat-file', '-t', "refs/tags/$($summary.tag)")) -ceq 'tag' -and (Resolve-Commit "refs/tags/$($summary.tag)") -ceq $summary.mergeCommit -and $summary.tagCommit -ceq $summary.mergeCommit }
                $available = @(); foreach ($check in $summary.checks) {
                    $relative = $check.evidenceRef
                    $safe = $relative -is [string] -and $relative.StartsWith('runs/', [StringComparison]::Ordinal) -and $relative -notmatch '[\\\x00-\x1f:]' -and @($relative.Split('/') | Where-Object { $_ -cin @('', '.', '..') }).Count -eq 0
                    $present = $false
                    if ($safe) { $evidence = Join-Path $script:Runtime $relative; try { Assert-NoLinks $evidence; $present = [IO.File]::Exists($evidence) -and (Get-FileHash -LiteralPath $evidence -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $check.evidenceHash } catch {} }
                    $available += @{ id = $check.id; originalAvailable = $present }
                }
                $proofs += @{ path = $path; summary = $summary; gitVerified = $valid; evidence = $available; note = '摘要是验收历史；缺原件不能复查原日志，本机清理另查 runtime。' }
            } catch { $proofs += @{ path = $path; error = '机器摘要或 Git 证明无法核实。' } }
        }
    }
    return $proofs
}
