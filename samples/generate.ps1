#Requires -Version 7
<#
.SYNOPSIS
    生成 xutils 统一测试夹具（手工探索 / smoke / 演示共用，幂等）。

.DESCRIPTION
    默认输出到 samples/fixtures/（已被根 .gitignore 忽略）。用 -OutputRoot 可生成到仓库外的独立目录，
    让并行会话、worktree 或自动化各用一份，互不覆盖。

    场景（-Scenario 可多选，默认 all；-List 查看清单）：
      tree    深层嵌套目录树（≥5 层，.cpp/.hpp/.md/.tar.gz）
      names   特殊文件名（空格、中文、Unicode、emoji、多扩展名、大小写、点开头）
      links   junction、目录/文件 symlink（相对目标）；无权限时跳过并记入 manifest
      bin     whichx 假命令 stub（bin1/ bin2/ 同名影子）+ env-snapshot.json
      json    jsoncheck 合法/非法 JSON
      kv      kvx 的 .env / INI / TOML 子集
      envx    envx --file 的 KEY=VALUE
      logx    文本日志（续行、中文、多文件、相对时间窗）
      text    编码与换行（UTF-8/BOM/UTF-16/GB18030/Latin-1/非法 UTF-8、LF/CRLF/CR/混合、超长行、diff 对）
      binary  文件头样本（PNG/ZIP/GZIP/ELF/Mach-O/WASM/WebP/BMP/TIFF/PDF、伪随机块）
      empty   空文件、空目录、仅含空目录的树、仅空白文件
      sizes   已知字节数的文件（0/1/1023/1024/1MiB/嵌套）与硬链接
      times   固定与相对 mtime 的文件（2020、2024、2 小时前、5 分钟前、未来 1 天）
      git     隔离配置生成的小型 git 仓库（固定作者与日期、未提交改动、未跟踪与被忽略文件）

    根目录另写 manifest.json（场景、路径、适用工具、状态、平台能力）与 .xutils-fixtures 标记。
    所有内容都是合成数据：不读取真实密钥、不改用户环境与 git 全局配置。

    安全约束：
      - 只清空带 .xutils-fixtures 标记的目录（默认目录兼容旧版无标记）或空目录；
      - 拒绝盘符根、仓库根及其祖先、家目录及其祖先、临时目录本身，仓库内只允许默认目录；
      - 链接只摘除链接本身，从不进入其目标。

.PARAMETER OutputRoot
    夹具根目录，默认 samples/fixtures。

.PARAMETER Scenario
    只重建指定场景（其余场景与 manifest 记录保留），默认 all（清空后全部重建）。

.PARAMETER Clean
    校验安全后删除整个夹具根目录并退出。

.PARAMETER List
    列出场景、路径与适用工具后退出，不写任何文件。

.EXAMPLE
    pwsh samples/generate.ps1

.EXAMPLE
    pwsh samples/generate.ps1 -Scenario text,binary

.EXAMPLE
    pwsh samples/generate.ps1 -OutputRoot $env:TEMP/xutils-fixtures-run1

.EXAMPLE
    pwsh samples/generate.ps1 -OutputRoot $env:TEMP/xutils-fixtures-run1 -Clean
#>
[CmdletBinding()]
param(
    [string] $OutputRoot,
    [ValidateSet('all', 'tree', 'names', 'links', 'bin', 'json', 'kv', 'envx', 'logx', 'text', 'binary', 'empty', 'sizes', 'times', 'git')]
    [string[]] $Scenario = @('all'),
    [switch] $Clean,
    [switch] $List
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

# ---- 路径基准（脚本位置推导，不依赖当前工作目录） ----
$SamplesRoot = $PSScriptRoot
$RepoRoot = Split-Path -Parent $SamplesRoot
$DefaultRoot = Join-Path $SamplesRoot 'fixtures'
$MarkerName = '.xutils-fixtures'
$ManifestName = 'manifest.json'
$Sep = [System.IO.Path]::DirectorySeparatorChar
$PathComparison = if ($IsWindows) { [System.StringComparison]::OrdinalIgnoreCase } else { [System.StringComparison]::Ordinal }
$Utf8NoBom = [System.Text.UTF8Encoding]::new($false)

$script:Root = $null
$script:Summary = [System.Collections.Generic.List[pscustomobject]]::new()
$script:Capabilities = [ordered]@{}
$script:Outcome = $null

# ---------------------------------------------------------------- 通用工具

function Add-Summary {
    param(
        [Parameter(Mandatory)][string] $Category,
        [Parameter(Mandatory)][string] $Detail,
        [Parameter(Mandatory)][string] $Status
    )
    $script:Summary.Add([pscustomobject]@{
        类别 = $Category
        内容 = $Detail
        状态 = $Status
    })
}

function Add-ScenarioNote {
    param(
        [Parameter(Mandatory)][string] $Note,
        [switch] $Degraded
    )
    $script:Outcome.Notes.Add($Note)
    if ($Degraded) {
        $script:Outcome.Status = 'partial'
        Write-Warning $Note
    }
}

function Get-NormalizedPath {
    param([Parameter(Mandatory)][string] $Path)
    $full = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path))
    $root = [System.IO.Path]::GetPathRoot($full)
    if ($full.Length -gt $root.Length) {
        $full = $full.TrimEnd('\', '/')
    }
    return $full
}

function Test-SamePath {
    param([string] $Left, [string] $Right)
    return [string]::Equals($Left, $Right, $PathComparison)
}

