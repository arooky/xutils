#requires -Version 7.0
<#!
.SYNOPSIS
读取交付事实，或协调同一 Git 仓库内的任务认领和本地集成。
.DESCRIPTION
Inspect 只读取仓库状态。写操作需要显式传入请求参数。
#>
[CmdletBinding()]
param(
    [ValidateSet('Inspect', 'Claim', 'Update', 'Release', 'Integrate', 'Recover', 'EvidenceSummary', 'SetProtocolPolicy')]
    [string]$Action = 'Inspect',
    [string]$RepoRoot = '.',
    [string]$Ref = 'master',
    [string]$RequestPath,
    [AllowEmptyString()][string]$InspectScope = 'full',
    [AllowEmptyString()][string]$TaskId,
    [switch]$ActiveOnly,
    [ValidateRange(0, 300)][int]$LockTimeoutSeconds = 30
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:Utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $script:Utf8
$OutputEncoding = $script:Utf8
$script:ReadOnlyGitCache = $null
$script:MergeIndexMaster = $null
$script:MergeIndex = @{}

. (Join-Path $PSScriptRoot 'agent-workflow-closeout.ps1')

function Invoke-Git {
    param([string[]]$Arguments, [string]$At = $script:Root, [switch]$AllowFailure)
    $cacheKey = $At + [char]0 + ($Arguments -join [char]0)
    if ($null -ne $script:ReadOnlyGitCache -and $script:ReadOnlyGitCache.ContainsKey($cacheKey)) { return $script:ReadOnlyGitCache[$cacheKey] }
    $start = [Diagnostics.ProcessStartInfo]::new('git')
    $start.WorkingDirectory = $At
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $script:Utf8
    $start.StandardErrorEncoding = $script:Utf8
    # 只读 status 不更新索引的 stat 缓存；不修改用户全局配置。
    $start.Environment['GIT_OPTIONAL_LOCKS'] = '0'
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $result = @{ code = $process.ExitCode; stdout = $stdout.GetAwaiter().GetResult(); stderr = $stderr.GetAwaiter().GetResult() }
        if ($result.code -ne 0 -and -not $AllowFailure) {
            throw "Git 失败（$($result.code)）：git $($Arguments -join ' ')`n$($result.stderr.Trim())"
        }
        if ($null -ne $script:ReadOnlyGitCache -and $result.code -eq 0) { $script:ReadOnlyGitCache[$cacheKey] = $result }
        return $result
    } finally { $process.Dispose() }
}

