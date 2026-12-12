#requires -Version 7.0
<#
.SYNOPSIS
按清单安装、更新或卸载一个 Windows x64 工具。默认不修改 PATH。
.EXAMPLE
C:\xutils\scripts\install.ps1 whichx -PackageDir D:\packages
.EXAMPLE
C:\xutils\scripts\install.ps1 whichx -Action update -AddToPath
.EXAMPLE
C:\xutils\scripts\install.ps1 whichx -Action uninstall
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)][ValidatePattern('^[a-z][a-z0-9]*$')][string]$Tool,
    [ValidateSet('install','update','uninstall')][string]$Action = 'install',
    [string]$PackageDir,
    [string]$Root = "$env:LOCALAPPDATA\xutils",
    [switch]$AddToPath
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw '仅支持 Windows x64。'
}
if ($Action -eq 'uninstall' -and $AddToPath) { throw '卸载时不能指定 -AddToPath。' }

function Get-LocalPath([string]$Path) {
    if ($Path -notmatch '^[a-z]:[\\/]' -or $Path.Substring(2) -match '[:*?"<>|]|[. ]([\\/]|$)') {
        throw "需要明确的本地绝对路径：$Path"
    }
    $node = [IO.DirectoryInfo]::new($Path)
    $full = $node.FullName
    while ($node) {
        if ($node.Attributes -ne -1 -and $node.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "拒绝重解析路径：$node"
        }
        $node = $node.Parent
    }
    return $full
}

# 文件、空目录和相对路径都参与校验。保留用户后来添加或改动的内容。
function Get-TreeHash([string]$Directory) {
    [string[]]$lines = foreach ($item in Get-ChildItem -LiteralPath $Directory -Recurse -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "拒绝重解析点：$item" }
        $name = [IO.Path]::GetRelativePath($Directory, $item.FullName)
        if ($name -ceq $marker) { continue }
        $hash = if ($item.PSIsContainer) { 'dir' } else { (Get-FileHash -LiteralPath $item.FullName).Hash }
        "$hash $name"
    }
    [Array]::Sort($lines, [StringComparer]::Ordinal)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))) }
    finally { $sha.Dispose() }
}

function Invoke-Checked([string]$Exe, [string[]]$Arguments, [int]$Seconds) {
    $info = [Diagnostics.ProcessStartInfo]::new($Exe)
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        if (!$process.WaitForExit($Seconds * 1000)) { $process.Kill($true); throw "运行超时：$Exe" }
        if ($process.ExitCode) { throw "运行失败：$Exe，退出码 $($process.ExitCode)" }
        return $output.GetAwaiter().GetResult().Trim()
    } finally { $process.Dispose() }
}

$rows = @(Get-Content -LiteralPath "$PSScriptRoot\win-x64.tsv" | Where-Object { $_ -clike "$Tool`t*" })
if ($rows.Count -ne 1) { throw "清单中找不到唯一工具：$Tool" }
$name, $version, $digest, $tag = $rows[0].Split("`t")
if ($version -cnotmatch '^\d+\.\d+\.\d+$' -or $digest -notmatch '^[a-f0-9]{64}$' -or
    ($tag -cnotmatch '^win-x64-[0-9]{8}(?:\.[0-9]+)?$' -and $tag -cne "$Tool-v$version")) { throw '清单格式无效。' }

$Root = Get-LocalPath $Root
$target = Get-LocalPath ([IO.Path]::Combine($Root, $Tool))
$exe = "$target\$Tool.exe"
$marker = '.xutils-install.json'
$old = $null
if (Test-Path -LiteralPath $target) {
    $stamp = Get-LocalPath "$target\$marker"
    if (![IO.File]::Exists($stamp)) { throw "拒绝接管已有目录：$target" }
    $old = Get-Content -LiteralPath $stamp -Raw | ConvertFrom-Json
    if ($old.target -ne $target -or $old.tool -cne $Tool -or $old.pathAdded -isnot [bool] -or
        $old.tree -ne (Get-TreeHash $target)) { throw "安装内容已改变，请先备份并检查：$target" }
    if ($Action -eq 'install' -and $old.sha256 -ne $digest) { throw '已安装其他版本，请使用 -Action update。' }
} elseif ($Action -ne 'install') { throw "尚未安装：$target" }