function Test-PathUnder {
    param([string] $Child, [string] $Parent)
    return $Child.StartsWith($Parent.TrimEnd('\', '/') + $Sep, $PathComparison)
}

# 读条目自身属性（不跟随链接）；不存在时返回 $null。悬空链接也能读到。
function Get-EntryAttributes {
    param([Parameter(Mandatory)][string] $Path)
    try {
        return [System.IO.File]::GetAttributes($Path)
    }
    catch {
        $inner = if ($_.Exception.InnerException) { $_.Exception.InnerException } else { $_.Exception }
        if ($inner -is [System.IO.FileNotFoundException] -or $inner -is [System.IO.DirectoryNotFoundException]) {
            return $null
        }
        throw
    }
}

function Test-LinkAttributes {
    param([System.IO.FileAttributes] $Attributes)
    return $Attributes.HasFlag([System.IO.FileAttributes]::ReparsePoint)
}

# 删除单个条目：链接只摘链接本身；普通目录先删子项再删自身。
function Remove-FixtureEntry {
    param([Parameter(Mandatory)][string] $Path)
    $attr = Get-EntryAttributes $Path
    if ($null -eq $attr) {
        return
    }
    $isDir = $attr.HasFlag([System.IO.FileAttributes]::Directory)
    if (Test-LinkAttributes $attr) {
        # Windows 目录链接（junction / 目录 symlink）须用 RemoveDirectory；Unix 上 unlink 即可
        if ($IsWindows -and $isDir) { [System.IO.Directory]::Delete($Path, $false) }
        else { [System.IO.File]::Delete($Path) }
        return
    }
    if ($isDir) {
        foreach ($child in [System.IO.Directory]::GetFileSystemEntries($Path)) {
            Remove-FixtureEntry $child
        }
        [System.IO.Directory]::Delete($Path, $false)
        return
    }
    # git 对象等只读文件在 Windows 上需先去掉只读位
    if ($attr.HasFlag([System.IO.FileAttributes]::ReadOnly)) {
        [System.IO.File]::SetAttributes($Path, $attr -band -bnot [System.IO.FileAttributes]::ReadOnly)
    }
    [System.IO.File]::Delete($Path)
}

# 统计非目录条目数（链接计 1，不进入目标）
function Measure-FixtureEntry {
    param([Parameter(Mandatory)][string] $Path)
    $attr = Get-EntryAttributes $Path
    if ($null -eq $attr) {
        return 0
    }
    if ((Test-LinkAttributes $attr) -or -not $attr.HasFlag([System.IO.FileAttributes]::Directory)) {
        return 1
    }
    $count = 0
    foreach ($child in [System.IO.Directory]::GetFileSystemEntries($Path)) {
        $count += Measure-FixtureEntry $child
    }
    return $count
}

function Assert-SafeOutputRoot {
    param(
        [Parameter(Mandatory)][string] $Root,
        [bool] $IsDefault
    )
    if (Test-SamePath $Root ([System.IO.Path]::GetPathRoot($Root))) {
        throw "拒绝使用 $Root 作为夹具根：它是文件系统根目录"
    }
    $guards = @($RepoRoot, $HOME, [System.IO.Path]::GetTempPath()) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    foreach ($guard in $guards) {
        $normalized = Get-NormalizedPath $guard
        if ((Test-SamePath $Root $normalized) -or (Test-PathUnder $normalized $Root)) {
            throw "拒绝使用 $Root 作为夹具根：它是 $normalized 本身或其上级目录"
        }
    }
    if ((Test-PathUnder $Root $RepoRoot) -and -not $IsDefault) {
        throw "仓库内只允许默认夹具目录 $DefaultRoot（已被 .gitignore 忽略）；其他位置请放到仓库外"
    }

    $attr = Get-EntryAttributes $Root
    if ($null -eq $attr) {
        return
    }
    if (Test-LinkAttributes $attr) {
        throw "拒绝使用 $Root 作为夹具根：它本身是链接，清理可能影响链接目标"
    }
    if (-not $attr.HasFlag([System.IO.FileAttributes]::Directory)) {
        throw "拒绝使用 $Root 作为夹具根：它是已存在的文件"
    }
    $hasMarker = [System.IO.File]::Exists((Join-Path $Root $MarkerName))
    $isEmpty = -not [System.IO.Directory]::EnumerateFileSystemEntries($Root).GetEnumerator().MoveNext()
    if (-not ($hasMarker -or $IsDefault -or $isEmpty)) {
        throw "拒绝清理 $Root：目录非空且没有 $MarkerName 标记，可能不是生成器产物"
    }
}

function Join-FixturePath {
    param(
        [Parameter(Mandatory)][string] $Base,
        [Parameter(Mandatory)][string] $Relative
    )
    return [System.IO.Path]::Combine($Base, ($Relative -replace '[\\/]', [string]$Sep))
}

function New-FixtureDirectory {
    param([Parameter(Mandatory)][string] $Path)
    [void][System.IO.Directory]::CreateDirectory($Path)
    return $Path
}

<#
    写 UTF-8 无 BOM 文本。默认把 CRLF 归一为 LF：脚本文件本身在 Windows 检出时可能是 CRLF，
    不归一的话 here-string 夹具会随检出方式变化；需要 CRLF 的夹具显式写 `r`n 并加 -KeepEol。
#>
function New-FixtureFile {
    param(
        [Parameter(Mandatory)][string] $Path,
        [string] $Content = '',
        [switch] $KeepEol
    )
    if (-not $KeepEol) {
        $Content = $Content -replace "`r`n", "`n"
    }
    [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($Path))
    [System.IO.File]::WriteAllText($Path, $Content, $Utf8NoBom)
    return $Path
}

function New-FixtureBytes {
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][AllowEmptyCollection()][byte[]] $Bytes
    )
    [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($Path))
    [System.IO.File]::WriteAllBytes($Path, $Bytes)
    return $Path
}

# 字节 i 的值为 i % 251：长度相同则内容相同，便于哈希与大小断言
function New-PatternBytes {
    param([Parameter(Mandatory)][int] $Length)
    $bytes = [byte[]]::new($Length)
    $seed = [Math]::Min($Length, 251)
    for ($i = 0; $i -lt $seed; $i++) {
        $bytes[$i] = [byte]$i
    }
    # 已填长度始终是 251 的倍数，整段复制可保持 i % 251 规律
    $filled = $seed
    while ($filled -lt $Length) {
        $count = [Math]::Min($filled, $Length - $filled)
        [System.Array]::Copy($bytes, 0, $bytes, $filled, $count)
        $filled += $count
    }
    return , $bytes
}

function Set-UnixExecutable {
    param([Parameter(Mandatory)][string] $Path)
    if (-not $IsWindows) {
        [System.IO.File]::SetUnixFileMode($Path, [System.IO.UnixFileMode]'UserRead, UserWrite, UserExecute, GroupRead, GroupExecute, OtherRead, OtherExecute')
    }
}