function Git-Text { param([string[]]$Arguments, [string]$At = $script:Root)
    return (Invoke-Git -Arguments $Arguments -At $At).stdout.TrimEnd("`r", "`n")
}
function Resolve-Commit { param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value) -or $Value.StartsWith('-')) { throw '提交引用为空或以 - 开头。' }
    return Git-Text @('rev-parse', '--verify', '--end-of-options', "$Value`^{commit}")
}
function Full-Path { param([string]$Value)
    if (-not [IO.Path]::IsPathFullyQualified($Value)) { throw "必须使用绝对路径：$Value" }
    return [IO.Path]::GetFullPath($Value).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
}
function Same-Path { param([string]$Left, [string]$Right)
    $comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    return [string]::Equals((Full-Path $Left), (Full-Path $Right), $comparison)
}
function Require-Text { param([System.Collections.IDictionary]$Object, [string]$Name)
    if (-not $Object.Contains($Name) -or $Object[$Name] -isnot [string] -or [string]::IsNullOrWhiteSpace($Object[$Name])) { throw "缺少非空字符串：$Name" }
    return [string]$Object[$Name]
}
function Require-Id { param([System.Collections.IDictionary]$Object, [string]$Name)
    $value = Require-Text $Object $Name
    if ($value -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,99}$') { throw "$Name 只能使用字母、数字、点、下划线、连字符，长度不超过 100。" }
    return $value
}
function Get-Worktrees {
    $rows = [Collections.Generic.List[object]]::new()
    $current = $null
    foreach ($part in (Git-Text @('worktree', 'list', '--porcelain', '-z')).Split([char]0)) {
        if ($part.StartsWith('worktree ')) {
            if ($null -ne $current) { $rows.Add($current) }
            $current = @{ path = $part.Substring(9); branch = $null; head = $null; locked = $false }
        } elseif ($null -ne $current) {
            if ($part.StartsWith('branch ')) { $current.branch = $part.Substring(7) }
            elseif ($part.StartsWith('HEAD ')) { $current.head = $part.Substring(5) }
            elseif ($part.StartsWith('locked')) { $current.locked = $true }
        }
    }
    if ($null -ne $current) { $rows.Add($current) }
    return $rows.ToArray()
}
function Get-RegisteredTree { param([string]$Path, [string]$Branch)
    $wanted = Full-Path $Path
    $found = @(Get-Worktrees | Where-Object { (Same-Path $_.path $wanted) -and $_.branch -ceq "refs/heads/$Branch" })
    if ($found.Count -ne 1 -or -not (Test-Path -LiteralPath (Join-Path $wanted '.git'))) { throw "工作树未登记或分支不符：$wanted ($Branch)" }
    $actual = Git-Text -Arguments @('rev-parse', '--show-toplevel') -At $wanted
    if (-not (Same-Path $actual $wanted)) { throw "目录不是工作树根：$wanted" }
    $common = Git-Text -Arguments @('rev-parse', '--path-format=absolute', '--git-common-dir') -At $wanted
    if (-not (Same-Path $common $script:Common)) { throw '工作树属于另一 Git 仓库。' }
    return $found[0]
}
function Assert-TaskRecord { param([string]$Record, [string]$Coordinator, [string]$BatchId)
    $expected = Join-Path $Coordinator "docs/workflow/batches/$BatchId.md"
    if (-not (Same-Path $Record $expected)) { throw 'taskRecord 必须是协调工作树内 docs/workflow/batches/<batchId>.md。' }
    if (-not [IO.File]::Exists($Record)) { throw '必须先写入持久任务记录，再认领。' }
    $item = Get-Item -LiteralPath $Record -Force
    while ($null -ne $item) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw '任务记录及其目录不能通过链接指向其他位置。' }
        if (Same-Path $item.FullName $Coordinator) { return }
        $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }
    }
    throw '无法确认任务记录的目录边界。'
}
function Get-MasterTree {
    $found = @(Get-Worktrees | Where-Object { $_.branch -ceq 'refs/heads/master' })
    if ($found.Count -ne 1) { throw '必须有且只有一个实际检出 master 的主工作树。' }
    return Get-RegisteredTree $found[0].path 'master'
}
function Assert-Clean { param([string]$Path)
    if (-not [string]::IsNullOrWhiteSpace((Git-Text -Arguments @('status', '--porcelain=v1', '--untracked-files=all') -At $Path))) { throw "工作树不干净，保留全部内容：$Path" }
    foreach ($marker in @('MERGE_HEAD', 'CHERRY_PICK_HEAD', 'REVERT_HEAD', 'rebase-merge', 'rebase-apply')) {
        $markerPath = Git-Text -Arguments @('rev-parse', '--path-format=absolute', '--git-path', $marker) -At $Path
        if (Test-Path -LiteralPath $markerPath) { throw "工作树有未完成 Git 操作：$marker" }
    }
}
function Is-Ancestor { param([string]$Ancestor, [string]$Descendant)
    $result = Invoke-Git -Arguments @('merge-base', '--is-ancestor', $Ancestor, $Descendant) -AllowFailure
    if ($result.code -gt 1) { throw "无法核实祖先关系：$($result.stderr)" }
    return $result.code -eq 0
}
function Read-Blob { param([string]$Commit, [string]$Path)
    return (Invoke-Git -Arguments @('show', "$Commit`:$Path")).stdout
}
function Get-VersionTools { param([string]$commit, [string]$master)
    $files = @((Git-Text @('ls-tree', '-r', '--name-only', $commit)).Split("`n") | ForEach-Object { $_.TrimEnd("`r") })
    $readme = if ($files -ccontains 'README.md') { Read-Blob $commit 'README.md' } else { '' }
    $readmeSection = [regex]::Match($readme, '(?ms)^## (?:工具状态|命令)[^\r\n]*\r?\n(.*?)(?=^## |\z)')
    $readmeTable = if ($readmeSection.Success) { $readmeSection.Groups[1].Value } else { '' }
    $tools = [Collections.Generic.List[object]]::new()
    foreach ($design in @($files | Where-Object { $_ -cmatch '^docs/tools/[a-z0-9]+\.md$' } | Sort-Object)) {
        $tool = [IO.Path]::GetFileNameWithoutExtension($design)
        $sources = [Collections.Generic.List[object]]::new()
        $issues = [Collections.Generic.List[string]]::new()
        $designText = Read-Blob $commit $design
        # 只读头部元数据行，不从历史分期/能力描述捞版本；状态与目标同时存在时都要一致。
        $header = @($designText -split '\r?\n' | Select-Object -First 10 | Where-Object { $_ -match '^>[ \t]*(?:状态|版本|技术栈|设计版本|当前版本)' }) -join "`n"
        $designMatches = [regex]::Matches($header, '(?:版本(?:目标)?|状态)[：:][ \t]*v?(\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?)')
        $designVersions = @($designMatches | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        $designVersion = if ($designVersions.Count -eq 1) { $designVersions[0] } else { $null }
        if ($designVersions.Count -eq 0) { $issues.Add('无法提取设计版本') }
        elseif ($designVersions.Count -gt 1) { $issues.Add('设计头部状态与版本目标不一致') }
        $project = @($files | Where-Object { $_ -match '^xutils-dotnet/src/[^/]+/[^/]+\.csproj$' -and [IO.Path]::GetFileNameWithoutExtension($_) -ieq $tool })
        $goPath = if ($tool -ceq 'sizex') { 'xutils-go/internal/core/report.go' } else { "xutils-go/internal/$tool/core/report.go" }
        $cmakePath = "xutils-cpp/apps/$tool/CMakeLists.txt"
        $stack = $null; $effectiveVersion = $null; $effectiveSource = $null
        if ($project.Count -eq 1) {
            $stack = 'dotnet'; $effectiveSource = $project[0]
            $sourceText = Read-Blob $commit $effectiveSource
            $versionMatch = [regex]::Match($sourceText, '<Version>([^<]+)</Version>')
            if ($versionMatch.Success) { $effectiveVersion = $versionMatch.Groups[1].Value.Trim() }
            $sources.Add(@{ path = $effectiveSource; role = 'project'; version = $effectiveVersion })
            $jsonPath = ($effectiveSource -replace '/[^/]+\.csproj$', '/Output/JsonOut.cs')
            if ($files -ccontains $jsonPath) {
                $jsonText = Read-Blob $commit $jsonPath
                $jsonMatch = [regex]::Match($jsonText, '\bToolVersion\s*=\s*"([^"]+)"')
                $generatedMatch = [regex]::IsMatch($jsonText, '\bToolVersion\s*=\s*global::XUtils\.Build\.ToolVersion\.Value\s*;')
                $generateEnabled = $sourceText -match '<XutilsGenerateToolVersion>\s*true\s*</XutilsGenerateToolVersion>'
                if ($generatedMatch -or $generateEnabled) {
                    # 只认证已知的项目Version -> 生成源 -> const引用关系；不执行任意MSBuild。
                    $generatorPath = 'xutils-dotnet/Directory.Build.targets'
                    $relation = $false
                    if ($generateEnabled -and $generatedMatch -and $files -ccontains $generatorPath) {
                        try {
                            [xml]$projectXml = $sourceText
                            $versionNodes = @($projectXml.SelectNodes('/Project/PropertyGroup[not(@Condition)]/Version[not(@Condition)]'))
                            [xml]$generatorXml = Read-Blob $commit $generatorPath
                            $generate = $generatorXml.SelectSingleNode('/Project/Target[@Name="GenerateXutilsToolVersion"]')
                            $validate = $generatorXml.SelectSingleNode('/Project/Target[@Name="ValidateXutilsToolVersion"]')
                            $writer = $generate.SelectSingleNode('WriteLinesToFile')
                            $compiler = $generate.SelectSingleNode('ItemGroup/Compile')
                            $file = $generate.SelectSingleNode('PropertyGroup/_XutilsToolVersionFile')
                            $peek = $validate.SelectSingleNode('XmlPeek')
                            $pattern = $generatorXml.SelectSingleNode('/Project/PropertyGroup/_XutilsSemVerPattern').InnerText
                            $condition = "'`$(XutilsGenerateToolVersion)' == 'true'"
                            $relation = $versionNodes.Count -eq 1 -and $versionNodes[0].InnerText -ceq $effectiveVersion -and
                                [regex]::IsMatch($effectiveVersion, $pattern) -and
                                $generate.GetAttribute('Condition') -ceq $condition -and $validate.GetAttribute('Condition') -ceq $condition -and
                                'CoreCompile' -in ($generate.GetAttribute('BeforeTargets') -split ';') -and
                                'ValidateXutilsToolVersion' -in ($generate.GetAttribute('DependsOnTargets') -split ';') -and
                                $file.InnerText -ceq '$(IntermediateOutputPath)Xutils.ToolVersion.g.cs' -and
                                $writer.GetAttribute('File') -ceq '$(_XutilsToolVersionFile)' -and
                                $writer.GetAttribute('Lines') -ceq 'namespace XUtils.Build { internal static class ToolVersion { internal const string Value = "$(Version)"%3B } }' -and
                                $compiler.GetAttribute('Include') -ceq '$(_XutilsToolVersionFile)' -and
                                $peek.GetAttribute('XmlInputPath') -ceq '$(MSBuildProjectFullPath)' -and
                                $peek.GetAttribute('Query') -ceq '/Project/PropertyGroup[not(@Condition)]/Version[not(@Condition)]/text()' -and
                                @($validate.SelectNodes('Error') | Where-Object { $_.GetAttribute('Code') -in @('XUTILS1101','XUTILS1102','XUTILS1103') }).Count -eq 3
                        } catch { $relation = $false }
                    }
                    if (-not $relation) { $issues.Add('未核实 .NET 构建期版本常量的实际生成关系') }
                    $sources.Add(@{ path = $jsonPath; role = 'json'; version = $(if ($relation) { $effectiveVersion } else { $null }); derivation = 'build-constant'; derivedFrom = $effectiveSource; generator = $generatorPath; verified = $relation })
                    if ($jsonMatch.Success) {
                        $sources.Add(@{ path = $jsonPath; role = 'json-literal'; version = $jsonMatch.Groups[1].Value })
                        $issues.Add('已启用生成版本但 JSON 仍包含独立版本字面量')
                    }
                } else {
                    # 历史提交继续读取旧常量，保留真实漂移与不可解析负例。
                    $sources.Add(@{ path = $jsonPath; role = 'json'; version = $(if ($jsonMatch.Success) { $jsonMatch.Groups[1].Value } else { $null }) })
                }
            }
        } elseif ($files -ccontains $goPath) {
            $stack = 'go'; $effectiveSource = $goPath
            $versionMatch = [regex]::Match((Read-Blob $commit $goPath), '(?m)^\s*Version\s*=\s*"([^"]+)"')
            if ($versionMatch.Success) { $effectiveVersion = $versionMatch.Groups[1].Value }
            $sources.Add(@{ path = $goPath; role = 'constant'; version = $effectiveVersion })
        } elseif ($files -ccontains $cmakePath) {
            $stack = 'cpp'; $cmake = Read-Blob $commit $cmakePath
            $macro = $tool.ToUpperInvariant() + '_VERSION'
            $versionMatch = [regex]::Match($cmake, 'set\(\s*' + $macro + '_VALUE\s+"([^"]+)"\s*\)')
            $cmakeVersion = if ($versionMatch.Success) { $versionMatch.Groups[1].Value } else { $null }
            $sources.Add(@{ path = $cmakePath; role = 'cmake'; version = $cmakeVersion })
            if ($cmake -match ('target_compile_definitions\([^)]*' + $macro + '="\$\{' + $macro + '_VALUE\}"')) {
                $effectiveVersion = $cmakeVersion; $effectiveSource = $cmakePath
            } else { $issues.Add('未核实 CMake 版本宏的实际注入关系') }
            $fallbackPath = "xutils-cpp/apps/$tool/src/version.hpp"
            if ($files -ccontains $fallbackPath) {
                $fallbackText = [regex]::Replace((Read-Blob $commit $fallbackPath), '(?s)/\*.*?\*/|(?m)//[^\r\n]*', ' ')
                if ($fallbackText -match ('(?m)^[\t ]*#[\t ]*define[\t ]+' + $macro + '\b')) {
                    $fallbackMatch = [regex]::Match($fallbackText, '(?m)^[\t ]*#[\t ]*define[\t ]+' + $macro + '[\t ]+"([^"]+)"')
                    $sources.Add(@{ path = $fallbackPath; role = 'fallback'; version = $(if ($fallbackMatch.Success) { $fallbackMatch.Groups[1].Value } else { $null }) })
                }
            }
        }
        if ($null -eq $effectiveVersion) { $issues.Add('无法确定构建版本') }
        foreach ($source in $sources) {
            if ($null -eq $source.version) { $issues.Add("版本来源无法提取：$($source.path)") }
            elseif ($null -ne $effectiveVersion -and $source.version -cne $effectiveVersion) { $issues.Add("版本来源不一致：$($source.role)=$($source.version)，构建版本=$effectiveVersion") }
        }
        if ($null -ne $effectiveVersion -and $null -ne $designVersion -and $effectiveVersion -cne $designVersion) { $issues.Add('构建版本与设计版本不一致') }
        $readmeRows = [regex]::Matches($readmeTable, '(?m)^\|[ \t]*' + [regex]::Escape($tool) + '[ \t]*\|[^\r\n]*$')
        if ($readmeRows.Count -gt 1) { $issues.Add('README 当前工具行重复') }
        $readmeMatch = [regex]::Match($readmeTable, '(?m)^\|[ \t]*' + [regex]::Escape($tool) + '[ \t]*\|[^\r\n]*?\|[ \t]*v(\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?)')
        $readmeVersion = if ($readmeMatch.Success) { $readmeMatch.Groups[1].Value } else { $null }
        # 命令索引只链接到对应的设计文档。保留旧表格的版本漂移检查。
        if ($null -eq $readmeVersion -and $readmeRows.Count -eq 1 -and
            $readmeRows[0].Value -ceq "| $tool | [命令参考](docs/tools/$tool.md) |" -and
            $files -ccontains "docs/tools/$tool.md") {
            $readmeVersion = $designVersion
        }
        if ($null -eq $readmeVersion) { $issues.Add('无法提取 README 当前版本') }
        elseif ($null -ne $effectiveVersion -and $readmeVersion -cne $effectiveVersion) { $issues.Add('构建版本与 README 当前版本不一致') }
        # 同一解析模型的源码阶段诊断；供日常CI显式source范围使用，不混入交付/tag检查。
        $sourceIssues = $issues.ToArray()
        $tag = if ($null -ne $effectiveVersion) { "$tool-v$effectiveVersion" } else { $null }
        $tagType = $null; $tagCommit = $null; $merged = $null; $tagSourceVersion = $null
        if ($null -ne $tag) {
            $tagResult = Invoke-Git -Arguments @('cat-file', '-t', "refs/tags/$tag") -AllowFailure
            if ($tagResult.code -eq 0) {
                $tagType = $tagResult.stdout.Trim(); $tagCommit = Resolve-Commit "refs/tags/$tag"
                $merged = Is-Ancestor $tagCommit $master
                if ($tagType -cne 'tag') { $issues.Add('本地目标标签不是附注标签') }
                if (-not $merged) { $issues.Add('本地目标标签未合入 master') }
                $tagSource = Invoke-Git -Arguments @('show', "$tagCommit`:$effectiveSource") -AllowFailure
                $tagSourceVersion = $null
                if ($tagSource.code -eq 0) {
                    $tagPattern = switch ($stack) {
                        'dotnet' { '<Version>([^<]+)</Version>' }
                        'go' { '(?m)^\s*Version\s*=\s*"([^"]+)"' }
                        'cpp' { 'set\(\s*' + $macro + '_VALUE\s+"([^"]+)"\s*\)' }
                    }
                    $tagMatch = [regex]::Match($tagSource.stdout, $tagPattern)
                    if ($tagMatch.Success) { $tagSourceVersion = $tagMatch.Groups[1].Value.Trim() }
                }
                if ($null -eq $tagSourceVersion) { $issues.Add('无法核实目标标签中的构建版本') }
                elseif ($tagSourceVersion -cne $effectiveVersion) { $issues.Add('目标标签中的构建版本不一致') }
            } else { $issues.Add('本地目标标签不存在或无法读取') }
        }
        $tools.Add(@{ tool = $tool; stack = $stack; designPath = $design; designVersion = $designVersion; readmeVersion = $readmeVersion; effectiveVersion = $effectiveVersion; effectiveSource = $effectiveSource; versionSources = $sources.ToArray(); tag = $tag; tagType = $tagType; tagCommit = $tagCommit; tagSourceVersion = $tagSourceVersion; mergedIntoMaster = $merged; verification = '未复验'; remoteRelease = '未验证'; sourceIssues = $sourceIssues; issues = $issues.ToArray() })
    }
    return $tools.ToArray()
}

function Get-TaskProjection { param($Task)
    $view = @{}
    foreach ($key in @('taskId', 'batchId', 'tool', 'owner', 'stage', 'branch', 'worktree', 'coordinatorWorktree', 'taskRecord', 'acceptedSha', 'baseMaster', 'mergeCommit')) {
        if ($Task.Contains($key)) { $view[$key] = $Task[$key] }
    }
    $view.pending = $Task.Contains('pending') -and $null -ne $Task.pending
    try { $view.deliveryProof = Get-DeliveryState $Task } catch { $view.deliveryProof = @{ status = 'unverified'; reason = $_.Exception.Message } }
    $view.evidenceAvailability = @(Get-EvidenceAvailability $Task)
    $view.localCleanup = Get-LocalCleanup $Task
    if ($Task.Contains('closeout')) {
        $scopeTask = Get-ScopeTask $Task
        $view.closeout = @{}
        foreach ($key in @('stage', 'acceptedSha', 'baseMaster', 'mergeCommit')) {
            if ($Task.closeout.Contains($key)) { $view.closeout[$key] = $Task.closeout[$key] }
        }
        $view.closeout.pending = $Task.closeout.Contains('pending') -and $null -ne $Task.closeout.pending
        try { $view.closeout.deliveryProof = Get-DeliveryState $scopeTask } catch { $view.closeout.deliveryProof = @{ status = 'unverified'; reason = $_.Exception.Message } }
        $view.closeout.evidenceAvailability = @(Get-EvidenceAvailability $scopeTask)
    }
    return $view
}

function Get-TaskInspection { param([string]$commit, [string]$master)
    $exists = Test-Path -LiteralPath $script:StatePath
    $runtimeError = $null; $total = $null; $count = $null; $tasks = @(); $missing = @()
    if ($exists) {
        try {
            $runtimeState = Read-State
            # 只投影选中任务，但清理归属必须保留全runtime中的路径复用事实。
            $script:InspectionTasks = @($runtimeState.tasks.Values)
            $total = $script:InspectionTasks.Count
            $selected = @($script:InspectionTasks | Where-Object {
                ([string]::IsNullOrEmpty($TaskId) -or $_.taskId -ceq $TaskId) -and
                (-not $ActiveOnly -or $_.stage -cne 'released')
            })
            $count = $selected.Count
            if (-not [string]::IsNullOrEmpty($TaskId) -and $count -eq 0) { $missing = @($TaskId) }
            $ids = [string[]]@($selected | ForEach-Object { $_.taskId })
            [Array]::Sort($ids, [StringComparer]::Ordinal)
            $tasks = @(foreach ($id in $ids) { Get-TaskProjection ($selected | Where-Object { $_.taskId -ceq $id } | Select-Object -First 1) })
        } catch {
            $runtimeError = "运行态无法读取，保留原文件：$($_.Exception.Message)"
            $total = $null; $count = $null; $tasks = @(); $missing = @()
        }
    }
    return @{ schemaVersion = 1; inspectScope = 'tasks'; ref = $Ref; commit = $commit; masterCommit = $master; repoRoot = $script:Root; commonDir = $script:Common; runtimeExists = $exists; runtimeError = $runtimeError; localStatus = $(if ($null -ne $runtimeError) { 'runtime-invalid' } elseif (-not $exists) { 'runtime-absent-ownership-unknown' } else { 'runtime-present-cleanup-separate' }); selection = @{ taskId = $(if ([string]::IsNullOrEmpty($TaskId)) { $null } else { $TaskId }); activeOnly = [bool]$ActiveOnly; totalRuntimeTasks = $total; selectedTaskCount = $count; notFoundTaskIds = $missing }; runtimeTasks = $tasks }
}

function Get-Inspection {
    $commit = Resolve-Commit $Ref
    $master = Resolve-Commit 'refs/heads/master'
    if ($InspectScope -ceq 'tasks') { return Get-TaskInspection $commit $master }
    $tools = @(Get-VersionTools $commit $master)
    if ($InspectScope -ceq 'versions') {
        return @{ inspectScope = 'versions'; ref = $Ref; commit = $commit; masterCommit = $master; repoRoot = $script:Root; tools = $tools }
    }
    $chains = @{}
    foreach ($command in @('git', 'pwsh', 'dotnet', 'go', 'cmake', 'ctest', 'ninja', 'wsl')) {
        $found = Get-Command $command -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        $chains[$command] = if ($null -ne $found) { $found.Source } else { $null }
    }
    $runtimeTasks = @(); $runtimeError = $null
    if (Test-Path -LiteralPath $script:StatePath) {
        try {
            $runtimeState = Read-State
            $script:InspectionTasks = @($runtimeState.tasks.Values)
            $runtimeTasks = @(foreach ($task in $runtimeState.tasks.Values) {
                $summary = @{}
                foreach ($key in @('taskId', 'batchId', 'tool', 'owner', 'stage', 'branch', 'worktree', 'coordinatorWorktree', 'taskRecord', 'acceptedSha', 'baseMaster', 'pending', 'mergeCommit')) {
                    if ($task.Contains($key)) { $summary[$key] = $task[$key] }
                }
                $summary.localCleanup = Get-LocalCleanup $task
                $summary.deliveryProof = @{ status = 'unknown' }
                try { $summary.deliveryProof = Get-DeliveryState $task } catch { $summary.deliveryProof = @{ status = 'unverified'; reason = $_.Exception.Message } }
                $summary.evidenceAvailability = @(Get-EvidenceAvailability $task)
                if ($task.Contains('closeout')) {
                    $summary.closeout = $task.closeout | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable
                    $scopeTask = Get-ScopeTask $task
                    try { $summary.closeout.deliveryProof = Get-DeliveryState $scopeTask } catch { $summary.closeout.deliveryProof = @{ status = 'unverified'; reason = $_.Exception.Message } }
                    $summary.closeout.evidenceAvailability = @(Get-EvidenceAvailability $scopeTask)
                }
                $summary
            })
        } catch { $runtimeError = "运行态无法读取，保留原文件：$($_.Exception.Message)" }
    }
    return @{ ref = $Ref; commit = $commit; masterCommit = $master; repoRoot = $script:Root; commonDir = $script:Common; worktrees = @(Get-Worktrees); dirty = Git-Text @('status', '--porcelain=v1', '--untracked-files=all'); remotes = @((Git-Text @('remote')).Split("`n") | Where-Object { $_ }); toolchains = $chains; tools = $tools; runtimeExists = Test-Path -LiteralPath $script:StatePath; runtimeTasks = $runtimeTasks; runtimeError = $runtimeError; portableProofs = @(Get-PortableProofs $commit); localStatus = $(if ($null -ne $runtimeError) { 'runtime-invalid' } elseif (-not (Test-Path -LiteralPath $script:StatePath)) { 'runtime-absent-ownership-unknown' } else { 'runtime-present-cleanup-separate' }) }
}

function Acquire-Lock {
    [IO.Directory]::CreateDirectory($script:Runtime) | Out-Null
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { return [IO.File]::Open((Join-Path $script:Runtime 'coordination.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
        catch [IO.IOException] {
            if ($watch.Elapsed.TotalSeconds -ge $LockTimeoutSeconds) { throw '协调锁正在被使用；未修改状态。' }
            Start-Sleep -Milliseconds 100
        }
    } while ($true)
}
function Read-State {
    if (-not (Test-Path -LiteralPath $script:StatePath)) { return @{ schemaVersion = 1; tasks = @{} } }
    # Inspect 无锁读取完整旧/新快照；Windows 上共享 Delete，避免读句柄阻止原子替换。
    $stream = [IO.File]::Open($script:StatePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    $reader = [IO.StreamReader]::new($stream, $script:Utf8)
    try { $state = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable }
    finally { $reader.Dispose() }
    if ($state.schemaVersion -notin @(1, 2) -or $state.tasks -isnot [System.Collections.IDictionary]) { throw '运行态格式不受支持；保留文件，不自动重建。' }
    return $state
}
function Save-State {
    $temporary = Join-Path $script:Runtime ('.state-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($temporary, ($script:State | ConvertTo-Json -Depth 30), $script:Utf8)
        if ([IO.File]::Exists($script:StatePath)) {
            # Windows 的 Move(overwrite) 在旧快照仍打开时会拒绝；Replace 保留旧句柄快照。
            # PowerShell 的 $null 会绑定为空字符串，因此无备份参数显式传 NullString。
            [IO.File]::Replace($temporary, $script:StatePath, [NullString]::Value)
        } else { [IO.File]::Move($temporary, $script:StatePath) }
    } finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
}
function Authenticate-Task {
    $taskId = Require-Id $script:Request 'taskId'
    if (-not $script:State.tasks.Contains($taskId)) { throw "任务不存在：$taskId" }
    $task = $script:State.tasks[$taskId]
    if ((Require-Text $script:Request 'owner') -cne $task.owner -or (Require-Text $script:Request 'token') -cne $task.token) { throw '任务 owner/token 不匹配。' }
    return $task
}
function Validate-RequiredChecks { param($Checks)
    if ($Checks -isnot [array] -or $Checks.Count -eq 0) { throw 'requiredChecks 必须包含至少一项明确验收要求。' }
    $seen = @{}
    foreach ($check in $Checks) {
        if ($check -isnot [System.Collections.IDictionary]) { throw 'requiredChecks 项必须为对象。' }
        $id = Require-Id $check 'id'; $platform = Require-Text $check 'platform'
        if ($seen.ContainsKey($id)) { throw "验收 ID 重复：$id" }; $seen[$id] = $platform
    }
}
function Validate-Gates { param($Task, [switch]$SkipEvidence)
    foreach ($key in @('acceptedSha', 'baseMaster')) {
        $sha = Require-Text $Task $key
        if ($sha -cnotmatch '^(?:[0-9a-f]{40}|[0-9a-f]{64})$' -or (Resolve-Commit $sha) -cne $sha) { throw "$key 必须为实际完整提交 SHA。" }
    }
    if (-not (Is-Ancestor $Task.baseMaster $Task.acceptedSha)) { throw '验收提交未包含指定 master 基线。' }
    if (-not $SkipEvidence -and $Task.Contains('contractRecoveryHistory')) {
        foreach ($entry in $Task.contractRecoveryHistory) {
            $null = Read-RecoveryReceipt $entry.authorization
            if ($entry.Contains('equivalenceEvidence')) {
                $receipt = Read-RecoveryReceipt $entry.equivalenceEvidence
                if ($receipt.data.sha -cne $Task.acceptedSha) { throw '替代验收证据 SHA 与当前验收提交不一致。' }
            }
        }
    }
    if (-not $Task.Contains('review') -or $Task.review -isnot [System.Collections.IDictionary]) { throw '缺少复核证据。' }
    if ((Require-Text $Task.review 'sha') -cne $Task.acceptedSha) { throw '复核 SHA 与验收提交不一致。' }
    $reviewer = Require-Text $Task.review 'reviewer'; $mode = Require-Text $Task.review 'mode'
    $null = Require-Text $Task.review 'summary'
    if ($mode -cnotin @('independent', 'self-review')) { throw 'review.mode 必须为 independent 或 self-review。' }
    if ($mode -ceq 'independent' -and $reviewer -ceq $Task.owner) { throw '独立复核者不能与执行 owner 相同。' }
    if (-not $Task.Contains('checks') -or $Task.checks -isnot [array]) { throw '缺少 checks 数组。' }
    foreach ($check in $Task.checks) {
        if ($check -isnot [System.Collections.IDictionary]) { throw 'checks 项必须为对象。' }
        $null = Require-Id $check 'id'
        foreach ($key in @('sha', 'platform', 'status', 'command', 'evidencePath')) { $null = Require-Text $check $key }
        if (-not $check.Contains('exitCode') -or ($check.exitCode -isnot [long] -and $check.exitCode -isnot [int]) -or $check.exitCode -ne 0) { throw '验收 exitCode 必须为整数 0。' }
    }
    foreach ($required in $Task.requiredChecks) {
        $matches = @($Task.checks | Where-Object { $_.id -ceq $required.id })
        if ($matches.Count -ne 1) { throw "缺少或重复验收：$($required.id)" }
        $check = $matches[0]
        if ($check.sha -cne $Task.acceptedSha -or $check.platform -cne $required.platform -or $check.status -cne 'passed' -or $check.exitCode -isnot [long] -and $check.exitCode -isnot [int] -or $check.exitCode -ne 0) { throw "验收未通过或基线/平台不符：$($required.id)" }
        $null = Require-Text $check 'command'
        $evidence = Full-Path (Require-Text $check 'evidencePath')
        if (-not $SkipEvidence -and (-not [IO.File]::Exists($evidence) -or ([IO.FileInfo]::new($evidence)).Length -eq 0)) { throw "验收日志缺失或为空：$evidence" }
    }
    if ($Task.Contains('scope') -and $Task.scope -ceq 'closeout') { Assert-CloseoutScope $Task }
    if ($Task.kind -ceq 'coordination') {
        if ($Task.tool -cne 'coordination' -or $Task.branch -cnotmatch '^codex/xutils-workflow-[a-zA-Z0-9._-]+$' -or -not (Same-Path $Task.worktree $Task.coordinatorWorktree)) { throw 'coordination 只能使用本批专用协调工作树。' }
        $allowed = @('docs/workflow/baseline.md', "docs/workflow/batches/$($Task.batchId).md")
        $changed = @((Git-Text @('diff', '--name-only', '--no-renames', '-z', $Task.baseMaster, $Task.acceptedSha)).Split([char]0) | Where-Object { $_ })
        if ($changed.Count -eq 0 -or @($changed | Where-Object { $_ -cnotin $allowed }).Count -gt 0) { throw 'coordination 仅能集成本批记录与交付基线，不能借此增加第三个实现任务。' }
    }
}
function Read-RecoveryReceipt { param($Receipt)
    if ($Receipt -isnot [System.Collections.IDictionary]) { throw '恢复凭据必须包含 path 与 sha256。' }
    $path = Full-Path (Require-Text $Receipt 'path'); Assert-NoLinks $path
    $hash = Require-Text $Receipt 'sha256'
    if ($hash -cnotmatch '^[0-9a-f]{64}$' -or -not [IO.File]::Exists($path) -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $hash) { throw '恢复凭据缺失或 SHA256 不符。' }
    $data = [IO.File]::ReadAllText($path, $script:Utf8) | ConvertFrom-Json -AsHashtable
    if ($data -isnot [System.Collections.IDictionary]) { throw '恢复凭据必须为 JSON 对象。' }
    return @{ path = $path; sha256 = $hash; data = $data }
}
function Repair-LegacyContract { param($Task, $Delivery, [bool]$Reopen)
    if ($Task.Contains('protocolVersion') -or $null -ne $Task.pending -or $Delivery.status -cne 'not-merged') { throw '显式旧协议恢复只允许无 pending 且实际未合入的旧任务。' }
    $reason = Require-Text $script:Request 'reason'
    $approval = Read-RecoveryReceipt $script:Request.authorization
    $change = if ($Reopen) { 'reopenAbandoned' } else { 'replaceRequiredCheck' }
    if ((Require-Text $approval.data 'taskId') -cne $Task.taskId -or (Require-Text $approval.data 'change') -cne $change -or -not $approval.data.Contains('approved') -or $approval.data.approved -isnot [bool] -or -not $approval.data.approved) { throw '缺少本任务、此项变化的明确用户批准原件。' }
    $null = Get-RegisteredTree $Task.worktree $Task.branch; Assert-Clean $Task.worktree
    $history = @{ recoveredAt = [DateTime]::UtcNow.ToString('o'); operation = $change; reason = $reason; authorization = @{ path = $approval.path; sha256 = $approval.sha256 }; previous = @{} }
    foreach ($key in @('stage', 'requiredChecks', 'baseMaster', 'acceptedSha', 'checks', 'review', 'reason', 'releaseReason')) { if ($Task.Contains($key)) { $history.previous[$key] = $Task[$key] } }
    if ($Reopen) {
        if ($Task.kind -cne 'coordination' -or $Task.stage -cne 'released' -or -not $Task.Contains('releaseReason') -or [string]::IsNullOrWhiteSpace($Task.releaseReason) -or $Task.Contains('acceptedSha') -and $null -ne $Task.acceptedSha -or $Task.Contains('mergeCommit') -and $null -ne $Task.mergeCommit) { throw '只能重新打开明确放弃且从未验收/集成的旧 coordination。' }
        foreach ($existing in $script:State.tasks.Values) {
            if ($existing.taskId -cne $Task.taskId -and $existing.stage -cne 'released' -and ($existing.tool -ceq $Task.tool -or (Same-Path $existing.worktree $Task.worktree))) { throw '协调占用冲突，不能重新打开。' }
        }
        $Task.Remove('releaseReason')
    } else {
        if ($Task.kind -cne 'workflow' -or $Task.stage -cnotin @('developing', 'validating', 'blocked')) { throw '验收介质替代只允许未 ready 的旧 workflow。' }
        $replacement = $script:Request.replaceRequiredCheck
        if ($replacement -isnot [System.Collections.IDictionary]) { throw 'replaceRequiredCheck 必须为对象。' }
        $old = Require-Id $replacement 'from'; $new = Require-Id $replacement 'to'; $platform = Require-Text $replacement 'platform'
        $matches = @($Task.requiredChecks | Where-Object id -CEQ $old)
        if ($matches.Count -ne 1 -or $old -ceq $new -or @($Task.requiredChecks | Where-Object id -CEQ $new).Count -ne 0 -or $matches[0].platform -cne $platform) { throw '门禁必须一对一替代，平台保持且新 ID 不重复。' }
        foreach ($key in @('from', 'to', 'platform')) { if ((Require-Text $approval.data $key) -cne $replacement[$key]) { throw '替代内容与用户批准原件不符。' } }
        $evidence = Read-RecoveryReceipt $script:Request.equivalenceEvidence
        $head = Resolve-Commit "refs/heads/$($Task.branch)"
        if (-not $evidence.data.Contains('ok') -or $evidence.data.ok -isnot [bool] -or -not $evidence.data.ok -or (Require-Text $evidence.data 'sha') -cne $head -or (Require-Text $evidence.data 'platform') -cne $platform) { throw '替代验收须已通过，并绑定当前完整 SHA 和原平台范围。' }
        $history.equivalenceEvidence = @{ path = $evidence.path; sha256 = $evidence.sha256 }
        $Task.requiredChecks = @($Task.requiredChecks | ForEach-Object { if ($_.id -ceq $old) { @{ id = $new; platform = $platform } } else { $_ } })
        Validate-RequiredChecks $Task.requiredChecks
    }
    if (-not $Task.Contains('contractRecoveryHistory')) { $Task.contractRecoveryHistory = @() }
    $Task.contractRecoveryHistory += $history
    foreach ($key in @('baseMaster', 'acceptedSha', 'checks', 'review')) { $Task.Remove($key) }
    $Task.stage = 'validating'; $Task.reason = $reason; $Task.updatedAt = [DateTime]::UtcNow.ToString('o')
}
function Assert-TaskTree { param($Task)
    $tree = Get-RegisteredTree $Task.worktree $Task.branch
    if ($tree.head -cne $Task.acceptedSha) { throw '工作树 HEAD 已偏离已验收提交。' }
    if ((Resolve-Commit "refs/heads/$($Task.branch)") -cne $Task.acceptedSha) { throw '分支已偏离已验收提交。' }
    Assert-Clean $Task.worktree
}
function Find-DeliveryMerge { param($Task)
    if (-not $Task.Contains('baseMaster') -or -not $Task.Contains('acceptedSha')) { return $null }
    $master = Resolve-Commit 'refs/heads/master'
    if ($script:MergeIndexMaster -cne $master) {
        $index = @{}
        foreach ($line in (Git-Text @('log', '--first-parent', '--merges', '--format=%H %P', $master, '--')).Split("`n")) {
            $parts = $line.Split(' ')
            if ($parts.Count -eq 3) { $index[$parts[1] + ' ' + $parts[2]] = $parts[0] }
        }
        $script:MergeIndex = $index; $script:MergeIndexMaster = $master
    }
    $key = $Task.baseMaster + ' ' + $Task.acceptedSha
    if ($script:MergeIndex.ContainsKey($key)) { return $script:MergeIndex[$key] }
    return $null
}
function Get-DeliveryState { param($Task)
    $merge = Find-DeliveryMerge $Task
    $tagTarget = $null; $tagType = $null
    if ($Task.kind -ceq 'product') {
        $tag = "$($Task.tool)-v$($Task.targetVersion)"
        $result = Invoke-Git -Arguments @('cat-file', '-t', "refs/tags/$tag") -AllowFailure
        if ($result.code -eq 0) {
            $tagType = $result.stdout.Trim(); $tagTarget = Resolve-Commit "refs/tags/$tag"
            if ($null -eq $merge -or $tagType -cne 'tag' -or $tagTarget -cne $merge) { throw "目标标签异常，保留且不覆盖：$tag" }
        }
    }
    if ($null -eq $merge -and $Task.Contains('acceptedSha')) {
        $master = Resolve-Commit 'refs/heads/master'
        if (-not (Is-Ancestor $Task.baseMaster $master) -or (Is-Ancestor $Task.acceptedSha $master) -or ($Task.Contains('mergeCommit') -and $null -ne $Task.mergeCommit)) { throw '无法识别的合入状态，保留现场；不能视为未合并。' }
        $cherry = Git-Text @('cherry', $master, $Task.acceptedSha, $Task.baseMaster)
        if ($cherry -match '(?m)^- ') { throw 'master 已含等价提交，合入状态未知，保留现场。' }
    }
    return @{ mergeCommit = $merge; tagCommit = $tagTarget; tagType = $tagType; status = $(if ($null -eq $merge) { 'not-merged' } elseif ($Task.kind -cne 'product' -or $null -ne $tagTarget) { 'integrated' } else { 'merged-awaiting-tag' }) }
}
function Reset-Unmerged { param($Task, $Delivery, [string]$Reason)
    if ($Task.stage -cne 'integrating' -or $Task.pending -isnot [System.Collections.IDictionary]) { throw '仅 integrating 且存在 pending 的未合并任务可以回退。' }
    if ($Delivery.status -cne 'not-merged') { throw '已发生合并，不能回退；应沿原恢复路径继续。' }
    if ((Require-Text $Task.pending 'operation') -cne 'merge-and-tag' -or (Require-Text $Task.pending 'baseMaster') -cne $Task.baseMaster -or (Require-Text $Task.pending 'acceptedSha') -cne $Task.acceptedSha) { throw 'pending 与验收基线不符，保留现场。' }
    $masterTree = Get-MasterTree
    Assert-Clean $masterTree.path
    Assert-TaskTree $Task
    $coordinator = @(Get-Worktrees | Where-Object { Same-Path $_.path $Task.coordinatorWorktree })
    if ($coordinator.Count -ne 1 -or $null -eq $coordinator[0].branch) { throw '协调工作树无法核实，保留现场。' }
    $null = Get-RegisteredTree $Task.coordinatorWorktree $coordinator[0].branch.Substring(11)
    Assert-Clean $Task.coordinatorWorktree
    $now = [DateTime]::UtcNow.ToString('o')
    $history = @{ resetAt = $now; reason = $Reason; masterAtReset = (Resolve-Commit 'refs/heads/master'); delivery = $Delivery }
    foreach ($key in @('stage', 'pending', 'baseMaster', 'acceptedSha', 'review', 'checks', 'reason', 'lastIntegrationFailure')) {
        if ($Task.Contains($key)) { $history[$(if ($key -ceq 'reason') { 'previousReason' } else { $key })] = $Task[$key] }
    }
    $previous = if ($Task.Contains('recoveryHistory')) { @($Task.recoveryHistory) } else { @() }
    $Task.recoveryHistory = @($previous) + @($history)
    foreach ($key in @('baseMaster', 'acceptedSha', 'review', 'checks', 'mergeCommit', 'lastIntegrationFailure')) { $Task.Remove($key) }
    $Task.stage = 'validating'; $Task.pending = $null; $Task.reason = $Reason; $Task.updatedAt = $now
}
function Get-IntegrationTitle { param($Task)
    if ($script:Request.Contains('title')) {
        $title = Require-Text $script:Request 'title'
    } elseif ($null -ne $Task.pending -and $Task.pending.Contains('title')) {
        $title = Require-Text $Task.pending 'title'
    } else {
        # 排除同步进来的主干提交及合并节点，只从本次已验收范围提取标题。
        $range = "$($Task.baseMaster)..$($Task.acceptedSha)"
        $title = Git-Text @('log', '--no-merges', '--no-show-signature', '-1', '--format=%s', $range, '--')
    }
    if ([string]::IsNullOrWhiteSpace($title) -or $title -match '[\p{Cc}\p{Zl}\p{Zp}\u202a-\u202e\u2066-\u2069]') {
        throw '请用 title 指定非空单行合并标题，不得含控制字符或双向排版指令。'
    }
    $title = $title.Trim()
    $archive = $Task.kind -ceq 'coordination' -or ($Task.Contains('scope') -and $Task.scope -ceq 'closeout')
    if ($archive -and -not $title.Contains('归档')) { $title += '（归档）' }
    return $title
}
function Invoke-Integration { param($Task)
    if ($Task.stage -cnotin @('ready', 'integrating', 'integrated')) { throw '任务尚未达到 ready 阶段。' }
    $newProtocol = ($Task.Contains('protocolVersion') -and $Task.protocolVersion -eq 2) -or ($Task.Contains('scope') -and $Task.scope -ceq 'closeout')
    if ($newProtocol -and $Task.stage -ceq 'integrating') {
        if ($Task.pending -isnot [System.Collections.IDictionary] -or $Task.pending.operation -cne 'merge-and-tag' -or $Task.pending.baseMaster -cne $Task.baseMaster -or $Task.pending.acceptedSha -cne $Task.acceptedSha) { throw '当前 scope 的 pending 与冻结验收不符，保留现场。' }
    }
    $delivery = Get-DeliveryState $Task
    $alreadyMerged = $newProtocol -and $null -ne $delivery.mergeCommit
    Validate-Gates $Task -SkipEvidence:$alreadyMerged
    if ($newProtocol -and -not $alreadyMerged) { Assert-FrozenEvidence $Task }
    $masterTree = Get-MasterTree
    Assert-Clean $masterTree.path
    if ($delivery.status -ceq 'not-merged') {
        Assert-TaskTree $Task
        if ((Resolve-Commit 'refs/heads/master') -cne $Task.baseMaster) { throw 'master 已前进；必须在工具工作树同步并重新验收、复核。' }
        if ($Task.acceptedSha -ceq $Task.baseMaster) { throw '任务提交与 master 相同，没有需要集成的变更。' }
        $title = Get-IntegrationTitle $Task
        $Task.stage = 'integrating'
        $Task.pending = @{ operation = 'merge-and-tag'; title = $title; baseMaster = $Task.baseMaster; acceptedSha = $Task.acceptedSha; startedAt = [DateTime]::UtcNow.ToString('o') }
        Save-TaskState $Task
        try {
            $message = "$title`n`n任务 ID：$($Task.taskId)"
            $null = Invoke-Git -At $masterTree.path -Arguments @('merge', '--no-ff', '-m', $message, $Task.acceptedSha)
        } catch {
            $Task.lastIntegrationFailure = @{ phase = 'merge'; baseMaster = $Task.baseMaster; acceptedSha = $Task.acceptedSha; message = $_.Exception.Message; occurredAt = [DateTime]::UtcNow.ToString('o') }
            Save-TaskState $Task
            throw
        }
        $delivery = Get-DeliveryState $Task
        if ($null -eq $delivery.mergeCommit) { throw '合并结果与预期双亲不符，保留现场。' }
        $Task.mergeCommit = $delivery.mergeCommit
        Save-TaskState $Task
    }
    if ($Task.kind -ceq 'product' -and $null -eq $delivery.tagCommit) {
        $tag = "$($Task.tool)-v$($Task.targetVersion)"
        $null = Invoke-Git -Arguments @('tag', '-a', $tag, $delivery.mergeCommit, '-m', "$tag：任务 $($Task.taskId) 本地交付")
    }
    $verified = Get-DeliveryState $Task
    if ($verified.status -cne 'integrated') { throw '集成证据不完整。' }
    $Task.stage = 'integrated'; $Task.mergeCommit = $verified.mergeCommit
    $Task.pending = $null; $Task.updatedAt = [DateTime]::UtcNow.ToString('o')
    Save-TaskState $Task
    return @{ task = $Task; delivery = $verified }
}

try {
    $newInspectParameters = @('InspectScope', 'TaskId', 'ActiveOnly') | Where-Object { $PSBoundParameters.ContainsKey($_) }
    if ($Action -ine 'Inspect' -and @($newInspectParameters).Count -gt 0) { throw 'InspectScope、TaskId、ActiveOnly 仅用于 Inspect。' }
    if ($InspectScope -cnotin @('full', 'versions', 'tasks')) { throw 'InspectScope 必须为 full、versions 或 tasks。' }
    if (($PSBoundParameters.ContainsKey('TaskId') -or $PSBoundParameters.ContainsKey('ActiveOnly')) -and $InspectScope -cne 'tasks') { throw 'TaskId、ActiveOnly 仅用于 tasks 范围。' }
    if ($PSBoundParameters.ContainsKey('TaskId')) {
        if ($TaskId -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,99}$') { throw 'TaskId 必须为单个非空精确任务 ID。' }
        if ($PSBoundParameters.ContainsKey('ActiveOnly')) { throw 'TaskId 与 ActiveOnly 互斥。' }
    }
    $script:Root = [IO.Path]::GetFullPath($RepoRoot)
    $script:Root = Git-Text @('rev-parse', '--show-toplevel')
    $script:Common = Git-Text @('rev-parse', '--path-format=absolute', '--git-common-dir')
    $script:Runtime = Join-Path $script:Common 'xutils-workflow'
    $script:StatePath = Join-Path $script:Runtime 'state.json'
    if ($Action -ieq 'Inspect') {
        # 一次只读调用固定采集快照，避免每个历史任务重复启动Git遍历主干。
        $script:ReadOnlyGitCache = @{}
        Get-Inspection | ConvertTo-Json -Depth 30
        exit 0
    }
    if ([string]::IsNullOrWhiteSpace($RequestPath)) { throw '变更/恢复操作必须传入 -RequestPath。' }
    $script:Request = [IO.File]::ReadAllText([IO.Path]::GetFullPath($RequestPath), [Text.UTF8Encoding]::new($false, $true)) | ConvertFrom-Json -AsHashtable
    if ($script:Request -isnot [System.Collections.IDictionary]) { throw '请求必须是 JSON 对象。' }
    # Recover 的只读分支只在已有运行态中检查，不创建目录或锁文件。
    if ($Action -cin @('Recover', 'EvidenceSummary', 'SetProtocolPolicy') -and -not (Test-Path -LiteralPath $script:StatePath)) { throw '没有可恢复/查询或设置策略的运行态；未创建文件。' }
    $lock = Acquire-Lock
    try {
        $script:State = Read-State
        $result = $null
        if ($Action -ceq 'SetProtocolPolicy') {
            if ($script:State.schemaVersion -ne 2 -or -not $script:Request.Contains('acceptNewProtocolClaims') -or $script:Request.acceptNewProtocolClaims -isnot [bool]) { throw '策略仅用于已有 v2 信封，acceptNewProtocolClaims 必须为布尔值。' }
            $reason = Require-Text $script:Request 'reason'
            $script:State.protocolPolicy = @{ acceptNewProtocolClaims = $script:Request.acceptNewProtocolClaims; reason = $reason; updatedAt = [DateTime]::UtcNow.ToString('o') }
            Save-State; $result = @{ protocolPolicy = $script:State.protocolPolicy }
        } elseif ($Action -ceq 'Claim') {
            $taskId = Require-Id $script:Request 'taskId'; $batchId = Require-Id $script:Request 'batchId'
            $tool = Require-Id $script:Request 'tool'; $owner = Require-Text $script:Request 'owner'
            $kind = Require-Text $script:Request 'kind'
            if ($kind -cnotin @('product', 'workflow', 'coordination')) { throw 'kind 必须为 product、workflow 或 coordination。' }
            $branch = Require-Text $script:Request 'branch'
            $null = Invoke-Git -Arguments @('check-ref-format', '--branch', $branch)
            if ($branch -ceq 'master' -or $branch.StartsWith('-')) { throw '任务不能占用 master。' }
            $worktree = Full-Path (Require-Text $script:Request 'worktree')
            $null = Get-RegisteredTree $worktree $branch
            $coordinator = Full-Path (Require-Text $script:Request 'coordinatorWorktree')
            $coordFound = @(Get-Worktrees | Where-Object { Same-Path $_.path $coordinator })
            if ($coordFound.Count -ne 1 -or $null -eq $coordFound[0].branch -or $coordFound[0].branch -ceq 'refs/heads/master') { throw '协调记录必须在登记的非 master 工作树维护。' }
            $null = Get-RegisteredTree $coordinator $coordFound[0].branch.Substring(11)
            $record = Full-Path (Require-Text $script:Request 'taskRecord')
            Assert-TaskRecord $record $coordinator $batchId
            Validate-RequiredChecks $script:Request.requiredChecks
            $version = if ($kind -ceq 'product') { Require-Text $script:Request 'targetVersion' } else { $null }
            if ($kind -ceq 'product' -and ($tool -cnotmatch '^[a-z][a-z0-9]*$' -or $version -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$')) { throw '产品工具名或目标版本格式无效。' }
            if ($script:State.tasks.Contains($taskId)) { throw '任务 ID 已存在；使用 Recover，不重复认领。' }
            foreach ($existing in $script:State.tasks.Values) {
                if ($existing.stage -cne 'released' -and ($existing.tool -ceq $tool -or (Same-Path $existing.worktree $worktree))) { throw '工具或工作树已被占用；不会按超时自动接管。' }
            }
            if ($kind -ceq 'coordination') {
                if ($tool -cne 'coordination' -or $branch -cnotmatch '^codex/xutils-workflow-[a-zA-Z0-9._-]+$' -or -not (Same-Path $worktree $coordinator)) { throw 'coordination 必须绑定本批 codex/xutils-workflow-* 协调工作树，tool 固定为 coordination。' }
                if (@($script:State.tasks.Values | Where-Object { $_.batchId -ceq $batchId -and $_.kind -ceq 'coordination' }).Count -ge 1) { throw '每批只能有一个协调收口任务。' }
            }
            $newProtocol = $script:Request.Contains('protocolVersion')
            $plan = $null
            if ($newProtocol) {
                if ($script:Request.protocolVersion -isnot [long] -and $script:Request.protocolVersion -isnot [int] -or $script:Request.protocolVersion -ne 2) { throw 'protocolVersion 只能显式指定整数 2。' }
                if ($script:State.Contains('protocolPolicy') -and -not $script:State.protocolPolicy.acceptNewProtocolClaims) { throw '本 clone 已停止接受新协议 Claim；已有任务仍可恢复。' }
                if ($kind -ceq 'coordination' -or -not (Same-Path $worktree $coordinator)) { throw '新协议使用单一实施/记录工作树，不能用于 legacy coordination。' }
                $plan = New-CloseoutPlan $script:Request.closeout $worktree $batchId $taskId
            }
            $task = @{ taskId = $taskId; batchId = $batchId; tool = $tool; owner = $owner; token = [guid]::NewGuid().ToString('N'); kind = $kind; targetVersion = $version; branch = $branch; worktree = $worktree; coordinatorWorktree = $coordinator; taskRecord = $record; requiredChecks = $script:Request.requiredChecks; stage = 'claimed'; pending = $null; createdAt = [DateTime]::UtcNow.ToString('o') }
            if ($newProtocol) {
                $task.protocolVersion = 2; $task.closeout = $plan
                $script:State.schemaVersion = 2
                if (-not $script:State.Contains('protocolPolicy')) { $script:State.protocolPolicy = @{ acceptNewProtocolClaims = $true } }
            }
            $script:State.tasks[$taskId] = $task; Save-State
            $result = @{ task = $task }
        } else {
            $task = Authenticate-Task
            $scope = if ($script:Request.Contains('scope')) { Require-Text $script:Request 'scope' } else { 'delivery' }
            if ($scope -cnotin @('delivery', 'closeout')) { throw 'scope 必须为 delivery 或 closeout。' }
            if ($scope -ceq 'closeout') { $result = Invoke-CloseoutAction $task } else {
            switch ($Action) {
                'EvidenceSummary' { $result = @{ summary = (Get-EvidenceSummary $task) } }
                'Update' {
                    if ($script:Request.Contains('requiredChecks')) { throw 'Update 不允许修改冻结门禁；执行介质变化须使用带批准和等价证据的显式 Recover。' }
                    if ($task.stage -cin @('integrating', 'integrated', 'released')) { throw '集成已开始或任务已释放，不能替换验收基线。' }
                    $stage = Require-Text $script:Request 'stage'
                    if ($stage -cnotin @('developing', 'validating', 'ready', 'blocked')) { throw 'Update 阶段无效。' }
                    # 在副本上验证，失败不改变持久记录。
                    $candidate = ($task | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable)
                    foreach ($key in @('baseMaster', 'acceptedSha', 'review', 'checks', 'reason')) { if ($script:Request.Contains($key)) { $candidate[$key] = $script:Request[$key] } }
                    $candidate.stage = $stage
                    if ($stage -ceq 'ready') {
                        if ($candidate.Contains('recoveryHistory') -and $candidate.recoveryHistory.Count -gt 0) {
                            foreach ($key in @('baseMaster', 'acceptedSha', 'review', 'checks')) { if (-not $script:Request.Contains($key)) { throw '回退后必须显式提交新基线、新 SHA、复核和全部门禁。' } }
                            if ($candidate.baseMaster -cne (Resolve-Commit 'refs/heads/master') -or @($candidate.recoveryHistory | Where-Object { $_.acceptedSha -ceq $candidate.acceptedSha }).Count -gt 0) { throw '回退后必须同步最新 master 并以新 SHA 重新验收。' }
                        }
                        Validate-Gates $candidate; Assert-TaskTree $candidate
                        if ($candidate.Contains('protocolVersion') -and $candidate.protocolVersion -eq 2) { Freeze-CheckEvidence $candidate }
                    }
                    $candidate.updatedAt = [DateTime]::UtcNow.ToString('o')
                    $script:State.tasks[$task.taskId] = $candidate; Save-State
                    $result = @{ task = $candidate }
                }
                'Integrate' { $result = Invoke-Integration $task }
                'Recover' {
                    foreach ($key in @('resume', 'resetUnmerged', 'previousOwnerStopped', 'reopenAbandoned')) {
                        if ($script:Request.Contains($key) -and $script:Request[$key] -isnot [bool]) { throw "$key 必须为 JSON 布尔值。" }
                    }
                    $resume = $script:Request.Contains('resume') -and $script:Request.resume
                    $reset = $script:Request.Contains('resetUnmerged') -and $script:Request.resetUnmerged
                    $reopen = $script:Request.Contains('reopenAbandoned') -and $script:Request.reopenAbandoned
                    $replace = $script:Request.Contains('replaceRequiredCheck')
                    if (($reopen -or $replace) -and ($resume -or $reset) -or $reopen -and $replace) { throw '契约恢复、重新打开与 resume/resetUnmerged 互斥。' }
                    if ($resume -and $reset) { throw 'resetUnmerged=true 与 resume=true 互斥。' }
                    $reason = if ($reset) { Require-Text $script:Request 'reason' } else { $null }
                    $newOwner = if ($script:Request.Contains('newOwner')) {
                        if (-not $script:Request.Contains('previousOwnerStopped') -or -not $script:Request.previousOwnerStopped) { throw '接管前必须显式确认原执行者已结束。' }
                        if ($task.stage -ceq 'released' -and -not $reopen) { throw '已释放任务不能接管。' }
                        Require-Text $script:Request 'newOwner'
                    } else { $null }
                    $delivery = Get-DeliveryState $task
                    $candidate = ($task | ConvertTo-Json -Depth 30 | ConvertFrom-Json -AsHashtable)
                    if ($reset) { Reset-Unmerged $candidate $delivery $reason }
                    if ($reopen -or $replace) { Repair-LegacyContract $candidate $delivery $reopen }
                    if ($null -ne $newOwner) {
                        $candidate.owner = $newOwner; $candidate.token = [guid]::NewGuid().ToString('N')
                        $candidate.updatedAt = [DateTime]::UtcNow.ToString('o')
                    }
                    if ($reset -or $reopen -or $replace -or $null -ne $newOwner) {
                        $script:State.tasks[$task.taskId] = $candidate; Save-State
                        $task = $candidate
                    }
                    if ($resume) { $result = Invoke-Integration $task }
                    elseif ($reopen -or $replace) { $result = @{ task = $task; delivery = $delivery; note = '已按用户批准恢复旧任务，历史完整保留；当前仅 validating，须显式提交验收和复核。Git 未修改。' } }
                    elseif ($reset) { $result = @{ task = $task; delivery = $delivery; note = '仅退回 validating，旧证据已归档；须同步最新 master 并重新验收新 SHA。Git 未修改。' } }
                    else { $result = @{ task = $task; delivery = $delivery; note = '仅检查真实 Git；未执行集成。接管字段会显式更新 owner/token。' } }
                }
                'Release' {
                    if ($task.Contains('protocolVersion') -and $task.protocolVersion -eq 2) {
                        if ($task.stage -cnotin @('integrated', 'released') -or $null -ne $task.pending -or $task.closeout.stage -cne 'integrated' -or $null -ne $task.closeout.pending -or (Get-DeliveryState (Get-ScopeTask $task)).status -cne 'integrated' -or (Get-DeliveryState $task).status -cne 'integrated') { throw '新协议 Release 要求主交付和收尾均实际合入且无 pending。' }
                        $task.cleanupReceipt = Assert-ReleaseCleanup $task
                    }
                    if ($task.stage -ceq 'released') { $result = @{ task = $task; note = '任务已经释放。' }; break }
                    if ($task.stage -ceq 'integrated') {
                        if ((Get-DeliveryState $task).status -cne 'integrated') { throw '实际 Git 交付状态不完整，不能释放。' }
                    } else {
                        if ($null -ne $task.pending) { throw '存在待恢复集成，先 Recover。' }
                        if (-not $script:Request.Contains('abandon') -or $script:Request.abandon -isnot [bool] -or -not $script:Request.abandon) { throw '未集成任务只能显式放弃并说明原因；不会删除工作。' }
                        $task.releaseReason = Require-Text $script:Request 'reason'
                    }
                    $task.stage = 'released'; $task.updatedAt = [DateTime]::UtcNow.ToString('o'); Save-State
                    $result = @{ task = $task; note = $(if ($task.Contains('protocolVersion') -and $task.protocolVersion -eq 2) { '已核查两阶段Git与本机清理并解除占用；脚本未执行删除。' } else { '仅解除占用；分支、工作树及磁盘内容均保留。' }) }
                }
            }
            }
        }
        $result | ConvertTo-Json -Depth 30
    } finally { $lock.Dispose() }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
