#Requires -Version 7
<#
.SYNOPSIS
    生成 xutils 手工探索 / smoke 测试共用的样本夹具（幂等）。

.DESCRIPTION
    在 samples/fixtures/ 下重建四类夹具：
      tree/   深层嵌套目录树，供 pathx normalize / relative / split / basename 使用
      names/  特殊文件名（空格、中文、Unicode、多扩展名、大小写对照）
      links/  symlink 与 junction，供 pathx resolve / same --physical 使用
      bin/    whichx 用的假命令 stub（bin1/ bin2/ 同名影子）
      json/   jsoncheck 用的合法/非法 JSON 样例（含 Unicode、CRLF、compact、重复键）
      kv/     kvx 用的简单 key=value 样例（.env / INI [section] / TOML 子集 / 重复键 / 中文值 / CRLF）
      envx/   envx --file 用的 KEY=VALUE 样例（注释、空行、空值；无 export 前缀）
      logx/   logx 用的文本日志样例（RFC3339 级别、续行、中文、多文件交错、相对窗 recent.log）
    并生成 env-snapshot.json 供 whichx --env 使用（路径为生成时的绝对路径）。

    幂等：每次运行先清空 samples/fixtures/ 再重建；生成物已被根 .gitignore 忽略。

.EXAMPLE
    pwsh samples/generate.ps1
#>
[CmdletBinding()]
param()

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

# ---- 路径基准（脚本位置推导，不依赖当前工作目录） ----
$SamplesRoot = $PSScriptRoot
$Fixtures = Join-Path $SamplesRoot 'fixtures'

# 生成摘要行（结尾统一打印）
$script:Summary = [System.Collections.Generic.List[pscustomobject]]::new()

function Add-Summary {
    param(
        [Parameter(Mandatory)][string] $Category,
        [Parameter(Mandatory)][string] $Detail,
        [Parameter(Mandatory)][string] $Status
    )
    $script:Summary.Add([pscustomobject]@{
        类别   = $Category
        内容   = $Detail
        状态   = $Status
    })
}

function New-FixtureDirectory {
    param([Parameter(Mandatory)][string] $Path)
    [void](New-Item -ItemType Directory -Path $Path -Force)
    return $Path
}

function New-FixtureFile {
    param(
        [Parameter(Mandatory)][string] $Path,
        [string] $Content = ''
    )
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent)) {
        [void](New-Item -ItemType Directory -Path $parent -Force)
    }
    # 固定 UTF-8 无 BOM：夹具内容本身也可能被工具读取，避免 BOM 干扰
    [System.IO.File]::WriteAllText($Path, $Content, [System.Text.UTF8Encoding]::new($false))
    return $Path
}

<#
    清空夹具目录。
    重参照点（junction / symlink）必须先单独删除：Remove-Item -Recurse 对某些
    重参照点会跟随进入目标目录，先用 .NET Directory.Delete 只摘链接本身最稳。
#>
function Clear-FixtureTree {
    if (-not (Test-Path -LiteralPath $Fixtures)) {
        return
    }
    Get-ChildItem -LiteralPath $Fixtures -Recurse -Force -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Attributes -band [System.IO.FileAttributes]::ReparsePoint } |
        Sort-Object { $_.FullName.Length } -Descending |
        ForEach-Object { [System.IO.Directory]::Delete($_.FullName, $false) }
    Remove-Item -LiteralPath $Fixtures -Recurse -Force
}

# ---------------------------------------------------------------- tree/
<#
    深层嵌套目录树（≥5 层）：模拟真实 C++ 项目布局。
    用途：normalize 折叠 .. / relative 跨子树 / split 多扩展名 / basename --strip。