# ---------------------------------------------------------------- tree/
function New-TreeFixture {
    $tree = New-FixtureDirectory (Join-FixturePath $script:Root 'tree')
    # src/core/engine/parser/lexer —— 自 tree/ 起 5 层
    [void](New-FixtureFile (Join-FixturePath $tree 'src/core/engine/parser/lexer/token.cpp') "// 词法记号实现（夹具占位）`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'src/core/engine/parser/lexer/token.hpp') "// 词法记号声明（夹具占位）`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'src/core/engine/parser/parser.cpp') "// 语法分析实现（夹具占位）`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'src/core/engine/engine.cpp') "// 引擎实现（夹具占位）`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'src/main.cpp') "int main() { return 0; }`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'docs/api/v1/reference/index.md') "# API 参考（夹具占位）`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'docs/README.md') "# 文档根（夹具占位）`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'build/Debug/obj/x64/artifacts/app.tar.gz') "夹具占位归档`n")
    [void](New-FixtureFile (Join-FixturePath $tree 'build/release-notes.md') "# 发布说明（夹具占位）`n")

    $dirs = (Get-ChildItem -LiteralPath $tree -Recurse -Directory).Count
    $files = (Get-ChildItem -LiteralPath $tree -Recurse -File).Count
    Add-Summary 'tree' "$dirs 个子目录 / $files 个文件（最深 src/core/engine/parser/lexer）" '已生成'
}

# ---------------------------------------------------------------- names/
<#
    NTFS 大小写不敏感，无法同时放 Main.TXT 与 main.txt——只放 Main.TXT，
    用小写 main.txt 查询即可检验 resolve 的真实大小写还原与 same --ci。
#>
function New-NamesFixture {
    $names = New-FixtureDirectory (Join-FixturePath $script:Root 'names')
    $items = @(
        'with space.txt',
        'trailing space .txt',
        '中文文件名.txt',
        'café-naïve.md',
        "emoji-$([char]::ConvertFromUtf32(0x1F680))-file.txt",
        'archive.tar.gz',
        'nested.archive.tar.bz2',
        'Main.TXT',
        'dash-leading.md',
        '.hidden-dotfile'
    )
    foreach ($name in $items) {
        [void](New-FixtureFile (Join-Path $names $name) "夹具占位：$name`n")
    }
    [void](New-FixtureFile (Join-FixturePath $names 'dir with space/子目录/file.txt') "夹具占位`n")
    Add-Summary 'names' "$($items.Count) 个特殊命名文件 + 'dir with space/子目录'" '已生成'
}

# ---------------------------------------------------------------- links/
<#
    symlink 用相对目标，夹具根整体移动后仍然有效；Windows 需管理员或开发者模式，失败时跳过。
    junction 仅 Windows 有，普通用户即可创建。smoke 按文件是否存在决定是否跳过对应用例。
#>
function New-LinksFixture {
    $links = New-FixtureDirectory (Join-FixturePath $script:Root 'links')
    $target = New-FixtureDirectory (Join-Path $links 'real-target')
    [void](New-FixtureFile (Join-Path $target 'payload.txt') "链接目标文件（夹具占位）`n")
    [void](New-FixtureFile (Join-FixturePath $target 'nested/deep.txt') "链接目标深层文件（夹具占位）`n")

    if ($IsWindows) {
        try {
            [void](New-Item -ItemType Junction -Path (Join-Path $links 'junction-to-target') -Target $target)
            $script:Capabilities['junction'] = $true
            Add-Summary 'links' 'junction-to-target → real-target' '已生成'
        }
        catch {
            $script:Capabilities['junction'] = $false
            Add-ScenarioNote "创建 junction 失败，已跳过：$($_.Exception.Message)" -Degraded
            Add-Summary 'links' 'junction-to-target' '已跳过：创建失败'
        }
    }
    else {
        $script:Capabilities['junction'] = $false
        Add-ScenarioNote 'junction 仅 Windows 支持，本平台不生成 junction-to-target'
    }

    try {
        [void][System.IO.Directory]::CreateSymbolicLink((Join-Path $links 'symlink-to-target'), 'real-target')
        $script:Capabilities['symlink_dir'] = $true
        Add-Summary 'links' 'symlink-to-target → real-target（相对）' '已生成'
    }
    catch {
        $script:Capabilities['symlink_dir'] = $false
        Add-ScenarioNote "创建目录 symlink 失败（需管理员或开发者模式），已跳过：$($_.Exception.Message)" -Degraded
        Add-Summary 'links' 'symlink-to-target（目录 symlink）' '已跳过：无权限'
    }

    try {
        [void][System.IO.File]::CreateSymbolicLink((Join-Path $links 'symlink-to-file.txt'), "real-target$($Sep)payload.txt")
        $script:Capabilities['symlink_file'] = $true
        Add-Summary 'links' 'symlink-to-file.txt → real-target/payload.txt（相对）' '已生成'
    }
    catch {
        $script:Capabilities['symlink_file'] = $false
        Add-ScenarioNote "创建文件 symlink 失败（需管理员或开发者模式），已跳过：$($_.Exception.Message)" -Degraded
        Add-Summary 'links' 'symlink-to-file.txt（文件 symlink）' '已跳过：无权限'
    }
}

# ---------------------------------------------------------------- bin/ + env-snapshot.json
<#
    bin1/ 与 bin2/ 放同名 hellox 家族，制造 PATH 影子重名。Windows 上 .exe 复制系统小体积 PE，
    让 --trace / --probe-version 有真实数据；Unix 上另放带 shebang 的可执行 hellox / onlyx。
    whichx 只探测不执行，文本占位不影响命中判定。
#>
function New-BinFixture {
    $bin = New-FixtureDirectory (Join-FixturePath $script:Root 'bin')
    $stubSource = $null
    if ($IsWindows -and -not [string]::IsNullOrWhiteSpace($env:SystemRoot)) {
        $stubSource = @(
            (Join-Path $env:SystemRoot 'System32\hostname.exe'),
            (Join-Path $env:SystemRoot 'System32\whoami.exe'),
            (Join-Path $env:SystemRoot 'System32\where.exe')
        ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }

    $dirs = [System.Collections.Generic.List[string]]::new()
    foreach ($which in 1, 2) {
        $dir = New-FixtureDirectory (Join-Path $bin "bin$which")
        $dirs.Add($dir)
        $exe = Join-Path $dir 'hellox.exe'
        if ($stubSource) { Copy-Item -LiteralPath $stubSource -Destination $exe -Force }
        else { [void](New-FixtureFile $exe "占位 stub（非真实 PE），bin$which`n") }
        [void](New-FixtureFile (Join-Path $dir 'hellox.cmd') "@echo hellox stub bin$which`r`n" -KeepEol)
        [void](New-FixtureFile (Join-Path $dir 'hellox.ps1') "Write-Output 'hellox stub bin$which'`n")
        # 无扩展名：Windows 下不在 PATHEXT 中，用于观察候选筛选；Unix 上是可执行脚本
        $plain = New-FixtureFile (Join-Path $dir 'hellox') "#!/bin/sh`necho 'hellox stub bin$which'`n"
        Set-UnixExecutable $plain
        if ($which -eq 1) {
            $only = Join-Path $dir 'onlyx.exe'
            if ($stubSource) { Copy-Item -LiteralPath $stubSource -Destination $only -Force }
            else { [void](New-FixtureFile $only "占位 stub（非真实 PE）`n") }
            Set-UnixExecutable (New-FixtureFile (Join-Path $dir 'onlyx') "#!/bin/sh`necho 'onlyx stub'`n")
        }
    }
    $stubNote = if ($stubSource) { "（.exe 复制自 $stubSource）" } else { '（.exe 为文本占位）' }
    Add-Summary 'bin' "bin1/ bin2/ 各 4 个 hellox stub + bin1/onlyx $stubNote" '已生成'

    # whichx --env 快照只含 path / pathext；path 是生成时的绝对路径，换位置须重新生成
    $snapshot = [ordered]@{
        path    = ($dirs -join [System.IO.Path]::PathSeparator)
        pathext = '.COM;.EXE;.BAT;.CMD;.PS1'
    }
    [void](New-FixtureFile (Join-Path $script:Root 'env-snapshot.json') (($snapshot | ConvertTo-Json -Depth 3) + "`n"))
    Add-Summary 'env-snapshot.json' "path = $($snapshot.path)" '已生成'
}

# ---------------------------------------------------------------- json/
function New-JsonFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'json')
    [void](New-FixtureFile (Join-Path $dir 'valid-object.json') "{`"name`":`"xutils`",`"ok`":true,`"tags`":[`"a`",`"b`"]}`n")
    [void](New-FixtureFile (Join-Path $dir 'valid-array.json') "[1,2,3]`n")
    [void](New-FixtureFile (Join-Path $dir 'invalid-syntax.json') "{`"port`":8080,}`n")
    [void](New-FixtureFile (Join-Path $dir 'unicode.json') "{`"中文`":`"值`"}`n")
    [void](New-FixtureFile (Join-Path $dir 'crlf.json') "{`r`n  `"a`": 1`r`n}`r`n" -KeepEol)
    [void](New-FixtureFile (Join-Path $dir 'compact.json') "{`"name`":`"xutils`",`"ok`":true}`n")
    [void](New-FixtureFile (Join-Path $dir 'duplicate-keys.json') "{`"a`":1,`"a`":2}`n")
    Add-Summary 'json' 'valid-object / valid-array / invalid-syntax / unicode / crlf / compact / duplicate-keys' '已生成'
}

# ---------------------------------------------------------------- kv/
function New-KvFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'kv')
    $app = @"
# kvx sample
DB_HOST=localhost
DB_PORT=1433
PASSWORD=s3cret
RETRY=1
RETRY=2
GREETING=你好
"@
    $dev = @"
DEBUG=true
DB_HOST=localhost
LOG_LEVEL=debug
MOCK_SERVER=http://127.0.0.1
"@
    $prod = @"
DB_HOST=db.prod.example
LOG_LEVEL=info
TLS_CERT_PATH=/etc/certs/tls.pem
PASSWORD=prod-secret
"@
    $ini = @"
[database]
host=localhost
port=1433
"@
    $toml = @"
# kvx toml sample
[database]
host = "localhost"
port = 1433
enabled = true
ratio = 1.5
"@
    [void](New-FixtureFile (Join-Path $dir 'app.env') $app)
    [void](New-FixtureFile (Join-Path $dir 'dev.env') $dev)
    [void](New-FixtureFile (Join-Path $dir 'prod.env') $prod)
    [void](New-FixtureFile (Join-Path $dir 'crlf.env') "A=1`r`nB=2`r`n" -KeepEol)
    [void](New-FixtureFile (Join-Path $dir 'app.ini') $ini)
    [void](New-FixtureFile (Join-Path $dir 'app.toml') $toml)
    Add-Summary 'kv' 'app.env / app.ini / app.toml / dev.env / prod.env / crlf.env（全部为合成值）' '已生成'
}

# ---------------------------------------------------------------- envx/
function New-EnvxFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'envx')
    $dotenv = @"
# envx --file sample
FOO=bar

EMPTY=
GREETING=你好
"@
    [void](New-FixtureFile (Join-Path $dir '.env') $dotenv)
    Add-Summary 'envx' '.env（FOO / EMPTY / GREETING；无 export）' '已生成'
}

# ---------------------------------------------------------------- logx/
function New-LogxFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'logx')
    $app = @"
2026-07-27T17:10:00+08:00 INFO started
2026-07-27T17:25:00+08:00 DEBUG connecting to db
2026-07-27T17:30:15.291+08:00 [ERROR] connection refused
    at Worker.Run line 42
2026-07-27T17:35:00+08:00 WARN retrying
2026-07-27T17:45:00+08:00 INFO 完成
"@
    $worker = @"
2026-07-27T17:20:00+08:00 INFO worker up
2026-07-27T17:32:00+08:00 ERROR worker fail
2026-07-27T17:50:00+08:00 INFO worker done
"@
    $utc = [DateTime]::UtcNow
    $inWindow = $utc.AddMinutes(-1).ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ')
    $tooOld = $utc.AddHours(-2).ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ')
    $recent = "$tooOld WARN too-old`n$inWindow INFO recent-in-window"
    $appLf = $app -replace "`r`n", "`n"
    [void](New-FixtureFile (Join-Path $dir 'app.log') $appLf)
    [void](New-FixtureFile (Join-Path $dir 'crlf.log') ($appLf -replace "`n", "`r`n") -KeepEol)
    [void](New-FixtureFile (Join-Path $dir 'worker.log') $worker)
    [void](New-FixtureFile (Join-Path $dir 'recent.log') $recent)
    $structured = New-FixtureDirectory (Join-FixturePath $script:Root 'logx-jsonl')
    [void](New-FixtureFile (Join-Path $structured 'app.jsonl') '{"time":"2026-11-20T00:00:00Z","level":"WARN","msg":"重试"}')
    [void](New-FixtureFile (Join-Path $structured 'custom.jsonl') '{"body":"完成"}')
    Add-Summary 'logx' 'app.log / crlf.log / worker.log / recent.log（相对生成时刻）' '已生成'
}

