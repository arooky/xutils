#requires -Version 7.0
# 使用独立临时目录验证实际脚本行为，不依赖 Pester。
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'sync-agent-skills.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('xutils-sync-' + [guid]::NewGuid().ToString('N'))
$utf8 = [Text.UTF8Encoding]::new($false)
$names = @('advance-tools', 'cli-contract-review', 'new-tool', 'release-tool', 'status-next', 'takeover-tool')
$count = 0

function Assert-That([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:count++
}
function Put([string]$Relative, [string]$Text) {
    $path = Join-Path $fixture $Relative
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $Text, $utf8)
}
function Invoke-Sync([switch]$Write) {
    $psi = [Diagnostics.ProcessStartInfo]::new((Get-Command pwsh).Source)
    foreach ($value in @('-NoProfile', '-File', $scriptPath, '-RepoRoot', $fixture)) { $psi.ArgumentList.Add($value) }
    if ($Write) { $psi.ArgumentList.Add('-Write') }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    $p.WaitForExit()
    $result = @{ code = $p.ExitCode; output = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult() }
    $p.Dispose()
    return $result
}
function Snapshot {
    return @(Get-ChildItem -LiteralPath $fixture -File -Recurse | Sort-Object FullName | ForEach-Object {
        [IO.Path]::GetRelativePath($fixture, $_.FullName) + ':' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }) -join "`n"
}

try {
    [void][IO.Directory]::CreateDirectory($fixture)
    foreach ($name in $names) { Put ".agents/skills/$name/SKILL.md" "---`nname: $name`ndescription: 中文技能说明。`n---`n# 测试`n" }
    Put '.agents/skills/advance-tools/references/请求.md' "接口资源`n"
    Put '.cursor/skills/my-custom/SKILL.md' '用户自定义，保持原样'
    $before = Snapshot
    $result = Invoke-Sync
    Assert-That ($result.code -eq 1) '缺镜像应检查失败。'
    Assert-That ((Snapshot) -ceq $before) '默认检查不得写入或创建镜像。'
    $result = Invoke-Sync -Write
    Assert-That ($result.code -eq 0) "生成失败：$($result.output)"
    Assert-That ((Invoke-Sync).code -eq 0) '生成后检查应成功。'
    Assert-That ([IO.File]::ReadAllText((Join-Path $fixture '.qoder/skills/advance-tools/references/请求.md')) -ceq "接口资源`n") '必须同步完整资源树。'
    Assert-That ([IO.File]::ReadAllText((Join-Path $fixture '.cursor/skills/my-custom/SKILL.md')) -ceq '用户自定义，保持原样') '不得改用户其它技能。'
    $before = Snapshot
    $result = Invoke-Sync -Write
    Assert-That ($result.code -eq 0 -and (Snapshot) -ceq $before) '重复生成必须幂等。'
    Put '.cursor/skills/new-tool/SKILL.md' '镜像漂移'
    $before = Snapshot
    Assert-That ((Invoke-Sync).code -eq 1 -and (Snapshot) -ceq $before) '检查应识别漂移且不修复。'
    Assert-That ((Invoke-Sync -Write).code -eq 0) '显式同步应修复已知镜像。'
    Put '.agents/skills/new-tool/SKILL.md' "---`r`nname: new-tool`r`ndescription: 中文说明。`r`n---`r`n"
    Assert-That ((Invoke-Sync).code -eq 1) '非 LF 维护源应被检测。'
    Assert-That ((Invoke-Sync -Write).code -eq 0 -and (Invoke-Sync).code -eq 0) '显式写入应统一 UTF-8/LF。'
    Put '.qoder/skills/new-tool/unknown.txt' '来源不明，不能删除'
    $before = Snapshot
    Assert-That ((Invoke-Sync -Write).code -eq 1 -and (Snapshot) -ceq $before) '额外文件应保留并阻止半套写入。'
    Remove-Item -LiteralPath (Join-Path $fixture '.qoder/skills/new-tool/unknown.txt')
    Put '.agents/skills/takeover-tool/SKILL.md' '缺少 frontmatter'
    $before = Snapshot
    Assert-That ((Invoke-Sync -Write).code -eq 1 -and (Snapshot) -ceq $before) '无效源须在写入前整体拒绝。'
    Write-Output "技能同步自测通过：$count 项断言。"
    # 只删除本次创建的临时目录，先验证最终绝对路径与归属。
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($resolved -ne [IO.Path]::GetFullPath($fixture) -or -not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw '临时目录归属校验失败，保留现场。' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
catch {
    [Console]::Error.WriteLine("自测失败，现场保留于 $fixture ：$($_.Exception.Message)")
    exit 1
}
