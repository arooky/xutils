#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDir,
    [string]$Tool
)
$ErrorActionPreference = 'Stop'
$scripts = [IO.Path]::GetFullPath("$PSScriptRoot\..")
$install = "$scripts\install.ps1"
$rows = @(Get-Content -LiteralPath "$scripts\win-x64.tsv")
if ($Tool) { $rows = @($rows | Where-Object { $_ -clike "$Tool`t*" }) }
if (!$rows.Count) { throw '测试清单为空或找不到对应工具。' }
if (!$Tool) {
    $expected = foreach ($row in $rows) {
        $name, $version, $other = $row.Split("`t")
        "$name-$version-win-x64.zip"
    }
    $archives = @(Get-ChildItem -LiteralPath $PackageDir -File -Filter '*-win-x64.zip' -Name)
    if (Compare-Object @($expected) $archives -CaseSensitive) { throw 'Windows 清单与本批 ZIP 不符。' }
}

function Assert-Rejected([scriptblock]$Run, [string]$Expected) {
    try { & $Run | Out-Null }
    catch {
        if ($_.Exception.Message -notmatch $Expected) { throw }
        return
    }
    throw "预期拒绝操作：$Expected"
}

# 仅在临时副本中验证 PATH 的增删，禁止访问真实用户注册表。
class TestEnvironmentKey {
    [string]$Path = '%USERPROFILE%\bin;D:\已有 工具'
    [string]GetValue($name, $fallback, $option) { return $this.Path }
    [string]GetValueKind($name) { return 'ExpandString' }
    [void]SetValue($name, $value, $kind) { $this.Path = $value }
    [void]Dispose() {}
}

$temp = [IO.Path]::Combine([IO.Path]::GetTempPath(), "xutils-$([guid]::NewGuid())")
$root = "$temp\安装 目录"
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    foreach ($row in $rows) {
        $name, $version, $other = $row.Split("`t")
        $dir = "$root\$name"
        $exe = "$dir\$name.exe"
        $params = @{ Root=$root; PackageDir=$PackageDir; Tool=$name }
        & $install @params | Out-Null
        $probe = [Diagnostics.ProcessStartInfo]::new($exe, '--version')
        $probe.RedirectStandardOutput = $true
        $process = [Diagnostics.Process]::Start($probe)
        try {
            if (!$process.WaitForExit(10000)) { $process.Kill($true); throw "版本超时：$exe" }
            if ($process.ExitCode -ne 0 -or $process.StandardOutput.ReadToEnd().Trim() -cne "$name $version") {
                throw "版本异常：$exe"
            }
        } finally { $process.Dispose() }
        $manifest = Get-Content -LiteralPath "$dir\manifest.json" -Raw | ConvertFrom-Json
        foreach ($entry in $manifest.files.PSObject.Properties) {
            if ((Get-FileHash -LiteralPath "$dir\$($entry.Name)").Hash -ne $entry.Value.sha256) {
                throw "安装文件不符：$($entry.Name)"
            }
        }
        & $install @params -Action uninstall | Out-Null
        if (Test-Path -LiteralPath $dir) { throw "卸载残留：$dir" }
    }

    # 额外用最后一款工具验证同版本安装、更新失败保护及异物保护。
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    Assert-Rejected { & $install @params } '已有目录'
    [IO.Directory]::Delete($dir)
    & $install @params | Out-Null
    & $install @params | Out-Null
    & $install @params -Action update | Out-Null
    $original = (Get-FileHash -LiteralPath $exe).Hash
    Set-Content -LiteralPath "$temp\$name-$version-win-x64.zip" -Value '坏包'
    Assert-Rejected { & $install $name -Root $root -Action update -PackageDir $temp } 'SHA256'
    $private = "$dir\个人文件.txt"
    Set-Content -LiteralPath $private -Value '保留'
    Assert-Rejected { & $install @params -Action update } '内容已改变'
    Assert-Rejected { & $install @params -Action uninstall } '内容已改变'
    if ((Get-Content -LiteralPath $private) -ne '保留' -or (Get-FileHash -LiteralPath $exe).Hash -ne $original) {
        throw '原安装或用户文件被改动。'
    }
    [IO.File]::Delete($private)
    $link = "$temp\连接"
    New-Item -ItemType Junction -Path $link -Target $root | Out-Null
    try { Assert-Rejected { & $install $name -Root $link -Action uninstall } '重解析' }
    finally { [IO.Directory]::Delete($link) }
    & $install @params -Action uninstall | Out-Null

    $mock = "$temp\install.ps1"
    $source = [IO.File]::ReadAllText($install).Replace(
        '[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(''Environment'', $true)', '$testKey')
    if ($source -match 'Registry' -or !$source.Contains('$testKey')) { throw '未隔离用户注册表。' }
    [IO.File]::WriteAllText($mock, $source)
    [IO.File]::Copy("$scripts\win-x64.tsv", "$temp\win-x64.tsv")
    $testKey = [TestEnvironmentKey]::new()
    $initial = $testKey.Path
    $originalPath = $env:Path
    try {
        $env:Path = $temp
        [IO.File]::WriteAllText("$temp\$name.exe", '冲突')
        Assert-Rejected { & $mock @params -AddToPath } '同名命令'
        [IO.File]::Delete("$temp\$name.exe")
        & $mock @params -AddToPath -WarningAction SilentlyContinue | Out-Null
        & $mock @params -Action update | Out-Null
        if ($testKey.Path -cne "$initial;$dir") { throw '用户 PATH 追加异常。' }
        & $mock @params -Action uninstall -WarningAction SilentlyContinue | Out-Null
        if ($testKey.Path -cne $initial) { throw '用户 PATH 恢复异常。' }
        $testKey.Path = "$initial;$dir"
        & $mock @params -AddToPath | Out-Null
        & $mock @params -Action uninstall | Out-Null
        if ($testKey.Path -cne "$initial;$dir") { throw '误删已有 PATH。' }
    } finally { $env:Path = $originalPath }
    if (Get-ChildItem -LiteralPath $root -Force) { throw '存在安装残留。' }
    Write-Output "通过 $($rows.Count) 款工具的安装、版本、包文件和卸载验证，以及 $name 的更新和保护用例。"
} finally {
    [IO.Directory]::Delete($temp, $true)
}