# ---------------------------------------------------------------- text/
function New-TextFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'text')
    $sample = "第一行 line one`n第二行 line two`n"
    [void](New-FixtureFile (Join-Path $dir 'utf8.txt') $sample)
    [void](New-FixtureBytes (Join-Path $dir 'utf8-bom.txt') ([byte[]](0xEF, 0xBB, 0xBF) + $Utf8NoBom.GetBytes($sample)))
    $le = [System.Text.Encoding]::Unicode
    [void](New-FixtureBytes (Join-Path $dir 'utf16le-bom.txt') ($le.GetPreamble() + $le.GetBytes($sample)))
    $be = [System.Text.Encoding]::BigEndianUnicode
    [void](New-FixtureBytes (Join-Path $dir 'utf16be-bom.txt') ($be.GetPreamble() + $be.GetBytes($sample)))
    # "中文\n" 的 GB18030 字节；不依赖运行时代码页提供程序
    [void](New-FixtureBytes (Join-Path $dir 'gb18030.txt') ([byte[]](0xD6, 0xD0, 0xCE, 0xC4, 0x0A)))
    # "café\n" 的 Latin-1 字节
    [void](New-FixtureBytes (Join-Path $dir 'latin1.txt') ([byte[]](0x63, 0x61, 0x66, 0xE9, 0x0A)))
    [void](New-FixtureBytes (Join-Path $dir 'invalid-utf8.txt') ([byte[]](0x6F, 0x6B, 0x20, 0xC3, 0x28, 0x20, 0x65, 0x6E, 0x64, 0x0A)))
    [void](New-FixtureFile (Join-Path $dir 'lf.txt') "a`nb`nc`n")
    [void](New-FixtureFile (Join-Path $dir 'crlf.txt') "a`r`nb`r`nc`r`n" -KeepEol)
    [void](New-FixtureFile (Join-Path $dir 'cr-only.txt') "a`rb`rc`r" -KeepEol)
    [void](New-FixtureFile (Join-Path $dir 'mixed-eol.txt') "a`r`nb`nc`rd`n" -KeepEol)
    [void](New-FixtureFile (Join-Path $dir 'no-final-newline.txt') 'last line without newline')
    [void](New-FixtureFile (Join-Path $dir 'empty.txt') '')
    [void](New-FixtureFile (Join-Path $dir 'whitespace.txt') "`tindented`n    spaces`ntrailing   `n")
    [void](New-FixtureFile (Join-Path $dir 'long-line.txt') (('x' * 100000) + "`n"))
    [void](New-FixtureFile (Join-Path $dir 'many-lines.txt') (((1..10000 | ForEach-Object { "line $_" }) -join "`n") + "`n"))
    [void](New-FixtureBytes (Join-Path $dir 'has-nul.bin') ([byte[]](0x61, 0x62, 0x63, 0x00, 0x64, 0x65, 0x66, 0x0A)))
    [void](New-FixtureFile (Join-Path $dir 'diff-left.txt') "alpha`nbeta`ngamma`ndelta`n")
    [void](New-FixtureFile (Join-Path $dir 'diff-right.txt') "alpha`nBETA`ngamma`nepsilon`ndelta`n")
    Add-Summary 'text' 'UTF-8/BOM/UTF-16LE/BE/GB18030/Latin-1/非法 UTF-8、LF/CRLF/CR/混合、空/无尾换行/超长行/万行、NUL、diff 对' '已生成'
}

