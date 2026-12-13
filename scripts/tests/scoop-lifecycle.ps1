#Requires -Version 7.4
# 只对本地可信的渠道预览运行。用 Scoop 副本及 file: 链接，禁止写入持久环境。
param(
    [Parameter(Mandatory)][string]$Stage,
    [string]$ScoopSource
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw '此测试仅适用 Windows x64' }
if (!$ScoopSource) {
    $shim = (Get-Command scoop.ps1 -CommandType ExternalScript).Source
    $ScoopSource = Join-Path (Split-Path $shim -Parent) '..\apps\scoop\current'
}
$ScoopSource = (Resolve-Path -LiteralPath $ScoopSource).Path
$Stage = (Resolve-Path -LiteralPath $Stage).Path
$sourceBucket = Join-Path $Stage 'repo\bucket'
$sourceApps = @(Get-ChildItem $sourceBucket -Filter '*.json' -File |
    Where-Object BaseName -ne 'xutils-all' | Sort-Object BaseName | Select-Object -ExpandProperty BaseName)
if ($sourceApps.Count -ne 30 -or $sourceApps -notcontains 'hashx') { throw '需要完整的 30 个工具' }
$parent = [IO.Path]::GetFullPath("$PSScriptRoot\..\..\.ci-local")
$root = Join-Path $parent ("scoop-" + [guid]::NewGuid().ToString('N').Substring(0, 12))
$core = "$root\apps\scoop\current"
$bucket = "$root\buckets\xutils\bucket"

function Invoke-IsolatedScoop([string[]]$Arguments) {
    # 每次使用新进程。用只读别名隔离 Scoop 的注册表接口，保留原始安装和 shim 创建流程。
    $command = @'
$ErrorActionPreference = 'Stop'
function Read-PrivatePath([string]$Name, [switch]$Global) {
    if ($Name -ne 'PATH') { throw "不允许读取持久变量 $Name" }
    return $env:PATH
}
function Deny-PersistentWrite { throw '不允许写入任何持久变量' }
Set-Alias -Name Get-EnvVar -Value Read-PrivatePath -Option AllScope,ReadOnly
Set-Alias -Name Set-EnvVar -Value Deny-PersistentWrite -Option AllScope,ReadOnly
$parameters = @($env:XUTILS_ARGUMENTS | ConvertFrom-Json)
if ($parameters[0] -eq 'verify') {
    foreach ($name in $parameters[1..($parameters.Count - 1)]) {
        $installed = Get-Content "$env:SCOOP\buckets\xutils\bucket\$name.json" -Raw | ConvertFrom-Json
        $version = (& "$env:SCOOP\shims\$name.exe" --version) -join ' '
        if ($LASTEXITCODE -ne 0 -or !$version.Contains($installed.version)) {
            throw "$name 入口版本不匹配 $version"
        }
    }
} else {
    & "$env:SCOOP\apps\scoop\current\bin\scoop.ps1" @parameters
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
'@
    $start = [Diagnostics.ProcessStartInfo]::new("$PSHOME\pwsh.exe")
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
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
        XUTILS_ARGUMENTS = (ConvertTo-Json -InputObject $Arguments -Compress)
    }
    foreach ($key in $settings.Keys) { $start.Environment[$key] = $settings[$key] }
    foreach ($arg in '-NoProfile','-NonInteractive','-Command',$command) { $start.ArgumentList.Add($arg) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        if (!$child.WaitForExit(120000)) { $child.Kill($true); $child.WaitForExit(); throw 'Scoop 测试超时' }
        if ($child.ExitCode) { throw "子进程 $($Arguments[0]) 退出 $($child.ExitCode)" }
    } finally {
        $child.Dispose()
    }
}

