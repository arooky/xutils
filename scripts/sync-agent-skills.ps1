#requires -Version 7.0
<#
.SYNOPSIS
检查六个项目技能的完整镜像；只有 -Write 才写入。
.DESCRIPTION
维护源为 .agents/skills。检查包括资源文件、UTF-8/LF 与基础 frontmatter。
不管理其它技能；遇到链接或镜像中来源不明的额外文件时保留并报错。
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [switch]$Write
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$names = @('advance-tools', 'cli-contract-review', 'new-tool', 'release-tool', 'status-next', 'takeover-tool')
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$textExtensions = @('.md', '.yaml', '.yml', '.json', '.txt', '.ps1', '.py')

function Assert-PlainPath([string]$Path) {
    $relative = [IO.Path]::GetRelativePath($script:root, $Path)
    if ($relative -eq '..' -or $relative.StartsWith('..' + [IO.Path]::DirectorySeparatorChar) -or [IO.Path]::IsPathRooted($relative)) {
        throw "路径越出仓库：$Path"
    }
    $current = $script:root
    foreach ($part in ($relative -split '[/\\]')) {
        if ($part -eq '.') { continue }
        $current = Join-Path $current $part
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "技能同步不跟随链接，已保留：$current"
        }
    }
}

function Get-Tree([string]$Directory) {
    Assert-PlainPath $Directory
    $files = [Collections.Generic.Dictionary[string, byte[]]]::new([StringComparer]::Ordinal)
    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) { return ,$files }
    $queue = [Collections.Generic.Queue[string]]::new()
    $queue.Enqueue($Directory)
    while ($queue.Count -gt 0) {
        foreach ($item in (Get-ChildItem -LiteralPath $queue.Dequeue() -Force)) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "技能同步不跟随链接，已保留：$($item.FullName)" }
            if ($item.PSIsContainer) { $queue.Enqueue($item.FullName) }
            else { $files.Add([IO.Path]::GetRelativePath($Directory, $item.FullName).Replace('\', '/'), [IO.File]::ReadAllBytes($item.FullName)) }
        }
    }
    return ,$files
}

function Test-SameBytes([byte[]]$Left, [byte[]]$Right) {
    return [Convert]::ToBase64String($Left) -ceq [Convert]::ToBase64String($Right)
}

try {
    $root = (Resolve-Path -LiteralPath $RepoRoot).Path
    if ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '仓库根不能是链接。' }
    $changes = [Collections.Generic.List[object]]::new()
    $issues = [Collections.Generic.List[string]]::new()
    # 先检查全部源与目标，避免某个技能缺失时写出半套镜像。
    foreach ($name in $names) {
        $source = Join-Path $root ".agents/skills/$name"
        $tree = Get-Tree $source
        if (-not $tree.ContainsKey('SKILL.md')) { throw "缺少维护源：$source/SKILL.md" }
        $canonical = [Collections.Generic.Dictionary[string, byte[]]]::new([StringComparer]::Ordinal)
        foreach ($relative in $tree.Keys) {
            $bytes = $tree[$relative]
            if ([IO.Path]::GetExtension($relative).ToLowerInvariant() -in $textExtensions) {
                $content = $utf8.GetString($bytes).TrimStart([char]0xFEFF).Replace("`r`n", "`n").Replace("`r", "`n")
                $bytes = $utf8.GetBytes($content)
            }
            $canonical.Add($relative, $bytes)
            if (-not (Test-SameBytes $tree[$relative] $bytes)) {
                $issues.Add("源文件不是无 BOM 的 UTF-8/LF：$name/$relative")
                $changes.Add(@{ path = (Join-Path $source $relative); bytes = $bytes })
            }
        }
        $skill = $utf8.GetString($canonical['SKILL.md'])
        $front = [regex]::Match($skill, '\A---\n(?<body>[\s\S]*?)\n---(?:\n|$)')
        if (-not $front.Success -or $front.Groups['body'].Value -notmatch "(?m)^name: $([regex]::Escape($name))\s*$" -or $front.Groups['body'].Value -notmatch '(?m)^description:\s*\S') {
            throw "无效 frontmatter（需要匹配的 name 与非空 description）：$source/SKILL.md"
        }
        foreach ($editor in @('.cursor', '.qoder')) {
            $destination = Join-Path $root "$editor/skills/$name"
            $target = Get-Tree $destination
            foreach ($relative in $target.Keys) {
                if (-not $canonical.ContainsKey($relative)) { throw "镜像含维护源没有的文件，已保留，请先核实归属：$editor/skills/$name/$relative" }
            }
            foreach ($relative in $canonical.Keys) {
                if (-not $target.ContainsKey($relative) -or -not (Test-SameBytes $target[$relative] $canonical[$relative])) {
                    $issues.Add("镜像缺失或漂移：$editor/skills/$name/$relative")
                    $changes.Add(@{ path = (Join-Path $destination $relative); bytes = $canonical[$relative] })
                }
            }
        }
    }
    if ($Write) {
        foreach ($change in $changes) {
            Assert-PlainPath $change.path
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($change.path))
            [IO.File]::WriteAllBytes($change.path, $change.bytes)
        }
        Write-Output "六个项目技能已同步，写入 $($changes.Count) 个文件；其它技能保持原样。"
        exit 0
    }
    if ($issues.Count -gt 0) {
        $issues | Write-Output
        Write-Output '检查未写入。核实维护源后使用 -Write 同步。'
        exit 1
    }
    Write-Output '六个项目技能及资源镜像一致（UTF-8/LF）；检查未写入。'
    exit 0
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
