#Requires -Version 7.4
# 只对本地可信的渠道预览运行。用 Scoop 副本及 file: 链接，禁止写入持久环境。
param(
    [Parameter(Mandatory)][string]$Stage,
    [string]$PreviousStage,
    [string]$Assets,
    [string]$ScoopSource
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw '此测试仅适用 Windows x64' }
if (!$ScoopSource) {
    $shim = (Get-Command scoop.ps1 -CommandType ExternalScript).Source
    $ScoopSource = Join-Path (Split-Path $shim -Parent) '..\apps\scoop\current'
}
foreach ($path in $Stage,$PreviousStage,$ScoopSource,$Assets) {
    if (!$path) { continue }
    $local = [uri][IO.Path]::GetFullPath($path)
    if (!$local.IsFile -or $local.IsUnc -or [IO.DriveInfo]::new($local.LocalPath).DriveType -eq 'Network') {
        throw '只使用本机目录'
    }
}
$ScoopSource = (Resolve-Path -LiteralPath $ScoopSource).Path
$Stage = (Resolve-Path -LiteralPath $Stage).Path
if ($PreviousStage) { $PreviousStage = (Resolve-Path -LiteralPath $PreviousStage).Path }
if ($Assets) { $Assets = (Resolve-Path -LiteralPath $Assets).Path }
function Get-BucketTools([string]$Directory) {
    $tools = @(Get-ChildItem -LiteralPath "$Directory\bucket" -Filter '*.json' -File |
        Where-Object BaseName -ne 'xutils-all' | Sort-Object BaseName | Select-Object -ExpandProperty BaseName)
    if (!$tools.Count) { throw '清单中没有单品' }
    return $tools
}
$sourceApps = @(Get-BucketTools $Stage)
$parent = [IO.Path]::GetFullPath("$PSScriptRoot\..\..\.ci-local")
if ((Test-Path -LiteralPath $parent) -and (Get-Item -LiteralPath $parent -Force).LinkType) {
    throw '临时目录不能指向其他位置'
}
$root = Join-Path $parent ("scoop-" + [guid]::NewGuid().ToString('N').Substring(0, 12))
$core = "$root\apps\scoop\current"
$bucket = "$root\buckets\xutils\bucket"