# ---------------------------------------------------------------- binary/
function New-BinaryFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'binary')

    # 最小 PNG：签名 + IHDR(1x1) + IDAT(4) + IEND，CRC 填 0
    [void](New-FixtureBytes (Join-Path $dir 'minimal.png') ([byte[]](
                0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
                0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
                0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
                0x08, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x04, 0x49, 0x44, 0x41, 0x54,
                0x01, 0x02, 0x03, 0x04, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44,
                0x00, 0x00, 0x00, 0x00)))

    # ZIP：两个条目，固定时间戳
    Add-Type -AssemblyName System.IO.Compression
    $zipPath = Join-Path $dir 'two-entries.zip'
    $stream = [System.IO.File]::Create($zipPath)
    try {
        $zip = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create)
        foreach ($entrySpec in @(@('hello.txt', "hello`n"), @('docs/readme.md', "# zip 内文档`n"))) {
            $entry = $zip.CreateEntry($entrySpec[0])
            $entry.LastWriteTime = [DateTimeOffset]::new(2024, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $writer = [System.IO.StreamWriter]::new($entry.Open(), $Utf8NoBom)
            $writer.Write($entrySpec[1])
            $writer.Dispose()
        }
        $zip.Dispose()
    }
    finally {
        $stream.Dispose()
    }

    $buffer = [System.IO.MemoryStream]::new()
    $gzip = [System.IO.Compression.GZipStream]::new($buffer, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    $payload = $Utf8NoBom.GetBytes("hello gzip`n")
    $gzip.Write($payload, 0, $payload.Length)
    $gzip.Dispose()
    [void](New-FixtureBytes (Join-Path $dir 'hello.txt.gz') $buffer.ToArray())
    $buffer.Dispose()

    # ELF64 LE 头：ET_EXEC + x86-64，无段无节（共 64 字节）
    $elf = [byte[]]::new(64)
    $ident = [byte[]](0x7F, 0x45, 0x4C, 0x46, 0x02, 0x01, 0x01)
    [System.Array]::Copy($ident, $elf, $ident.Length)
    $elf[16] = 0x02; $elf[18] = 0x3E; $elf[20] = 0x01
    $elf[52] = 0x40; $elf[54] = 0x38; $elf[58] = 0x40
    [void](New-FixtureBytes (Join-Path $dir 'elf64-header.bin') $elf)

    # thin Mach-O 64 LE：arm64 + MH_EXECUTE
    [void](New-FixtureBytes (Join-Path $dir 'macho-arm64.bin') ([byte[]](0xCF, 0xFA, 0xED, 0xFE, 0x0C, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00)))
    [void](New-FixtureBytes (Join-Path $dir 'empty-module.wasm') ([byte[]](0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00)))
    # 段依次为：type(1) 零长度、custom(0) 名为 a、import(2) 4 字节
    [void](New-FixtureBytes (Join-Path $dir 'sections.wasm') ([byte[]](
                0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
                0x01, 0x00,
                0x00, 0x03, 0x01, 0x61, 0x00,
                0x02, 0x04, 0x01, 0x60, 0x00, 0x00)))
    # VP8X WebP：画布 10x20
    [void](New-FixtureBytes (Join-Path $dir 'vp8x-10x20.webp') ([byte[]](
                0x52, 0x49, 0x46, 0x46, 0x16, 0x00, 0x00, 0x00,
                0x57, 0x45, 0x42, 0x50,
                0x56, 0x50, 0x38, 0x58, 0x0A, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x09, 0x00, 0x00, 0x13, 0x00, 0x00)))
    # BITMAPINFOHEADER：10x-20（自上而下）、24 bpp
    $bmp = [byte[]](
        0x42, 0x4D, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x28, 0x00, 0x00, 0x00,
        0x0A, 0x00, 0x00, 0x00,
        0xEC, 0xFF, 0xFF, 0xFF,
        0x01, 0x00, 0x18, 0x00)
    [void](New-FixtureBytes (Join-Path $dir 'bmp-10x20-24bpp.bmp') $bmp)
    [void](New-FixtureBytes (Join-Path $dir 'bmp-truncated.bin') $bmp[0..24])
    [void](New-FixtureBytes (Join-Path $dir 'bigtiff-le.tif') ([byte[]](0x49, 0x49, 0x2B, 0x00)))
    [void](New-FixtureFile (Join-Path $dir 'header-only.pdf') "%PDF-1.7`n%%EOF`n")

    # 固定种子 LCG 伪随机 4 KiB：内容稳定、不可压缩，适合哈希与分块用例
    $random = [byte[]]::new(4096)
    $state = [uint64]12345
    for ($i = 0; $i -lt $random.Length; $i++) {
        $state = ($state * [uint64]1103515245 + [uint64]12345) -band [uint64]4294967295
        $random[$i] = [byte](($state -shr 16) -band 0xFF)
    }
    [void](New-FixtureBytes (Join-Path $dir 'pseudo-random-4k.bin') $random)
    Add-Summary 'binary' 'png / zip / gz / elf64 / macho / wasm×2 / webp / bmp×2 / bigtiff / pdf / 伪随机 4KiB' '已生成'
}