#>
function New-TreeFixture {
    $tree = New-FixtureDirectory (Join-Path $Fixtures 'tree')

    # src/core/engine/parser/lexer —— 自 tree/ 起 5 层
    $lexer = Join-Path $tree 'src\core\engine\parser\lexer'
    [void](New-FixtureFile (Join-Path $lexer 'token.cpp') "// 词法记号实现（夹具占位）`n")
    [void](New-FixtureFile (Join-Path $lexer 'token.hpp') "// 词法记号声明（夹具占位）`n")
    [void](New-FixtureFile (Join-Path $tree 'src\core\engine\parser\parser.cpp') "// 语法分析实现（夹具占位）`n")
    [void](New-FixtureFile (Join-Path $tree 'src\core\engine\engine.cpp') "// 引擎实现（夹具占位）`n")
    [void](New-FixtureFile (Join-Path $tree 'src\main.cpp') "int main() { return 0; }`n")

    # docs/api/v1/reference —— 供跨子树 relative 使用
    [void](New-FixtureFile (Join-Path $tree 'docs\api\v1\reference\index.md') "# API 参考（夹具占位）`n")
    [void](New-FixtureFile (Join-Path $tree 'docs\README.md') "# 文档根（夹具占位）`n")

    # build/ —— 含多扩展名归档，供 split / basename 使用
    [void](New-FixtureFile (Join-Path $tree 'build\Debug\obj\x64\artifacts\app.tar.gz') "夹具占位归档`n")
    [void](New-FixtureFile (Join-Path $tree 'build\release-notes.md') "# 发布说明（夹具占位）`n")

    $depth = (Get-ChildItem -LiteralPath $tree -Recurse -Directory).Count
    $files = (Get-ChildItem -LiteralPath $tree -Recurse -File).Count
    Add-Summary 'tree' "$depth 个子目录 / $files 个文件（最深 src\core\engine\parser\lexer）" '已生成'
}

# ---------------------------------------------------------------- names/
<#
    特殊文件名：验证工具在空格、非 ASCII、多扩展名、大小写场景下的行为。
    注意 NTFS 大小写不敏感，无法同时放 Main.TXT 与 main.txt——只放 Main.TXT，
    用小写 main.txt 去查询即可检验 resolve 的真实大小写还原与 same --ci。
#>
function New-NamesFixture {
    $names = New-FixtureDirectory (Join-Path $Fixtures 'names')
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
    # 目录名也带空格与中文，供 quote / relative 使用
    [void](New-FixtureFile (Join-Path $names 'dir with space\子目录\file.txt') "夹具占位`n")

    Add-Summary 'names' "$($items.Count) 个特殊命名文件 + 'dir with space\子目录'" '已生成'
}

# ---------------------------------------------------------------- links/
<#
    junction 与 symlink：
      junction 用 New-Item -ItemType Junction，普通用户即可创建（仅目录）；
      symlink 需要管理员或开发者模式，失败时警告并跳过，不中断整个生成流程。
    smoke 脚本按文件是否存在决定跳过对应用例。
#>
function New-LinksFixture {
    $links = New-FixtureDirectory (Join-Path $Fixtures 'links')
    $target = New-FixtureDirectory (Join-Path $links 'real-target')
    $payload = New-FixtureFile (Join-Path $target 'payload.txt') "链接目标文件（夹具占位）`n"
    [void](New-FixtureFile (Join-Path $target 'nested\deep.txt') "链接目标深层文件（夹具占位）`n")

    # junction → real-target（无需提权）
    $junction = Join-Path $links 'junction-to-target'
    [void](New-Item -ItemType Junction -Path $junction -Target $target)
    Add-Summary 'links' 'junction-to-target → real-target' '已生成'

    # 目录 symlink → real-target（可能因权限失败）
    $dirLink = Join-Path $links 'symlink-to-target'
    try {
        [void](New-Item -ItemType SymbolicLink -Path $dirLink -Target $target)
        Add-Summary 'links' 'symlink-to-target → real-target' '已生成'
    }
    catch {
        Write-Warning "创建目录 symlink 失败（需管理员或开启开发者模式），已跳过：$($_.Exception.Message)"
        Add-Summary 'links' 'symlink-to-target（目录 symlink）' '已跳过：无权限'
    }

    # 文件 symlink → real-target\payload.txt（可能因权限失败）
    $fileLink = Join-Path $links 'symlink-to-file.txt'
    try {
        [void](New-Item -ItemType SymbolicLink -Path $fileLink -Target $payload)
        Add-Summary 'links' 'symlink-to-file.txt → real-target\payload.txt' '已生成'
    }
    catch {
        Write-Warning "创建文件 symlink 失败（需管理员或开启开发者模式），已跳过：$($_.Exception.Message)"
        Add-Summary 'links' 'symlink-to-file.txt（文件 symlink）' '已跳过：无权限'
    }
}