function Invoke-IsolatedScoop([string[]]$Arguments, [switch]$ExpectBadHash) {
    # 每次使用新进程。用只读别名隔离 Scoop 的注册表接口，保留原始安装和 shim 创建流程。
    $command = @'
$ErrorActionPreference = 'Stop'
function Read-PrivatePath([string]$Name, [switch]$Global) {
    if ($Name -ne 'PATH') { throw "不允许读取持久变量 $Name" }
    return $env:PATH
}
function Assert-InstalledVersion([string]$Name, [string]$ExpectedVersion, [string]$ActualVersion, [int]$ExitCode) {
    if ($ExitCode -ne 0 -or $ActualVersion.Trim() -cne "$Name $ExpectedVersion") {
        throw "$Name 入口身份不匹配 $ActualVersion"
    }
}
function Deny-PersistentWrite { throw '不允许写入任何持久变量' }
function Deny-ExternalAccess { throw '只允许使用本地附件' }
function Confirm-LocalAsset([uri]$Url) {
    if (!$Url.IsFile -or $Url.IsUnc -or (Split-Path -LiteralPath $Url.LocalPath) -ne "$env:SCOOP\assets") {
        throw '下载目标必须是隔离目录内的文件'
    }
    return $Url.AbsoluteUri
}
Set-Alias -Name Get-EnvVar -Value Read-PrivatePath -Option AllScope,ReadOnly
Set-Alias -Name Set-EnvVar -Value Deny-PersistentWrite -Option AllScope,ReadOnly
Set-Alias -Name handle_special_urls -Value Confirm-LocalAsset -Option AllScope,ReadOnly
foreach ($method in 'Invoke-WebRequest','Invoke-RestMethod','Invoke-Git','Get-GitHubToken') {
    Set-Alias -Name $method -Value Deny-ExternalAccess -Option AllScope,ReadOnly
}
$parameters = @($env:XUTILS_ARGUMENTS | ConvertFrom-Json)
if ($parameters[0] -eq 'verify') {
    foreach ($name in $parameters[1..($parameters.Count - 1)]) {
        $installed = Get-Content "$env:SCOOP\buckets\xutils\bucket\$name.json" -Raw | ConvertFrom-Json
        $version = (& "$env:SCOOP\shims\$name.exe" --version) -join ' '
        Assert-InstalledVersion $name $installed.version $version $LASTEXITCODE
        & "$env:SCOOP\shims\$name.exe" --help | Out-Null
        if ($LASTEXITCODE) { throw "$name --help 失败" }
    }
} else {
    & "$env:SCOOP\apps\scoop\current\bin\scoop.ps1" @parameters
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
'@
    $start = [Diagnostics.ProcessStartInfo]::new("$PSHOME\pwsh.exe")
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $start.RedirectStandardError = $ExpectBadHash.IsPresent
    $start.Environment.Clear()
    foreach ($key in 'SystemRoot','WINDIR','ComSpec','PATHEXT','PROCESSOR_ARCHITECTURE','NUMBER_OF_PROCESSORS') {
        $start.Environment[$key] = [Environment]::GetEnvironmentVariable($key)
    }
    $settings = @{
        PATH = "$root\shims;$env:SystemRoot\System32;$env:SystemRoot"
        TEMP = "$root\tmp"; TMP = "$root\tmp"; USERPROFILE = "$root\home"; HOME = "$root\home"
        APPDATA = "$root\home\Roaming"; LOCALAPPDATA = "$root\home\Local"
        SCOOP = $root; SCOOP_GLOBAL = "$root\global"; SCOOP_CACHE = "$root\cache"
        XDG_CONFIG_HOME = "$root\config"; GIT_CONFIG_GLOBAL = "$root\home\.gitconfig"
        GIT_CONFIG_NOSYSTEM = '1'; GIT_ALLOW_PROTOCOL = 'file'; POWERSHELL_TELEMETRY_OPTOUT = '1'
        POWERSHELL_UPDATECHECK = 'Off'; PSModuleAnalysisCachePath = "$root\tmp\modules"
        PSModulePath = "$PSHOME\Modules"; DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        XUTILS_ARGUMENTS = (ConvertTo-Json -InputObject $Arguments -Compress)
    }
    foreach ($key in $settings.Keys) { $start.Environment[$key] = $settings[$key] }
    foreach ($arg in '-NoProfile','-NonInteractive','-Command',$command) { $start.ArgumentList.Add($arg) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        if ($ExpectBadHash) {
            $output = $child.StandardOutput.ReadToEndAsync()
            $errors = $child.StandardError.ReadToEndAsync()
        }
        if (!$child.WaitForExit(120000)) { $child.Kill($true); $child.WaitForExit(); throw 'Scoop 测试超时' }
        if ($ExpectBadHash) {
            if (!$child.ExitCode -or ($output.Result + $errors.Result) -notmatch 'Hash check failed') {
                throw 'Scoop 未按预期拒绝错误的 SHA256'
            }
            return
        }
        if ($child.ExitCode) { throw "子进程 $($Arguments[0]) 退出 $($child.ExitCode)" }
    } finally {
        $child.Dispose()
    }
}

function Copy-LocalManifest([string]$Name, [switch]$Old, [switch]$BadHash) {
    if ($Name -cnotmatch '^(xutils-all|[a-z][a-z0-9]{1,30})$' -or $Name -eq 'scoop') {
        throw "无效的应用 $Name"
    }
    $source = if ($Old) { $PreviousStage } else { $Stage }
    $json = Get-Content -LiteralPath "$source\bucket\$Name.json" -Raw
    if (!(Test-Json -Json $json -SchemaFile "$ScoopSource\schema.json")) { throw "$Name 清单校验失败" }
    $manifest = $json | ConvertFrom-Json -AsHashtable
    $arch = $manifest.architecture.'64bit'
    $version = $manifest.version
    $allowed = @('version','description','homepage','license','architecture')
    if ($Name -eq 'xutils-all') {
        $allowed += 'depends','notes'
        $expected = Get-BucketTools $source | ForEach-Object { "xutils/$_" }
        if (($manifest.depends -join ',') -cne ($expected -join ',')) { throw '套装依赖不匹配' }
    } else {
        $allowed += 'bin', 'suggest'
        if ($manifest.ContainsKey('suggest') -and ($manifest.suggest.Count -ne 1 -or
            $manifest.suggest.vcredist -cne 'extras/vcredist2022')) { throw "$Name 运行库建议异常" }
        if ($manifest.bin -isnot [string] -or $manifest.bin -cne "bin\$Name.exe") { throw "$Name 命令入口不匹配" }
    }
    if (($manifest.Keys | Where-Object { $_ -cnotin $allowed }) -or $manifest.architecture.Count -ne 1 -or
        $arch.Count -ne 2 -or !$arch.url -or !$arch.hash -or $version -notmatch '^\d+\.\d+\.\d+$') {
        throw "$Name 包含未授权的安装指令或结构异常"
    }
    $asset = "$Name-$version-windows-x64.zip"
    $prefix = '^https://github\.com/arooky/scoop-xutils/releases/download/xutils-v\d+\.\d+\.\d+/'
    if ($arch.url -isnot [string] -or $arch.hash -isnot [string] -or
        $arch.url -cnotmatch ($prefix + [regex]::Escape($asset) + '$')) {
        throw "$Name 下载地址与软件源和工具版本不符"
    }
    $zip = Join-Path "$root\assets" $asset
    # 更新时只重打版本变化的单品。未变的 ZIP 可从旧版或已下载的附件目录获取。
    $file = Join-Path "$source\assets" $asset
    if (!(Test-Path -LiteralPath $file) -and $PreviousStage) { $file = Join-Path "$PreviousStage\assets" $asset }
    if (!(Test-Path -LiteralPath $file) -and $Assets) { $file = Join-Path $Assets $asset }
    Copy-Item -LiteralPath $file -Destination $zip
    if ($arch.hash -ne (Get-FileHash -LiteralPath $zip).Hash) { throw "$Name 本地 SHA256 不匹配" }
    $arch.url = ([Uri]$zip).AbsoluteUri
    if ($BadHash) { $arch.hash = '0' * 64 }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$bucket\$Name.json" -Encoding utf8
    return $version
}

function Assert-InstalledSuite([string]$Version) {
    $current = Get-Item -LiteralPath "$root\apps\xutils-all\current"
    if ($current.ResolveLinkTarget($true).Name -cne $Version -or
        !(Test-Path -LiteralPath "$current\README.zh-CN.md")) { throw "未安装 xutils-all $Version" }
}

New-Item -ItemType Directory -Path $root | Out-Null
try {
    New-Item -ItemType Directory -Path $core,$bucket,"$root\shims","$root\tmp","$root\home","$root\assets" | Out-Null
    foreach ($item in 'bin','lib','libexec','supporting','buckets.json','CHANGELOG.md') {
        Copy-Item -LiteralPath "$ScoopSource\$item" -Destination $core -Recurse
    }
    @{ last_update = [DateTime]::Now.ToString('o'); 'aria2-enabled' = $false } |
        ConvertTo-Json | Set-Content -LiteralPath "$root\config.json"
    $previous = @{}
    $removed = @()
    if ($PreviousStage) {
        $oldApps = @(Get-BucketTools $PreviousStage)
        foreach ($name in $oldApps + 'xutils-all') {
            $previous[$name] = Copy-LocalManifest $name -Old
        }
        Invoke-IsolatedScoop @('install','-u','xutils/xutils-all')
        Assert-InstalledSuite $previous['xutils-all']
        Invoke-IsolatedScoop (@('verify') + $oldApps)
        $removed = @($oldApps | Where-Object { $_ -notin $sourceApps })
        foreach ($name in $removed) { Remove-Item -LiteralPath "$bucket\$name.json" }
    }
    $upgrades = @()
    $versions = @{}
    foreach ($name in $sourceApps + 'xutils-all') {
        $versions[$name] = Copy-LocalManifest $name
        if (!$previous.ContainsKey($name)) { continue }
        $current = $versions[$name]
        $old = $previous[$name]
        if ([version]$old -gt [version]$current) { throw "$name 版本倒退" }
        if ($old -eq $current) {
            if ((Get-FileHash -LiteralPath "$PreviousStage\bucket\$name.json").Hash -ne
                (Get-FileHash -LiteralPath "$Stage\bucket\$name.json").Hash) { throw "$name 同版本清单变化" }
        } elseif ($name -ne 'xutils-all') {
            $upgrades += $name
        }
    }
    if ($upgrades.Count) {
        Invoke-IsolatedScoop (@('update') + $upgrades)
        Invoke-IsolatedScoop (@('verify') + $upgrades)
    }
    $single = $sourceApps[0]
    if (!$PreviousStage) {
        Invoke-IsolatedScoop @('install','-u',"xutils/$single")
        Invoke-IsolatedScoop @('verify',$single)
        Invoke-IsolatedScoop @('install','-u','xutils/xutils-all')
    } elseif ($previous['xutils-all'] -ne $versions['xutils-all']) {
        Invoke-IsolatedScoop @('update','xutils-all')
    }
    Assert-InstalledSuite $versions['xutils-all']
    Invoke-IsolatedScoop (@('verify') + $sourceApps)
    Invoke-IsolatedScoop @('uninstall','xutils-all')
    if (Test-Path "$root\apps\xutils-all") { throw '套装卸载不完整' }
    $installed = $sourceApps + $removed
    foreach ($name in $installed) {
        if (!(Test-Path "$root\shims\$name.exe")) { throw "卸载套装时误删单品 $name" }
    }
    if ($installed.Count -gt 1) {
        Invoke-IsolatedScoop (@('uninstall') + @($installed | Select-Object -Skip 1))
        Invoke-IsolatedScoop @('verify',$single)
    }
    Invoke-IsolatedScoop @('uninstall',$single)
    if ((Get-ChildItem "$root\shims" -Force) -or (Get-ChildItem "$root\apps" -Exclude 'scoop' -Force)) {
        throw '卸载后残留单品或入口'
    }
    $null = Copy-LocalManifest $single -BadHash
    Invoke-IsolatedScoop @('install','-u',"xutils/$single") -ExpectBadHash
    if ((Test-Path "$root\apps\$single\current") -or (Test-Path "$root\shims\$single.exe")) { throw '错误包仍然生效' }
    Write-Output "离线 Scoop 通过。安装并实跑 $($sourceApps.Count) 个单品，真实升级 $($upgrades.Count) 个，卸载完整，错误摘要被拒绝。"
} finally {
    if ((Resolve-Path -LiteralPath $root).Path -ne $root -or (Split-Path $root -Parent) -ne $parent -or
        (Get-Item -LiteralPath $root).LinkType) { throw "清理路径异常，保留 $root" }
    # Scoop 给 current 链接设置只读。失败后先检查并单独解除链接，避免遍历到目录外。
    foreach ($link in Get-ChildItem -LiteralPath $root -Recurse -Force -Attributes ReparsePoint) {
        if ($link.LinkType -ne 'Junction' -or $link.Name -ne 'current' -or
            $link.Parent.Parent.FullName -ne "$root\apps" -or
            (Split-Path $link.Target -Parent) -ne $link.Parent.FullName) {
            throw "发现意外链接，保留 $root"
        }
        & "$env:SystemRoot\System32\attrib.exe" -R /L $link.FullName
        if ($LASTEXITCODE) { throw "无法解除只读，保留 $root" }
        Remove-Item -LiteralPath $link.FullName -Force
    }
    Remove-Item -LiteralPath $root -Recurse -Force
}