# ---------------------------------------------------------------- empty/
function New-EmptyFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'empty')
    [void](New-FixtureFile (Join-Path $dir 'empty-file.txt') '')
    [void](New-FixtureDirectory (Join-Path $dir 'empty-dir'))
    [void](New-FixtureDirectory (Join-FixturePath $dir 'nested-empty/a/b'))
    [void](New-FixtureFile (Join-FixturePath $dir 'only-empty-file/zero.txt') '')
    [void](New-FixtureFile (Join-Path $dir 'whitespace-only.txt') "  `n`t`n")
    [void](New-FixtureFile (Join-FixturePath $dir 'not-empty/data.txt') "data`n")
    Add-Summary 'empty' 'empty-file / empty-dir / nested-empty/a/b / only-empty-file / whitespace-only / not-empty' '已生成'
}

# ---------------------------------------------------------------- sizes/
function New-SizesFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'sizes')
    $specs = [ordered]@{
        'zero.bin'                = 0
        'one.bin'                 = 1
        'kib-minus-one.bin'       = 1023
        'kib.bin'                 = 1024
        'mib.bin'                 = 1048576
        'nested/a/b/four-kib.bin' = 4096
    }
    $total = 0
    foreach ($name in $specs.Keys) {
        [void](New-FixtureBytes (Join-FixturePath $dir $name) (New-PatternBytes $specs[$name]))
        $total += $specs[$name]
    }
    try {
        [void](New-Item -ItemType HardLink -Path (Join-Path $dir 'hardlink-to-kib.bin') -Target (Join-Path $dir 'kib.bin'))
        $script:Capabilities['hardlink'] = $true
        Add-ScenarioNote "普通文件逻辑字节合计 $total；hardlink-to-kib.bin 与 kib.bin 同一 inode，重复计数时为 $($total + 1024)"
        Add-Summary 'sizes' "6 个已知大小文件（合计 $total 字节）+ hardlink-to-kib.bin" '已生成'
    }
    catch {
        $script:Capabilities['hardlink'] = $false
        Add-ScenarioNote "创建硬链接失败，已跳过：$($_.Exception.Message)" -Degraded
        Add-Summary 'sizes' "6 个已知大小文件（合计 $total 字节）" '部分：无硬链接'
    }
}