function Copy-LocalManifest([string]$Name, [switch]$Old) {
    if ($Name -cnotmatch '^(xutils-all|[a-z][a-z0-9]{1,30})$' -or $Name -eq 'scoop') {
        throw "无效的应用 $Name"
    }
    $json = Get-Content "$sourceBucket\$Name.json" -Raw
    if (!(Test-Json -Json $json -SchemaFile "$ScoopSource\schema.json")) { throw "$Name 清单校验失败" }
    $manifest = $json | ConvertFrom-Json -AsHashtable
    $arch = $manifest.architecture.'64bit'
    $version = $manifest.version
    $allowed = @('version','description','homepage','license','architecture')
    if ($Name -eq 'xutils-all') {
        $allowed += 'depends','notes'
        $expected = $sourceApps | ForEach-Object { "xutils/$_" }
        if (($manifest.depends -join ',') -cne ($expected -join ',')) { throw '套装依赖不匹配' }
    } else {
        $allowed += 'bin'
        if ($manifest.bin -cne "bin\$Name.exe") { throw "$Name 命令入口不匹配" }
    }
    if (($manifest.Keys | Where-Object { $_ -cnotin $allowed }) -or $manifest.architecture.Count -ne 1 -or
        $arch.Count -ne 2 -or !$arch.url -or !$arch.hash -or $version -notmatch '^\d+\.\d+\.\d+$') {
        throw "$Name 包含未授权的安装指令或结构异常"
    }
    $zip = Join-Path $Stage "site\downloads\$Name\$version\windows-x64.zip"
    if ($arch.hash -ne (Get-FileHash -LiteralPath $zip).Hash) { throw "$Name 本地 SHA256 不匹配" }
    $arch.url = ([Uri]$zip).AbsoluteUri
    if ($Old) { $manifest.version = '0.0.0' }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$bucket\$Name.json" -Encoding utf8
    return $version
}

New-Item -ItemType Directory -Path $root | Out-Null
try {
    New-Item -ItemType Directory -Path $core,$bucket,"$root\shims","$root\tmp","$root\home" | Out-Null
    foreach ($item in 'bin','lib','libexec','supporting','buckets.json','CHANGELOG.md') {
        Copy-Item -LiteralPath "$ScoopSource\$item" -Destination $core -Recurse
    }
    @{ last_update = [DateTime]::Now.ToString('o'); 'aria2-enabled' = $false } |
        ConvertTo-Json | Set-Content -LiteralPath "$root\config.json"
    foreach ($name in ($sourceApps + 'xutils-all')) { $null = Copy-LocalManifest $name -Old:($name -eq 'hashx') }
    # 同一实物模拟低版本记录，仅检查 Scoop 升级流程。升级后再通过全量套装检查全部入口。
    Invoke-IsolatedScoop @('install','-u','xutils/hashx')
    if (!(Test-Path "$root\apps\hashx\0.0.0\bin\hashx.exe")) { throw '未安装升级夹具' }
    $target = Copy-LocalManifest 'hashx'
    Invoke-IsolatedScoop @('update','hashx')
    if (!(Test-Path "$root\apps\hashx\$target\bin\hashx.exe")) { throw '未升级到目标版本' }
    Invoke-IsolatedScoop @('install','-u','xutils/xutils-all')
    if (!(Test-Path "$root\apps\xutils-all\current\README.zh-CN.md")) { throw '未安装套装' }
    Invoke-IsolatedScoop (@('verify') + $sourceApps)
    Invoke-IsolatedScoop @('uninstall','xutils-all')
    if (Test-Path "$root\apps\xutils-all") { throw '套装卸载不完整' }
    foreach ($name in $sourceApps) {
        if (!(Test-Path "$root\shims\$name.exe")) { throw "卸载套装时误删单品 $name" }
    }
    Invoke-IsolatedScoop (@('uninstall') + $sourceApps)
    if ((Get-ChildItem "$root\shims" -Force) -or (Get-ChildItem "$root\apps" -Exclude 'scoop' -Force)) {
        throw '卸载后残留单品或入口'
    }
    Write-Output '离线 Scoop 测试通过，已验证单品安装、模拟低版本升级、套装安装、30 个命令入口与卸载。'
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