# 直接读写原始用户值，保留 %变量%、注册表类型和其他目录的顺序。
$changePath = $false
$owned = [bool]$old.pathAdded
if ($AddToPath -or ($owned -and $Action -eq 'uninstall')) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
    try {
        $before = $key.GetValue('Path', $null, 'DoNotExpandEnvironmentNames')
        $kind = if ($null -ne $before) { $key.GetValueKind('Path') } else { 'ExpandString' }
    } finally { $key.Dispose() }
    $parts = @(([string]$before).Split(';'))
    if ($AddToPath) {
        if ($target -match '[%;]') { throw 'PATH 目录不能包含 % 或分号。' }
        foreach ($cmd in Get-Command $Tool -All -ErrorAction SilentlyContinue) {
            if ($cmd.CommandType -ne 'Application' -or $cmd.Path -ne $exe) {
                throw "已有同名命令，未更改 PATH：$($cmd.Definition)"
            }
        }
        $dirs = foreach ($part in $parts) { [Environment]::ExpandEnvironmentVariables($part.Trim('"')).TrimEnd('\') }
        if ($target -notin $dirs) {
            $after = if ($before) { "$before;$target" } else { $target }
            $changePath = $owned = $true
        }
    } elseif (@($parts -ceq $target).Count -eq 1) {
        $after = ($parts -cne $target) -join ';'
        $changePath = $true
    }
}

$work = "$Root\.xutils-$([guid]::NewGuid().ToString('N'))"
$stage = "$work\new"
$backup = "$work\old"
[IO.Directory]::CreateDirectory($work) | Out-Null
try {
    if ($Action -ne 'uninstall') {
        $file = "$Tool-$version-win-x64.zip"
        $zip = "$work\$file"
        if ($PSBoundParameters.ContainsKey('PackageDir')) {
            $source = Get-LocalPath ([IO.Path]::Combine((Get-LocalPath $PackageDir), $file))
            [IO.File]::Copy($source, $zip)
        } else {
            $gh = (Get-Command gh.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Path
            Invoke-Checked $gh @('release','download',$tag,'-R','github.com/arooky/xutils','-p',$file,'-D',$work) 120 | Out-Null
        }
        if ((Get-FileHash -LiteralPath $zip).Hash -ne $digest) { throw "SHA256 校验失败：$file" }
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $stage)
        $meta = Get-Content -LiteralPath "$stage\manifest.json" -Raw | ConvertFrom-Json
        $deps = Get-Content -LiteralPath "$stage\dependencies.json" -Raw | ConvertFrom-Json
        $system = if ([Environment]::Is64BitProcess) { [Environment]::SystemDirectory } else { "$env:windir\Sysnative" }
        foreach ($dll in (@($deps.imports.library) -match '^(MSVCP|VCRUNTIME)[0-9_]+\.dll$')) {
            if (![IO.File]::Exists("$system\$dll")) { throw "缺少 $dll，请先安装 Microsoft VC++ v14 x64 运行库。" }
        }
        if ($meta.platform -cne 'win-x64' -or $meta.tool -cne $Tool -or $meta.version -cne $version -or
            $meta.executable -cne "$Tool.exe" -or (Invoke-Checked "$stage\$Tool.exe" @('--version') 10) -cne "$Tool $version") {
            throw "平台或版本不符：$file"
        }
        @{ target=$target; tool=$Tool; sha256=$digest; pathAdded=$owned; tree=(Get-TreeHash $stage) } |
            ConvertTo-Json | Set-Content -LiteralPath "$stage\$marker" -Encoding utf8
    }

    # 同卷换目录。提交失败时恢复原目录，回滚本身失败时留下备份。
    $moved = $placed = $false
    try {
        if ($old) {
            [IO.Directory]::Move($target, $backup)
            $moved = $true
            if ((Get-TreeHash $backup) -ne $old.tree) { throw '安装内容在操作期间发生变化。' }
        }
        if ($Action -ne 'uninstall') {
            [IO.Directory]::Move($stage, $target)
            $placed = $true
        }
        if ($changePath) {
            $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
            try {
                if ($before -cne $key.GetValue('Path', $null, 'DoNotExpandEnvironmentNames')) { throw '用户 PATH 已变化，请重试。' }
                $key.SetValue('Path', $after, $kind)
            } finally { $key.Dispose() }
        }
    } catch {
        if ($placed) { [IO.Directory]::Move($target, $stage) }
        if ($moved) { [IO.Directory]::Move($backup, $target) }
        throw
    }
    if ($moved) { [IO.Directory]::Delete($backup, $true) }
    if ($changePath) { Write-Warning '已修改用户 PATH，重新登录后生效。' }
    if ($placed) { Write-Output "$Tool $version  $exe" } else { Write-Output "已卸载 $Tool" }
} finally {
    if ([IO.Directory]::Exists($backup)) { Write-Warning "已保留备份：$backup" }
    else { [IO.Directory]::Delete($work, $true) }
}