# ---------------------------------------------------------------- times/
function New-TimesFixture {
    $dir = New-FixtureDirectory (Join-FixturePath $script:Root 'times')
    $now = [DateTime]::UtcNow
    $specs = [ordered]@{
        'fixed-2020-01-01.txt'      = [DateTime]::new(2020, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
        'fixed-2024-06-15.txt'      = [DateTime]::new(2024, 6, 15, 12, 0, 0, [DateTimeKind]::Utc)
        'nested/fixed-2021-03-01.txt' = [DateTime]::new(2021, 3, 1, 8, 30, 0, [DateTimeKind]::Utc)
        'relative-2h-ago.txt'       = $now.AddHours(-2)
        'relative-5m-ago.txt'       = $now.AddMinutes(-5)
        'relative-future-1d.txt'    = $now.AddDays(1)
    }
    foreach ($name in $specs.Keys) {
        $path = New-FixtureFile (Join-FixturePath $dir $name) "mtime 夹具：$name`n"
        [System.IO.File]::SetLastWriteTimeUtc($path, $specs[$name])
    }
    # 目录 mtime 在写入子项后才固定，避免被后续创建刷新
    [System.IO.Directory]::SetLastWriteTimeUtc((Join-Path $dir 'nested'), [DateTime]::new(2021, 3, 1, 8, 30, 0, [DateTimeKind]::Utc))
    Add-ScenarioNote 'relative-* 的 mtime 相对生成时刻，判定时间窗的用例应先重新生成'
    Add-Summary 'times' '固定 2020/2021/2024 + 相对 2h/5m 前 + 未来 1 天' '已生成'
}

# ---------------------------------------------------------------- git/
<#
    在隔离配置下建小仓库：GIT_CONFIG_GLOBAL 指向空临时文件、GIT_CONFIG_NOSYSTEM=1、空模板目录，
    不读用户/系统配置与钩子；清掉 GIT_DIR 等变量，防止命令落到别的仓库。环境变量在 finally 中还原。
#>
function Invoke-FixtureGit {
    param(
        [Parameter(Mandatory)][string] $Repo,
        [Parameter(Mandatory)][string[]] $GitArgs
    )
    $output = & git -C $Repo @GitArgs 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "git $($GitArgs -join ' ') 失败：$($output -join ' ')"
    }
}

# PowerShell 会把传给 .NET 字符串参数的 $null 变成 ""，空值必须用 Remove-Item 真正删除
function Set-ProcessEnv {
    param(
        [Parameter(Mandatory)][string] $Name,
        [AllowNull()][string] $Value
    )
    if ([string]::IsNullOrEmpty($Value)) { Remove-Item -LiteralPath "Env:$Name" -ErrorAction SilentlyContinue }
    else { Set-Item -LiteralPath "Env:$Name" -Value $Value }
}

function New-GitFixture {
    if (-not (Get-Command git -CommandType Application -ErrorAction SilentlyContinue)) {
        $script:Capabilities['git'] = $false
        $script:Outcome.Status = 'skipped'
        Add-ScenarioNote '未找到 git，跳过 git 场景'
        Add-Summary 'git' 'repo/' '已跳过：无 git'
        return
    }
    $script:Capabilities['git'] = $true
    $repo = New-FixtureDirectory (Join-FixturePath $script:Root 'git/repo')

    $names = 'GIT_CONFIG_GLOBAL', 'GIT_CONFIG_NOSYSTEM', 'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE',
    'GIT_AUTHOR_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_AUTHOR_DATE', 'GIT_COMMITTER_NAME', 'GIT_COMMITTER_EMAIL', 'GIT_COMMITTER_DATE'
    $saved = @{}
    foreach ($name in $names) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    $emptyConfig = [System.IO.Path]::GetTempFileName()
    $emptyTemplate = New-FixtureDirectory (Join-Path ([System.IO.Path]::GetTempPath()) ('xutils-git-template-' + [guid]::NewGuid().ToString('N')))
    try {
        foreach ($name in 'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE') {
            Set-ProcessEnv $name $null
        }
        $env:GIT_CONFIG_GLOBAL = $emptyConfig
        $env:GIT_CONFIG_NOSYSTEM = '1'
        $env:GIT_AUTHOR_NAME = 'xutils fixtures'
        $env:GIT_AUTHOR_EMAIL = 'fixtures@example.invalid'
        $env:GIT_COMMITTER_NAME = 'xutils fixtures'
        $env:GIT_COMMITTER_EMAIL = 'fixtures@example.invalid'

        Invoke-FixtureGit $repo @('init', '-q', '-b', 'main', "--template=$emptyTemplate")
        $commits = @(
            @{ Date = '2024-01-01T10:00:00+00:00'; Message = 'chore: 初始化夹具仓库'; Files = [ordered]@{
                    'README.md'   = "# fixture repo`n"
                    'src/app.txt' = "v1`n"
                    '.gitignore'  = "*.log`n"
                }
            },
            @{ Date = '2024-02-01T10:00:00+00:00'; Message = 'feat: 增加指南并升级 app'; Files = [ordered]@{
                    'src/app.txt'   = "v2`n"
                    'docs/guide.md' = "# 指南`n`n第一版。`n"
                }
            },
            @{ Date = '2024-03-01T10:00:00+00:00'; Message = 'docs: 更新 README'; Files = [ordered]@{
                    'README.md' = "# fixture repo`n`n用于 gitrecent / gitwhy 的夹具仓库。`n"
                }
            }
        )
        foreach ($commit in $commits) {
            foreach ($rel in $commit.Files.Keys) {
                [void](New-FixtureFile (Join-FixturePath $repo $rel) $commit.Files[$rel])
            }
            $env:GIT_AUTHOR_DATE = $commit.Date
            $env:GIT_COMMITTER_DATE = $commit.Date
            Invoke-FixtureGit $repo @('add', '-A')
            Invoke-FixtureGit $repo @('commit', '-q', '-m', $commit.Message)
        }
        [void](New-FixtureFile (Join-FixturePath $repo 'src/app.txt') "v3 uncommitted`n")
        [void](New-FixtureFile (Join-Path $repo 'untracked.txt') "未跟踪文件`n")
        [void](New-FixtureFile (Join-Path $repo 'debug.log') "被 .gitignore 忽略`n")
    }
    finally {
        foreach ($name in $names) {
            Set-ProcessEnv $name $saved[$name]
        }
        Remove-Item -LiteralPath $emptyConfig -Force -ErrorAction SilentlyContinue
        [System.IO.Directory]::Delete($emptyTemplate, $false)
    }
    Add-ScenarioNote '3 个固定日期提交（main）；src/app.txt 有未提交改动，untracked.txt 未跟踪，debug.log 被忽略'
    Add-Summary 'git' 'repo/：3 个提交 + 未提交改动 + 未跟踪 + 被忽略文件' '已生成'
}

# ---------------------------------------------------------------- 场景注册表