# ---------------------------------------------------------------- bin/
<#
    whichx 用假命令 stub：bin1/ 与 bin2/ 放同名 hellox 家族，制造 PATH 影子重名。
    .exe 优先复制系统小体积可执行文件（让 --trace / --probe-version 有真实 PE 可读），
    找不到时退化为文本占位（whichx 只探测不执行，不影响命中判定）。
#>
function New-BinFixture {
    $bin = New-FixtureDirectory (Join-Path $Fixtures 'bin')
    # 非 Windows 或 SystemRoot 为空时 Join-Path 会抛错，直接走下方文本占位；Windows 仍复制系统 PE。
    $stubSource = $null
    if ($IsWindows -and -not [string]::IsNullOrWhiteSpace($env:SystemRoot)) {
        $stubSource = @(
            (Join-Path $env:SystemRoot 'System32\hostname.exe'),
            (Join-Path $env:SystemRoot 'System32\whoami.exe'),
            (Join-Path $env:SystemRoot 'System32\where.exe')
        ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }

    $dirs = @()
    foreach ($which in 1, 2) {
        $dir = New-FixtureDirectory (Join-Path $bin "bin$which")
        $dirs += $dir

        $exe = Join-Path $dir 'hellox.exe'
        if ($stubSource) {
            Copy-Item -LiteralPath $stubSource -Destination $exe -Force
        }
        else {
            [void](New-FixtureFile $exe "占位 stub（非真实 PE），bin$which`n")
        }
        [void](New-FixtureFile (Join-Path $dir 'hellox.cmd') "@echo hellox stub bin$which`r`n")
        [void](New-FixtureFile (Join-Path $dir 'hellox.ps1') "Write-Output 'hellox stub bin$which'`n")
        # 无扩展名 stub：Windows 下不在 PATHEXT 中，用于观察 whichx 的候选筛选口径
        [void](New-FixtureFile (Join-Path $dir 'hellox') "hellox stub bin$which（无扩展名）`n")
        # 仅 bin1 独有的命令：验证 --all 只命中一处时的呈现
        if ($which -eq 1) {
            if ($stubSource) {
                Copy-Item -LiteralPath $stubSource -Destination (Join-Path $dir 'onlyx.exe') -Force
            }
            else {
                [void](New-FixtureFile (Join-Path $dir 'onlyx.exe') "占位 stub（非真实 PE）`n")
            }
        }
    }
    $stubNote = if ($stubSource) { "（.exe 复制自 $stubSource）" } else { '（.exe 为文本占位）' }
    Add-Summary 'bin' "bin1/ bin2/ 各 4 个 hellox stub + bin1/onlyx.exe $stubNote" '已生成'
    return $dirs
}

# ---------------------------------------------------------------- env-snapshot.json
<#
    whichx --env 快照：只含 path / pathext 两个字段（见 EnvSnapshot 模型）。
    path 写入 bin1;bin2 的绝对路径，使 resolve hellox --all 能稳定命中影子重名。
#>
function New-EnvSnapshot {
    param([Parameter(Mandatory)][string[]] $BinDirs)

    $snapshotPath = Join-Path $Fixtures 'env-snapshot.json'
    $snapshot = [ordered]@{
        path    = ($BinDirs -join ';')
        pathext = '.COM;.EXE;.BAT;.CMD;.PS1'
    }
    $json = ($snapshot | ConvertTo-Json -Depth 3)
    [System.IO.File]::WriteAllText($snapshotPath, $json + "`n", [System.Text.UTF8Encoding]::new($false))
    Add-Summary 'env-snapshot.json' "path = $($snapshot.path)" '已生成'
}

# ---------------------------------------------------------------- json/
function New-JsonFixture {
    $dir = New-FixtureDirectory (Join-Path $Fixtures 'json')
    [void](New-FixtureFile (Join-Path $dir 'valid-object.json') "{`"name`":`"xutils`",`"ok`":true,`"tags`":[`"a`",`"b`"]}`n")
    [void](New-FixtureFile (Join-Path $dir 'valid-array.json') "[1,2,3]`n")
    [void](New-FixtureFile (Join-Path $dir 'invalid-syntax.json') "{`"port`":8080,}`n")
    [void](New-FixtureFile (Join-Path $dir 'unicode.json') "{`"中文`":`"值`"}`n")
    [void](New-FixtureFile (Join-Path $dir 'crlf.json') "{`r`n  `"a`": 1`r`n}`r`n")
    [void](New-FixtureFile (Join-Path $dir 'compact.json') "{`"name`":`"xutils`",`"ok`":true}`n")
    [void](New-FixtureFile (Join-Path $dir 'duplicate-keys.json') "{`"a`":1,`"a`":2}`n")
    Add-Summary 'json' 'valid-object / valid-array / invalid-syntax / unicode / crlf / compact / duplicate-keys' '已生成'
}

# ---------------------------------------------------------------- kv/
function New-KvFixture {
    $dir = New-FixtureDirectory (Join-Path $Fixtures 'kv')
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
    [void](New-FixtureFile (Join-Path $dir 'app.env') $app)
    [void](New-FixtureFile (Join-Path $dir 'dev.env') $dev)
    [void](New-FixtureFile (Join-Path $dir 'prod.env') $prod)
    [void](New-FixtureFile (Join-Path $dir 'crlf.env') "A=1`r`nB=2`r`n")
    $ini = @"
[database]
host=localhost
port=1433
"@
    [void](New-FixtureFile (Join-Path $dir 'app.ini') $ini)
    $toml = @"
# kvx toml sample
[database]
host = "localhost"
port = 1433
enabled = true
ratio = 1.5
"@
    [void](New-FixtureFile (Join-Path $dir 'app.toml') $toml)
    Add-Summary 'kv' 'app.env / app.ini / app.toml / dev.env / prod.env / crlf.env' '已生成'
}

# ---------------------------------------------------------------- envx/
function New-EnvxFixture {
    $dir = New-FixtureDirectory (Join-Path $Fixtures 'envx')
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
    $dir = New-FixtureDirectory (Join-Path $Fixtures 'logx')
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
    $recent = @"
$tooOld WARN too-old
$inWindow INFO recent-in-window
"@
    [void](New-FixtureFile (Join-Path $dir 'app.log') $app)
    [void](New-FixtureFile (Join-Path $dir 'crlf.log') ($app -replace "`n", "`r`n"))
    [void](New-FixtureFile (Join-Path $dir 'worker.log') $worker)
    [void](New-FixtureFile (Join-Path $dir 'recent.log') $recent)
    Add-Summary 'logx' 'app.log / crlf.log / worker.log / recent.log' '已生成'
}

# ---------------------------------------------------------------- 主流程

Write-Host "清空并重建夹具目录：$Fixtures" -ForegroundColor Cyan
Clear-FixtureTree
[void](New-FixtureDirectory $Fixtures)

New-TreeFixture
New-NamesFixture
New-LinksFixture
$binDirs = New-BinFixture
New-EnvSnapshot -BinDirs $binDirs
New-JsonFixture
New-KvFixture
New-EnvxFixture
New-LogxFixture

Write-Host ''
Write-Host '生成摘要：' -ForegroundColor Cyan
$script:Summary | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
Write-Host "夹具根目录：$Fixtures" -ForegroundColor Green
Write-Host '下一步：pwsh scripts/smoke.ps1' -ForegroundColor Green