$Registry = [ordered]@{
    tree   = @{ Paths = @('tree'); Tools = @('pathx', 'sizex', 'linex', 'diffline', 'newerx', 'hashx', 'headx', 'encx', 'watchfile'); Purpose = '深层嵌套目录树'; Builder = { New-TreeFixture } }
    names  = @{ Paths = @('names'); Tools = @('pathx', 'sizex', 'hashx'); Purpose = '特殊文件名'; Builder = { New-NamesFixture } }
    links  = @{ Paths = @('links'); Tools = @('pathx', 'sizex', 'emptyx', 'hashx'); Purpose = 'junction 与 symlink'; Builder = { New-LinksFixture } }
    bin    = @{ Paths = @('bin', 'env-snapshot.json'); Tools = @('whichx'); Purpose = 'PATH 影子重名 stub 与 --env 快照'; Builder = { New-BinFixture } }
    json   = @{ Paths = @('json'); Tools = @('jsoncheck'); Purpose = '合法/非法 JSON'; Builder = { New-JsonFixture } }
    kv     = @{ Paths = @('kv'); Tools = @('kvx'); Purpose = '.env / INI / TOML 子集'; Builder = { New-KvFixture } }
    envx   = @{ Paths = @('envx'); Tools = @('envx'); Purpose = 'envx --file 样例'; Builder = { New-EnvxFixture } }
    logx   = @{ Paths = @('logx','logx-jsonl'); Tools = @('logx'); Purpose = '文本日志与相对时间窗'; Builder = { New-LogxFixture } }
    text   = @{ Paths = @('text'); Tools = @('encx', 'linex', 'diffline', 'headx', 'hashx'); Purpose = '编码、换行与 diff 对'; Builder = { New-TextFixture } }
    binary = @{ Paths = @('binary'); Tools = @('headx', 'hashx'); Purpose = '文件头与二进制样本'; Builder = { New-BinaryFixture } }
    empty  = @{ Paths = @('empty'); Tools = @('emptyx', 'sizex'); Purpose = '空文件与空目录'; Builder = { New-EmptyFixture } }
    sizes  = @{ Paths = @('sizes'); Tools = @('sizex', 'hashx'); Purpose = '已知字节数与硬链接'; Builder = { New-SizesFixture } }
    times  = @{ Paths = @('times'); Tools = @('newerx', 'recentx'); Purpose = '固定与相对 mtime'; Builder = { New-TimesFixture } }
    git    = @{ Paths = @('git'); Tools = @('gitrecent', 'gitwhy'); Purpose = '隔离配置的小型 git 仓库'; Builder = { New-GitFixture } }
}

if ($List) {
    $Registry.Keys | ForEach-Object {
        [pscustomobject]@{
            场景 = $_
            路径 = ($Registry[$_].Paths -join ', ')
            工具 = ($Registry[$_].Tools -join ', ')
            用途 = $Registry[$_].Purpose
        }
    } | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
    return
}

# ---------------------------------------------------------------- 主流程

$script:Root = Get-NormalizedPath $(if ($OutputRoot) { $OutputRoot } else { $DefaultRoot })
$isDefaultRoot = Test-SamePath $script:Root (Get-NormalizedPath $DefaultRoot)
Assert-SafeOutputRoot -Root $script:Root -IsDefault $isDefaultRoot

if ($Clean) {
    Remove-FixtureEntry $script:Root
    Write-Host "已删除夹具根目录：$($script:Root)" -ForegroundColor Green
    return
}

$fullRebuild = $Scenario -contains 'all'
$selected = if ($fullRebuild) { @($Registry.Keys) } else { @($Registry.Keys | Where-Object { $Scenario -contains $_ }) }
$manifestPath = Join-Path $script:Root $ManifestName
$records = [ordered]@{}

if ($fullRebuild) {
    Write-Host "清空并重建夹具目录：$($script:Root)" -ForegroundColor Cyan
    if ($null -ne (Get-EntryAttributes $script:Root)) {
        foreach ($child in [System.IO.Directory]::GetFileSystemEntries($script:Root)) {
            Remove-FixtureEntry $child
        }
    }
}
else {
    Write-Host "重建场景 $($selected -join ', ')：$($script:Root)" -ForegroundColor Cyan
    if ([System.IO.File]::Exists($manifestPath)) {
        $previous = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
        foreach ($record in @($previous['scenarios'])) {
            $records[$record['name']] = $record
        }
        foreach ($key in $previous['capabilities'].Keys) {
            $script:Capabilities[$key] = $previous['capabilities'][$key]
        }
    }
}

[void](New-FixtureDirectory $script:Root)
[void](New-FixtureFile (Join-Path $script:Root $MarkerName) "此目录由 samples/generate.ps1 生成，可随时删除重建。`n")

foreach ($name in $selected) {
    $spec = $Registry[$name]
    foreach ($rel in $spec.Paths) {
        Remove-FixtureEntry (Join-FixturePath $script:Root $rel)
    }
    $script:Outcome = @{ Status = 'generated'; Notes = [System.Collections.Generic.List[string]]::new() }
    & $spec.Builder
    $entries = 0
    foreach ($rel in $spec.Paths) {
        $entries += Measure-FixtureEntry (Join-FixturePath $script:Root $rel)
    }
    $records[$name] = [ordered]@{
        name         = $name
        paths        = @($spec.Paths)
        tools        = @($spec.Tools)
        purpose      = $spec.Purpose
        status       = $script:Outcome.Status
        entries      = $entries
        notes        = @($script:Outcome.Notes)
        generated_at = [DateTime]::UtcNow.ToString('o')
    }
}

$platform = if ($IsWindows) { 'windows' } elseif ($IsMacOS) { 'macos' } else { 'linux' }
$manifest = [ordered]@{
    schema       = 1
    generator    = 'samples/generate.ps1'
    generated_at = [DateTime]::UtcNow.ToString('o')
    output_root  = $script:Root
    platform     = [ordered]@{
        os             = $platform
        path_separator = [string][System.IO.Path]::PathSeparator
    }
    capabilities = $script:Capabilities
    scenarios    = @($Registry.Keys | Where-Object { $records.Contains($_) } | ForEach-Object { $records[$_] })
}
[void](New-FixtureFile $manifestPath (($manifest | ConvertTo-Json -Depth 6) + "`n"))

Write-Host ''
Write-Host '生成摘要：' -ForegroundColor Cyan
$script:Summary | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
Write-Host "夹具根目录：$($script:Root)（清单：$ManifestName）" -ForegroundColor Green
Write-Host '下一步：pwsh scripts/smoke.ps1' -ForegroundColor Green
