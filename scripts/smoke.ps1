#Requires -Version 7
<#
.SYNOPSIS
    xutils CLI 工具的端到端 smoke 测试（第三层测试：黑盒进程级抽查）。

.DESCRIPTION
    自动定位 pathx / whichx / timex / jsoncheck / gitrecent / linex / diffline / newerx / envx / kvx / gitwhy / runx 可执行文件（优先 bin\Debug\net10.0，其次 bin\Release\net10.0），
    sizex / retryx / waitx / portcheck / dnsx / emptyx / exitx / recentx / urlx / logx / driftx（Go 线）优先用 xutils-go/dist 已有产物，缺失时用 go build 现场编译到该 gitignored 目录；
    go 不可用且无产物时 Go 线用例整体 SKIP（pathx / whichx / timex / jsoncheck / gitrecent / linex / diffline / newerx / envx / kvx / gitwhy / runx 照常执行，产品独立）；
    hashx / headx / encx / proctree / watchfile / pidofx / ownx（C++ 线）优先用 xutils-cpp/build/apps/<name> 已有产物，缺失且 -Build 时 cmake --preset default；
    cmake/ninja/vcpkg 不可用且无产物时 C++ 线用例 SKIP（不拖垮 C#/Go）；
    在 samples/fixtures 夹具上跑一组典型用例，逐条对比实际退出码与期望退出码，
    必要时附加 stdout 内容校验（如 --json 可被 ConvertFrom-Json 解析且 ok=true）。
    结果以对齐表格输出，末尾汇总 通过 / 失败 / 跳过 计数；有失败时脚本退出码为 1。

.PARAMETER Tool
    只跑指定工具的用例：pathx / whichx / timex / jsoncheck / gitrecent / linex / diffline / newerx / envx / kvx / gitwhy / runx / sizex / retryx / waitx / portcheck / dnsx / emptyx / exitx / recentx / urlx / logx / driftx / hashx / headx / encx / proctree / watchfile / pidofx / ownx / all（默认 all）。

.PARAMETER Build
    先执行构建再定位可执行文件：.NET 线 dotnet build（Debug，含 linex / diffline / newerx / envx / kvx / gitwhy / runx），Go 线 go build（sizex / retryx / waitx / portcheck / dnsx / emptyx / exitx / recentx / urlx / logx / driftx），
    C++ 线 cmake --preset default（hashx / headx / encx / proctree / watchfile / pidofx / ownx）。

.PARAMETER Generate
    夹具缺失时（或强制）先运行 samples/generate.ps1 重建夹具。

.PARAMETER FixturesRoot
    夹具根目录，默认 samples/fixtures；并行会话可各自指向仓库外的独立目录（配合 -Generate 生成）。

.PARAMETER Json
    把完整结果表另存为 scripts/smoke-report.json（该文件不提交）。

.EXAMPLE
    pwsh scripts/smoke.ps1

.EXAMPLE
    pwsh scripts/smoke.ps1 -Build -Generate -Tool pathx -Json

.EXAMPLE
    pwsh scripts/smoke.ps1 -Generate -FixturesRoot $env:TEMP/xutils-fixtures-run1
#>
[CmdletBinding()]
param(
    [ValidateSet('pathx', 'whichx', 'timex', 'jsoncheck', 'gitrecent', 'linex', 'diffline', 'newerx', 'envx', 'kvx', 'gitwhy', 'runx', 'sizex', 'retryx', 'waitx', 'portcheck', 'dnsx', 'emptyx', 'exitx', 'recentx', 'urlx', 'logx', 'driftx', 'hashx', 'headx', 'encx', 'proctree', 'watchfile', 'pidofx', 'ownx', 'all')]
    [string] $Tool = 'all',
    [switch] $Build,
    [switch] $Generate,
    [string] $FixturesRoot,
    [switch] $Json,
    # CI 显式指定本次 Release/AOT 实物，禁止自动回退到旧 Debug 或重新构建。
    [string] $BinariesRoot
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

# ---- 路径基准（脚本位置推导，不依赖当前工作目录） ----
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DotnetRoot = Join-Path $RepoRoot 'xutils-dotnet'
$GoRoot = Join-Path $RepoRoot 'xutils-go'
$Solution = Join-Path $DotnetRoot 'XUtils.slnx'
$SamplesRoot = Join-Path $RepoRoot 'samples'
$Fixtures = if ($FixturesRoot) { [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($FixturesRoot)) } else { Join-Path $SamplesRoot 'fixtures' }
$GeneratorScript = Join-Path $SamplesRoot 'generate.ps1'
$ReportPath = Join-Path $PSScriptRoot 'smoke-report.json'
if ($BinariesRoot) {
    if ($Build) { throw '-BinariesRoot 不能与 -Build 同时使用' }
    $BinariesRoot = [System.IO.Path]::GetFullPath($BinariesRoot)
}

function Resolve-ExplicitBinary {
    param([string] $Name)
    $file = if ($IsWindows) { "$Name.exe" } else { $Name }
    $path = Join-Path $BinariesRoot $file
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "本次显式产物缺失：$path" }
    return $path
}

# 颜色：尊重 NO_COLOR 与非 TTY（与 conventions §3.3 的工具侧顺序保持一致）
$script:UseColor = [string]::IsNullOrEmpty($env:NO_COLOR) -and -not [Console]::IsOutputRedirected
$script:Results = [System.Collections.Generic.List[pscustomobject]]::new()
$script:StdErrFile = [System.IO.Path]::GetTempFileName()

function Write-Section {
    param([Parameter(Mandatory)][string] $Text)
    if ($script:UseColor) { Write-Host "`n== $Text ==" -ForegroundColor Cyan } else { Write-Host "`n== $Text ==" }
}

function Write-Note {
    param([Parameter(Mandatory)][string] $Text)
    if ($script:UseColor) { Write-Host $Text -ForegroundColor DarkGray } else { Write-Host $Text }
}

<# 折叠空白并截断到指定宽度，保证表格对齐 #>
function Format-Cell {
    param([string] $Text, [int] $Width)
    if ([string]::IsNullOrWhiteSpace($Text)) { return '' }
    $flat = ($Text -replace '\s+', ' ').Trim()
    if ($flat.Length -le $Width) { return $flat }
    return $flat.Substring(0, [Math]::Max(1, $Width - 3)) + '...'
}

<#
    终端显示宽度：CJK / 全角 / emoji 按 2 列计（.NET 的 String.Length 按 char 计，
    直接 PadRight 会让含中文的列错位）。代理对按一个码点处理。
#>
function Get-DisplayWidth {
    param([string] $Text)
    if (-not $Text) { return 0 }
    $width = 0
    for ($i = 0; $i -lt $Text.Length; $i++) {
        $code = if ([char]::IsHighSurrogate($Text[$i]) -and $i + 1 -lt $Text.Length) {
            $cp = [char]::ConvertToUtf32($Text[$i], $Text[$i + 1]); $i++; $cp
        }
        else { [int]$Text[$i] }
        $wide = ($code -ge 0x1100 -and $code -le 0x115F) -or            # 韩文字母
                ($code -ge 0x2E80 -and $code -le 0xA4CF) -or            # CJK 部首 / 假名 / 汉字
                ($code -ge 0xAC00 -and $code -le 0xD7A3) -or            # 韩文音节
                ($code -ge 0xF900 -and $code -le 0xFAFF) -or            # CJK 兼容汉字
                ($code -ge 0xFE30 -and $code -le 0xFE6F) -or            # CJK 兼容形式
                ($code -ge 0xFF00 -and $code -le 0xFF60) -or            # 全角字符
                ($code -ge 0xFFE0 -and $code -le 0xFFE6) -or
                ($code -ge 0x1F300 -and $code -le 0x1FAFF)              # emoji
        $width += $wide ? 2 : 1
    }
    return $width
}

<# 按终端显示宽度右侧补空格 #>
function Set-CellPadding {
    param([string] $Text, [int] $Width)
    $pad = $Width - (Get-DisplayWidth $Text)
    return $Text + (' ' * [Math]::Max(0, $pad))
}

<# 用于展示的命令行：可执行文件缩为工具名，仓库根缩为 .，含空格的参数补引号 #>
function Format-CommandLine {
    param([Parameter(Mandatory)][string] $Exe, [string[]] $CliArgs)
    $parts = @([System.IO.Path]::GetFileNameWithoutExtension($Exe))
    foreach ($a in @($CliArgs)) {
        $shown = $a.Replace($RepoRoot, '.')
        if ($shown.Length -eq 0) { $shown = '""' }
        elseif ($shown -match '\s') { $shown = "`"$shown`"" }
        $parts += $shown
    }
    return ($parts -join ' ')
}

# ---------------------------------------------------------------- 工具定位

<# 依次尝试 Debug / Release 输出目录，返回首个存在的可执行文件 #>
function Resolve-ToolPath {
    param([Parameter(Mandatory)][string] $Project, [Parameter(Mandatory)][string] $Executable)
    if ($Tool -ne 'all' -and $Tool -ne $Executable) { return $null }
    if ($BinariesRoot) { return Resolve-ExplicitBinary $Executable }
    # Windows 产物带 .exe；Linux/macOS 的 Native 与普通构建都没有这个后缀。
    $fileName = $IsWindows ? "$Executable.exe" : $Executable
    foreach ($configuration in 'Debug', 'Release') {
        $candidate = Join-Path $DotnetRoot "src/$Project/bin/$configuration/net10.0/$fileName"
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return $null
}

function Invoke-DotnetBuild {
    Write-Note "构建：dotnet build `"$Solution`" -c Debug"
    & dotnet build $Solution -c Debug --nologo | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dotnet build 失败（退出码 $LASTEXITCODE）"
        exit 1
    }
}

<#
    定位 Go 线产物：先找 xutils-go/dist 下已存在的二进制，
    缺失或 -Build 时用 go build 现场编译到该目录（dist/ 已被 xutils-go/.gitignore 覆盖）。
    go 不可用且无产物时**不硬中止**：黄字提示后返回不存在的 dist 路径，
    该工具用例经 -RequiresPath 整体记 SKIP，其它工具照常执行（产品独立，
    无 Go 环境不得破坏 C# 线发版前自检）；go build 真实失败仍以退出码 1 中止。
#>
function Resolve-GoToolPath {
    param(
        [Parameter(Mandatory)][string] $Name,
        [switch] $ForceBuild
    )
    if ($BinariesRoot) { return Resolve-ExplicitBinary $Name }
    $exeName = $IsWindows ? "$Name.exe" : $Name
    $dist = Join-Path $GoRoot "dist/$exeName"
    if (-not $ForceBuild -and (Test-Path -LiteralPath $dist)) { return $dist }

    if (-not (Get-Command go -ErrorAction SilentlyContinue)) {
        Write-Host "未找到 $exeName 且 go 命令不可用，${Name} 用例将跳过；其它工具照常执行。" -ForegroundColor Yellow
        Write-Host "如需跑 ${Name} 用例：安装 Go，或手动构建 go -C xutils-go build -o dist/$Name ./cmd/$Name" -ForegroundColor Yellow
        return $dist
    }
    Write-Note "构建：go -C `"$GoRoot`" build -o dist/$exeName ./cmd/$Name"
    go -C $GoRoot build -o "dist/$exeName" ./cmd/$Name 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Host "go build $Name 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
        exit 1
    }
    return $dist
}

<#
    解析 VCPKG_ROOT：本机优先 scoop prefix vcpkg（shim 的父目录不是安装根）；
    否则已设置且含 toolchain 的环境变量；再否则 PATH 上 vcpkg.exe 所在目录。
#>
function Resolve-VcpkgRoot {
    function Test-VcpkgRoot {
        param([string] $Path)
        if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
        return Test-Path -LiteralPath (Join-Path $Path 'scripts/buildsystems/vcpkg.cmake')
    }

    $scoop = Get-Command scoop -ErrorAction SilentlyContinue
    if ($scoop) {
        $prefix = & scoop prefix vcpkg 2>$null
        if (Test-VcpkgRoot $prefix) { return $prefix }
    }

    if (Test-VcpkgRoot $env:VCPKG_ROOT) { return $env:VCPKG_ROOT }

    $vcpkgCmd = Get-Command vcpkg -ErrorAction SilentlyContinue
    if ($vcpkgCmd) {
        $dir = Split-Path -Parent $vcpkgCmd.Source
        if (Test-VcpkgRoot $dir) { return $dir }
        $item = Get-Item -LiteralPath $vcpkgCmd.Source -ErrorAction SilentlyContinue
        if ($item -and $item.Target) {
            $targetDir = Split-Path -Parent ([string] $item.Target[0])
            if (Test-VcpkgRoot $targetDir) { return $targetDir }
        }
    }
    return $null
}

<#
    定位 C++ 线产物：Ninja 单配置下为 xutils-cpp/build/apps/<name>/<name>.exe。
    已有产物且未 -Build 时直接用；缺失或 -Build 时在 xutils-cpp 跑 cmake preset。
    cmake / ninja / vcpkg 不可用则黄字提示并返回可能不存在的路径，用例经 -RequiresPath SKIP，
    不拖垮 C# / Go 线。
#>
function Resolve-CppToolPath {
    param(
        [Parameter(Mandatory)][string] $Name,
        [switch] $ForceBuild
    )
    if ($BinariesRoot) { return Resolve-ExplicitBinary $Name }
    $exeName = $IsWindows ? "$Name.exe" : $Name
    $cppRoot = Join-Path $RepoRoot 'xutils-cpp'
    $candidate = Join-Path $cppRoot "build/apps/$Name/$exeName"
    if (-not $ForceBuild -and (Test-Path -LiteralPath $candidate)) { return $candidate }

    if (-not $ForceBuild) {
        Write-Host "未找到 $exeName 且未指定 -Build，${Name} 用例将跳过；其它工具照常执行。" -ForegroundColor Yellow
        Write-Host "如需跑 ${Name} 用例：安装 cmake/ninja/vcpkg 后 pwsh scripts/smoke.ps1 -Build -Tool $Name" -ForegroundColor Yellow
        return $candidate
    }

    $vcpkgRoot = Resolve-VcpkgRoot
    if ($vcpkgRoot) { $env:VCPKG_ROOT = $vcpkgRoot }
    $cmake = Get-Command cmake -ErrorAction SilentlyContinue
    $ninja = Get-Command ninja -ErrorAction SilentlyContinue
    $toolchain = if ($env:VCPKG_ROOT) { Join-Path $env:VCPKG_ROOT 'scripts/buildsystems/vcpkg.cmake' } else { '' }
    $vcpkgOk = $toolchain -and (Test-Path -LiteralPath $toolchain)
    if (-not $cmake -or -not $ninja -or -not $vcpkgOk) {
        Write-Host "未找到 $exeName 且 cmake/ninja/vcpkg 不可用，${Name} 用例将跳过；其它工具照常执行。" -ForegroundColor Yellow
        return $candidate
    }

    Write-Note "构建：cmake --preset default && cmake --build --preset default（$cppRoot）"
    Push-Location $cppRoot
    try {
        cmake --preset default 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "cmake configure $Name 失败，用例跳过；其它工具照常执行。" -ForegroundColor Yellow
            return $candidate
        }
        cmake --build --preset default 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "cmake build $Name 失败，用例跳过；其它工具照常执行。" -ForegroundColor Yellow
            return $candidate
        }
    }
    finally {
        Pop-Location
    }
    return $candidate
}

# ---------------------------------------------------------------- 用例执行

<#
    执行单条用例。
    Expect 为可接受退出码集合（多值表示"实际值仅记录、不判失败"，用 Note 说明原因）。
    Validate 为可选校验脚本块，入参是含 Exit / StdOut / StdErr 的对象，返回 $true 通过。
#>
function Invoke-Case {
    param(
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $Exe,
        # AllowEmptyString：空路径用例需要把 "" 原样传给工具（期望退出码 3）
        # AllowEmptyCollection：无参数工具（如 proctree）的冒烟
        [Parameter(Mandatory)][AllowEmptyString()][AllowEmptyCollection()][string[]] $CliArgs,
        [Parameter(Mandatory)][int[]] $Expect,
        [string[]] $StdIn = @(),
        [scriptblock] $Validate,
        [string] $Note = '',
        [string] $RequiresPath = '',
        # SkipReason：覆盖 -RequiresPath 缺失时的默认 SKIP 文案（如“Go 工具链不可用”比“前置夹具缺失”更贴切）
        [string] $SkipReason = '',
        # 空字符串必须走 ArgumentList。Windows 原生参数传递会丢掉 splat 中的空参数。
        [switch] $UseArgumentList,
        # 非 $null 时子进程环境只含该表，不继承当前进程。缺省 $null，其他工具行为不变。
        [hashtable] $Environment
    )

    $commandLine = Format-CommandLine -Exe $Exe -CliArgs $CliArgs

    # 前置条件不满足（如 symlink 因权限未创建、sizex 产物缺失）→ 跳过而非失败
    if ($RequiresPath -and -not (Test-Path -LiteralPath $RequiresPath)) {
        $skipNote = $SkipReason ? $SkipReason : "前置夹具缺失：$($RequiresPath.Replace($RepoRoot, '.'))"
        $script:Results.Add([pscustomobject]@{
            Name = $Name; Command = $commandLine; Expected = ($Expect -join '|')
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $skipNote
            StdOut = ''; StdErr = ''
        })
        return
    }

    $stdoutLines = @()
    if ($UseArgumentList) {
        $start = [System.Diagnostics.ProcessStartInfo]::new()
        $start.FileName = $Exe
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($arg in @($CliArgs)) {
            $start.ArgumentList.Add([string]$arg)
        }
        if ($null -ne $Environment) {
            $start.Environment.Clear()
            foreach ($key in @($Environment.Keys)) { $start.Environment[[string]$key] = [string]$Environment[$key] }
        }
        $process = [System.Diagnostics.Process]::Start($start)
        if (-not $process) { throw "无法启动 $Exe" }
        try {
            $process.StandardInput.Close()
            $stdoutTask = $process.StandardOutput.ReadToEndAsync()
            $stderrTask = $process.StandardError.ReadToEndAsync()
            $timeoutMs = 5000
            if (-not $process.WaitForExit($timeoutMs)) {
                try { $process.Kill($true) } catch { }
                $process.WaitForExit($timeoutMs)
                $actual = 124
                $stdout = ''
                $stderr = 'whichx 在期限内未退出'
                $stdoutLines = @()
            }
            else {
                if (-not [System.Threading.Tasks.Task]::WaitAll(@($stdoutTask, $stderrTask), $timeoutMs)) {
                    $actual = 124
                    $stdout = ''
                    $stderr = 'whichx 输出未在期限内排空'
                    $stdoutLines = @()
                }
                else {
                    $actual = $process.ExitCode
                    $stdout = $stdoutTask.Result
                    $stderr = $stderrTask.Result
                    $stdoutLines = @($stdout -split "`r?`n")
                }
            }
        }
        finally {
            $process.Dispose()
        }
    }
    elseif ($null -ne $Environment) {
        $start = [System.Diagnostics.ProcessStartInfo]::new()
        $start.FileName = $Exe
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.RedirectStandardInput = $StdIn.Count -gt 0
        $start.WorkingDirectory = (Get-Location).Path
        $utf8 = [System.Text.UTF8Encoding]::new($false)
        if ($start.RedirectStandardInput) { $start.StandardInputEncoding = $utf8 }
        $start.StandardOutputEncoding = $utf8
        $start.StandardErrorEncoding = $utf8
        foreach ($arg in @($CliArgs)) {
            [void]$start.ArgumentList.Add([string]$arg)
        }
        $start.Environment.Clear()
        foreach ($key in @($Environment.Keys)) {
            $start.Environment[[string]$key] = [string]$Environment[$key]
        }
        $process = [System.Diagnostics.Process]::Start($start)
        if (-not $process) { throw "无法启动 $Exe" }
        try {
            $stdoutTask = $process.StandardOutput.ReadToEndAsync()
            $stderrTask = $process.StandardError.ReadToEndAsync()
            # 显式环境隔离仍须传入调用方声明的stdin，不能静默丢弃批处理数据。
            if ($start.RedirectStandardInput) {
                try {
                    foreach ($line in $StdIn) { $process.StandardInput.WriteLine($line) }
                }
                catch [System.IO.IOException] {
                    # 提前退出时仍读取真实退出码/stderr，保全完整报告。
                    $Note = $Note + '；stdin写入失败：' + $_.Exception.Message
                }
                finally { $process.StandardInput.Close() }
            }
            $timeoutMs = 20000
            if (-not $process.WaitForExit($timeoutMs)) {
                try { $process.Kill($true) } catch { }
                $process.WaitForExit($timeoutMs)
                $actual = 124
                $stdout = ''
                $stderr = '子进程在期限内未退出'
                $stdoutLines = @()
            }
            else {
                if (-not [System.Threading.Tasks.Task]::WaitAll(@($stdoutTask, $stderrTask), $timeoutMs)) {
                    $actual = 124
                    $stdout = ''
                    $stderr = '子进程输出未在期限内排空'
                    $stdoutLines = @()
                }
                else {
                    $actual = $process.ExitCode
                    $stdout = $stdoutTask.Result
                    $stderr = $stderrTask.Result
                    $stdoutLines = @($stdout -split "`r?`n")
                }
            }
        }
        finally {
            $process.Dispose()
        }
    }
    elseif ($StdIn.Count -gt 0) {
        $stdoutLines = $StdIn | & $Exe @CliArgs 2>$script:StdErrFile
        $actual = $LASTEXITCODE
        $stdout = (@($stdoutLines) -join "`n")
        $stderr = if ((Get-Item -LiteralPath $script:StdErrFile).Length -gt 0) {
            [System.IO.File]::ReadAllText($script:StdErrFile, [System.Text.UTF8Encoding]::new($false))
        }
        else { '' }
    }
    else {
        $stdoutLines = & $Exe @CliArgs 2>$script:StdErrFile
        $actual = $LASTEXITCODE
        $stdout = (@($stdoutLines) -join "`n")
        $stderr = if ((Get-Item -LiteralPath $script:StdErrFile).Length -gt 0) {
            [System.IO.File]::ReadAllText($script:StdErrFile, [System.Text.UTF8Encoding]::new($false))
        }
        else { '' }
    }

    $status = if ($Expect -contains $actual) { 'PASS' } else { 'FAIL' }
    $note = $Note
    if ($status -eq 'PASS' -and $Validate) {
        $context = [pscustomobject]@{ Exit = $actual; StdOut = $stdout; StdErr = $stderr }
        $ok = $false
        try { $ok = [bool](& $Validate $context) }
        catch { $ok = $false; $note = "输出校验异常：$($_.Exception.Message)" }
        if (-not $ok) {
            $status = 'FAIL'
            if (-not $note) { $note = '退出码正确但 stdout 内容校验失败' }
        }
    }

    # 摘要优先取 stdout 首行；无 stdout 时退回 stderr 首行（错误类用例的信息在 stderr）
    $firstOut = (@($stdoutLines) | Where-Object { $_ -and $_.ToString().Trim() } | Select-Object -First 1)
    $summary = if ($firstOut) { [string]$firstOut }
    elseif ($stderr) { 'stderr: ' + (($stderr -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1) }
    else { '(无输出)' }

    $script:Results.Add([pscustomobject]@{
        Name = $Name; Command = $commandLine; Expected = ($Expect -join '|')
        Actual = [string]$actual; Status = $status; Summary = $summary
        Note = $note; StdOut = $stdout; StdErr = $stderr
    })
}

# ---------------------------------------------------------------- 结果呈现

function Write-ResultTable {
    $columns = @(
        @{ Key = 'Status';   Header = '结果';   Width = 6 },
        @{ Key = 'Name';     Header = '用例';   Width = 30 },
        @{ Key = 'Expected'; Header = '期望';   Width = 5 },
        @{ Key = 'Actual';   Header = '实际';   Width = 5 },
        @{ Key = 'Command';  Header = '命令行'; Width = 62 },
        @{ Key = 'Summary';  Header = '摘要';   Width = 44 }
    )
    # 单元格先截断，再按实际最大宽度对齐
    $rows = foreach ($r in $script:Results) {
        $row = @{}
        foreach ($c in $columns) { $row[$c.Key] = Format-Cell -Text ([string]$r.($c.Key)) -Width $c.Width }
        $row
    }
    $rows = @($rows)
    $widths = @{}
    foreach ($c in $columns) {
        $max = Get-DisplayWidth $c.Header
        foreach ($row in $rows) {
            $w = Get-DisplayWidth $row[$c.Key]
            if ($w -gt $max) { $max = $w }
        }
        $widths[$c.Key] = $max
    }

    $header = (($columns | ForEach-Object { Set-CellPadding -Text $_.Header -Width $widths[$_.Key] }) -join '  ')
    Write-Host ''
    Write-Host $header
    Write-Host (($columns | ForEach-Object { '-' * $widths[$_.Key] }) -join '  ')

    for ($i = 0; $i -lt $rows.Count; $i++) {
        $row = $rows[$i]
        $statusCell = Set-CellPadding -Text $row['Status'] -Width $widths['Status']
        $rest = (($columns | Where-Object { $_.Key -ne 'Status' } |
            ForEach-Object { Set-CellPadding -Text $row[$_.Key] -Width $widths[$_.Key] }) -join '  ')
        if ($script:UseColor) {
            $color = switch ($row['Status']) { 'PASS' { 'Green' } 'FAIL' { 'Red' } default { 'Yellow' } }
            Write-Host $statusCell -ForegroundColor $color -NoNewline
            Write-Host ('  ' + $rest)
        }
        else {
            Write-Host ($statusCell + '  ' + $rest)
        }
    }

    # 备注单独列出（表格内易被截断）
    $noted = @($script:Results | Where-Object { $_.Note })
    if ($noted.Count -gt 0) {
        Write-Host ''
        Write-Host '备注：'
        foreach ($r in $noted) { Write-Host "  - $($r.Name)：$($r.Note)" }
    }
}

# ---------------------------------------------------------------- 前置准备

try {
    # 子进程的 stdout/stderr 按 UTF-8 读取，避免中文提示乱码（无控制台时忽略失败）
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
}
catch {
    Write-Note "设置 UTF-8 控制台编码失败，中文输出可能显示为乱码：$($_.Exception.Message)"
}

if ($Build -and $Tool -in 'pathx', 'whichx', 'timex', 'jsoncheck', 'gitrecent', 'linex', 'diffline', 'newerx', 'envx', 'kvx', 'gitwhy', 'runx', 'all') { Invoke-DotnetBuild }

if ($Generate -or -not (Test-Path -LiteralPath (Join-Path $Fixtures 'env-snapshot.json'))) {
    if ($Generate) {
        Write-Note "生成夹具：pwsh `"$GeneratorScript`" -OutputRoot `"$Fixtures`""
        & $GeneratorScript -OutputRoot $Fixtures | Out-Null
    }
    else {
        Write-Host "夹具目录 $Fixtures 不存在或不完整。" -ForegroundColor Yellow
        Write-Host "请先运行：pwsh `"$GeneratorScript`" -OutputRoot `"$Fixtures`"" -ForegroundColor Yellow
        Write-Host '或以 -Generate 开关重跑本脚本自动生成。' -ForegroundColor Yellow
        exit 2
    }
}

$Pathx = Resolve-ToolPath -Project 'Pathx' -Executable 'pathx'
$Whichx = Resolve-ToolPath -Project 'Whichx' -Executable 'whichx'
$Timex = Resolve-ToolPath -Project 'Timex' -Executable 'timex'
$Jsoncheck = Resolve-ToolPath -Project 'Jsoncheck' -Executable 'jsoncheck'
$Gitrecent = Resolve-ToolPath -Project 'Gitrecent' -Executable 'gitrecent'
$Linex = Resolve-ToolPath -Project 'Linex' -Executable 'linex'
$Diffline = Resolve-ToolPath -Project 'Diffline' -Executable 'diffline'
$Newerx = Resolve-ToolPath -Project 'Newerx' -Executable 'newerx'
$Envx = Resolve-ToolPath -Project 'Envx' -Executable 'envx'
$Kvx = Resolve-ToolPath -Project 'Kvx' -Executable 'kvx'
$Gitwhy = Resolve-ToolPath -Project 'Gitwhy' -Executable 'gitwhy'
$Runx = Resolve-ToolPath -Project 'Runx' -Executable 'runx'
$needPathx = $Tool -in 'pathx', 'all'
$needWhichx = $Tool -in 'whichx', 'all'
$needTimex = $Tool -in 'timex', 'all'
$needJsoncheck = $Tool -in 'jsoncheck', 'all'
$needGitrecent = $Tool -in 'gitrecent', 'all'
$needLinex = $Tool -in 'linex', 'all'
$needDiffline = $Tool -in 'diffline', 'all'
$needNewerx = $Tool -in 'newerx', 'all'
$needEnvx = $Tool -in 'envx', 'all'
$needKvx = $Tool -in 'kvx', 'all'
$needGitwhy = $Tool -in 'gitwhy', 'all'
$needRunx = $Tool -in 'runx', 'all'
$needSizex = $Tool -in 'sizex', 'all'
$needRetryx = $Tool -in 'retryx', 'all'
$needWaitx = $Tool -in 'waitx', 'all'
$needPortcheck = $Tool -in 'portcheck', 'all'
$needDnsx = $Tool -in 'dnsx', 'all'
$needEmptyx = $Tool -in 'emptyx', 'all'
$needExitx = $Tool -in 'exitx', 'all'
$needRecentx = $Tool -in 'recentx', 'all'
$needUrlx = $Tool -in 'urlx', 'all'
$needLogx = $Tool -in 'logx', 'all'
$needDriftx = $Tool -in 'driftx', 'all'
$needHashx = $Tool -in 'hashx', 'all'
$needHeadx = $Tool -in 'headx', 'all'
$needEncx = $Tool -in 'encx', 'all'
$needProctree = $Tool -in 'proctree', 'all'
$needWatchfile = $Tool -in 'watchfile', 'all'
$needPidofx = $Tool -in 'pidofx', 'all'
$needOwnx = $Tool -in 'ownx', 'all'
if (($needPathx -and -not $Pathx) -or ($needWhichx -and -not $Whichx) -or ($needTimex -and -not $Timex) -or ($needJsoncheck -and -not $Jsoncheck) -or ($needGitrecent -and -not $Gitrecent) -or ($needLinex -and -not $Linex) -or ($needDiffline -and -not $Diffline) -or ($needNewerx -and -not $Newerx)) {
    Write-Host '未找到可执行文件（已查找 bin\Debug\net10.0 与 bin\Release\net10.0）。' -ForegroundColor Yellow
    Write-Host "请先运行：dotnet build `"$Solution`"" -ForegroundColor Yellow
    Write-Host '或以 -Build 开关重跑本脚本自动构建。' -ForegroundColor Yellow
    exit 2
}
# Go 线：先找已有产物，缺失时 go build 现场编译（-Build 强制重编）；
# go 不可用时路径指向不存在的产物，下方用例经 -RequiresPath 整体 SKIP（不硬中止）
$Sizex = if ($needSizex) { Resolve-GoToolPath -Name sizex -ForceBuild:$Build } else { $null }
$SizexSkipReason = 'sizex 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Retryx = if ($needRetryx) { Resolve-GoToolPath -Name retryx -ForceBuild:$Build } else { $null }
$RetryxSkipReason = 'retryx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Waitx = if ($needWaitx) { Resolve-GoToolPath -Name waitx -ForceBuild:$Build } else { $null }
$WaitxSkipReason = 'waitx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Portcheck = if ($needPortcheck) { Resolve-GoToolPath -Name portcheck -ForceBuild:$Build } else { $null }
$PortcheckSkipReason = 'portcheck 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Dnsx = if ($needDnsx) { Resolve-GoToolPath -Name dnsx -ForceBuild:$Build } else { $null }
$DnsxSkipReason = 'dnsx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Emptyx = if ($needEmptyx) { Resolve-GoToolPath -Name emptyx -ForceBuild:$Build } else { $null }
$EmptyxSkipReason = 'emptyx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Exitx = if ($needExitx) { Resolve-GoToolPath -Name exitx -ForceBuild:$Build } else { $null }
$ExitxSkipReason = 'exitx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Recentx = if ($needRecentx) { Resolve-GoToolPath -Name recentx -ForceBuild:$Build } else { $null }
$RecentxSkipReason = 'recentx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Urlx = if ($needUrlx) { Resolve-GoToolPath -Name urlx -ForceBuild:$Build } else { $null }
$UrlxSkipReason = 'urlx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Logx = if ($needLogx) { Resolve-GoToolPath -Name logx -ForceBuild:$Build } else { $null }
$LogxSkipReason = 'logx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Driftx = if ($needDriftx) { Resolve-GoToolPath -Name driftx -ForceBuild:$Build } else { $null }
$DriftxSkipReason = 'driftx 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过'
$Hashx = if ($needHashx) { Resolve-CppToolPath -Name hashx -ForceBuild:$Build } else { $null }
$HashxSkipReason = 'hashx 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过'
$Headx = if ($needHeadx) { Resolve-CppToolPath -Name headx -ForceBuild:$Build } else { $null }
$HeadxSkipReason = 'headx 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过'
$Encx = if ($needEncx) { Resolve-CppToolPath -Name encx -ForceBuild:$Build } else { $null }
$EncxSkipReason = 'encx 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过'
$Proctree = if ($needProctree) { Resolve-CppToolPath -Name proctree -ForceBuild:$Build } else { $null }
$ProctreeSkipReason = 'proctree 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过'
$Watchfile = if ($needWatchfile) { Resolve-CppToolPath -Name watchfile -ForceBuild:$Build } else { $null }
$WatchfileSkipReason = 'watchfile 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过'
$Pidofx = if ($needPidofx) { Resolve-CppToolPath -Name pidofx -ForceBuild:$Build } else { $null }
$PidofxSkipReason = 'pidofx 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过'
$Ownx = if ($needOwnx) { Resolve-CppToolPath -Name ownx -ForceBuild:$Build } else { $null }
$OwnxSkipReason = 'ownx 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过'

# ---- 夹具路径 ----
$Tree = Join-Path $Fixtures 'tree'
$Names = Join-Path $Fixtures 'names'
$Links = Join-Path $Fixtures 'links'
$Snapshot = Join-Path $Fixtures 'env-snapshot.json'
$JsonDir = Join-Path $Fixtures 'json'
$KvDir = Join-Path $Fixtures 'kv'
$EnvxDir = Join-Path $Fixtures 'envx'
$LogxDir = Join-Path $Fixtures 'logx'

Write-Note "仓库根：$RepoRoot"
if ($needPathx) { Write-Note "pathx ：$Pathx" }
if ($needWhichx) { Write-Note "whichx：$Whichx" }
if ($needTimex) { Write-Note "timex ：$Timex" }
if ($needJsoncheck) { Write-Note "jsoncheck：$Jsoncheck" }
if ($needGitrecent) { Write-Note "gitrecent：$Gitrecent" }
if ($needLinex) { Write-Note "linex：$Linex" }
if ($needDiffline) { Write-Note "diffline：$Diffline" }
if ($needNewerx) { Write-Note "newerx：$Newerx" }
if ($needEnvx) { Write-Note "envx：$Envx" }
if ($needKvx) { Write-Note "kvx：$Kvx" }
if ($needGitwhy) { Write-Note "gitwhy：$Gitwhy" }
if ($needRunx) { Write-Note "runx：$Runx" }
if ($needSizex) { Write-Note "sizex ：$Sizex" }
if ($needRetryx) { Write-Note "retryx：$Retryx" }
if ($needWaitx) { Write-Note "waitx ：$Waitx" }
if ($needPortcheck) { Write-Note "portcheck：$Portcheck" }
if ($needDnsx) { Write-Note "dnsx ：$Dnsx" }
if ($needEmptyx) { Write-Note "emptyx：$Emptyx" }
if ($needExitx) { Write-Note "exitx ：$Exitx" }
if ($needRecentx) { Write-Note "recentx：$Recentx" }
if ($needUrlx) { Write-Note "urlx  ：$Urlx" }
if ($needLogx) { Write-Note "logx  ：$Logx" }
if ($needDriftx) { Write-Note "driftx：$Driftx" }
if ($needHashx) { Write-Note "hashx ：$Hashx" }
if ($needHeadx) { Write-Note "headx ：$Headx" }
if ($needEncx) { Write-Note "encx  ：$Encx" }
if ($needProctree) { Write-Note "proctree：$Proctree" }
if ($needWatchfile) { Write-Note "watchfile：$Watchfile" }
if ($needPidofx) { Write-Note "pidofx：$Pidofx" }
if ($needOwnx) { Write-Note "ownx：$Ownx" }
Write-Note "夹具  ：$Fixtures"

# ---------------------------------------------------------------- pathx 用例

if ($needPathx) {
    Write-Section 'pathx'
    $pathxNativeStyle = if ($IsWindows) { 'windows' } else { 'unix' }
    $pathxDirectoryLink = if ($IsWindows) { 'junction-to-target' } else { 'symlink-to-target' }

    Invoke-Case -Name '-V 输出版本' -Exe $Pathx -Expect 0 `
        -CliArgs @('-V') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'pathx 0.8.3' }

    Invoke-Case -Name 'normalize 折叠 . 与 ..' -Exe $Pathx -Expect 0 `
        -CliArgs @('normalize', (Join-Path $Tree 'src\..\docs\.\README.md')) `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq (Join-Path $Tree 'docs\README.md') }

    Invoke-Case -Name 'normalize --json envelope' -Exe $Pathx -Expect 0 `
        -CliArgs @('normalize', (Join-Path $Tree 'src\main.cpp'), '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'pathx' -and $o.command -eq 'normalize' -and $o.result.normalized
        }

    Invoke-Case -Name 'absolute --base 拼接' -Exe $Pathx -Expect 0 `
        -CliArgs @('absolute', 'src/main.cpp', '--as', $pathxNativeStyle, '--base', $Tree) `
        -Validate { param($r)
            $out = $r.StdOut.TrimEnd()
            $out -eq (Join-Path $Tree 'src/main.cpp')
        }

    Invoke-Case -Name 'absolute --json envelope' -Exe $Pathx -Expect 0 `
        -CliArgs @('absolute', 'src/main.cpp', '--as', $pathxNativeStyle, '--base', $Tree, '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.command -eq 'absolute' -and
                $o.result.absolute -eq (Join-Path $Tree 'src\main.cpp')
        }

    Invoke-Case -Name 'split --json 多扩展名' -Exe $Pathx -Expect 0 `
        -CliArgs @('split', (Join-Path $Tree 'build\Debug\obj\x64\artifacts\app.tar.gz'), '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.file_name -eq 'app.tar.gz' -and
                $o.result.extensions -contains 'tar' -and $o.result.extensions -contains 'gz'
        }

    Invoke-Case -Name 'split --json Unicode 文件名' -Exe $Pathx -Expect 0 `
        -CliArgs @('split', (Join-Path $Names "emoji-$([char]::ConvertFromUtf32(0x1F680))-file.txt"), '--json') `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).result.extension -eq 'txt' }

    Invoke-Case -Name 'relative 同根跨子树' -Exe $Pathx -Expect 0 `
        -CliArgs @('relative', (Join-Path $Tree 'src\core'), (Join-Path $Tree 'docs\api\v1')) `
        -Validate { param($r) $r.StdOut -match '\.\.' -and $r.StdOut -match 'docs' }

    Invoke-Case -Name 'relative 跨根（结果为否）' -Exe $Pathx -Expect 1 `
        -CliArgs @('relative', 'C:\windows', 'D:\data')

    Invoke-Case -Name 'isabs 绝对路径' -Exe $Pathx -Expect 0 `
        -CliArgs @('isabs', $Tree) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'true' }

    Invoke-Case -Name 'isabs 相对路径' -Exe $Pathx -Expect 1 `
        -CliArgs @('isabs', 'src\main.cpp') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'false' }

    Invoke-Case -Name 'same 词法相同' -Exe $Pathx -Expect 0 `
        -CliArgs @('same', (Join-Path $Tree 'src\main.cpp'), (Join-Path $Tree 'docs\..\src\.\main.cpp')) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'same' }

    Invoke-Case -Name 'same 词法不同' -Exe $Pathx -Expect 1 `
        -CliArgs @('same', (Join-Path $Tree 'src\main.cpp'), (Join-Path $Tree 'docs\README.md')) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'different' }

    Invoke-Case -Name 'same --physical 穿透本平台目录链接' -Exe $Pathx -Expect 0 `
        -CliArgs @('same', '--physical',
            (Join-Path $Links ($pathxDirectoryLink + '/payload.txt')),
            (Join-Path $Links 'real-target\payload.txt')) `
        -RequiresPath (Join-Path $Links $pathxDirectoryLink) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'same' }

    Invoke-Case -Name 'resolve 穿透本平台目录链接' -Exe $Pathx -Expect 0 `
        -CliArgs @('resolve', (Join-Path $Links ($pathxDirectoryLink + '/payload.txt'))) `
        -RequiresPath (Join-Path $Links $pathxDirectoryLink) `
        -Validate { param($r) $r.StdOut.Trim() -eq (Join-Path $Links 'real-target\payload.txt') }

    Invoke-Case -Name 'resolve 穿透文件 symlink' -Exe $Pathx -Expect 0 `
        -CliArgs @('resolve', (Join-Path $Links 'symlink-to-file.txt')) `
        -RequiresPath (Join-Path $Links 'symlink-to-file.txt') `
        -Validate { param($r) $r.StdOut.Trim().EndsWith('payload.txt') }

    Invoke-Case -Name 'resolve 本平台大小写规则' -Exe $Pathx -Expect $(if ($IsWindows) { 0 } else { 4 }) `
        -CliArgs @('resolve', (Join-Path $Names 'main.txt')) `
        -Validate { param($r)
            if ($IsWindows) { $r.StdOut.Trim().EndsWith('Main.TXT') -and -not $r.StdErr }
            else { -not $r.StdOut -and $r.StdErr -match 'main.txt' }
        }

    Invoke-Case -Name 'resolve 精确大小写正例' -Exe $Pathx -Expect 0 `
        -CliArgs @('resolve', (Join-Path $Names 'Main.TXT')) `
        -Validate { param($r) $r.StdOut.Trim().EndsWith('Main.TXT') -and -not $r.StdErr }

    Invoke-Case -Name 'resolve 路径不存在' -Exe $Pathx -Expect 4 `
        -CliArgs @('resolve', (Join-Path $Fixtures 'no-such-dir\no-such-file.txt'))

    Invoke-Case -Name 'basename --strip 去后缀' -Exe $Pathx -Expect 0 `
        -CliArgs @('basename', (Join-Path $Tree 'src\main.cpp'), '--strip', '.cpp') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'main' }

    Invoke-Case -Name 'basename --strip 多扩展名' -Exe $Pathx -Expect 0 `
        -CliArgs @('basename', (Join-Path $Names 'archive.tar.gz'), '--strip', '.gz') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'archive.tar' }

    Invoke-Case -Name 'join --as unix 三段拼接' -Exe $Pathx -Expect 0 `
        -CliArgs @('join', '--as', 'unix', 'usr', 'local', 'bin') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'usr/local/bin' }

    Invoke-Case -Name 'join 段数不足（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('join', 'a')

    Invoke-Case -Name 'join 空段（输入无效）' -Exe $Pathx -Expect 3 `
        -CliArgs @('join', '--as', 'unix', 'a', '', 'b')

    Invoke-Case -Name 'dirname 提取父目录' -Exe $Pathx -Expect 0 `
        -CliArgs @('dirname', 'a/b/c.txt') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'a/b' }

    Invoke-Case -Name 'is-under 位于 base 下' -Exe $Pathx -Expect 0 `
        -CliArgs @('is-under', '--base', '/usr', '/usr/local') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'true' }

    Invoke-Case -Name 'is-under 自身不算 under' -Exe $Pathx -Expect 1 `
        -CliArgs @('is-under', '--base', '/usr', '/usr') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'false' }

    Invoke-Case -Name 'commonpath 组件前缀' -Exe $Pathx -Expect 0 `
        -CliArgs @('commonpath', '/usr/lib', '/usr/local/lib') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '/usr' }

    Invoke-Case -Name 'commonpath 无公共目录（结果为否）' -Exe $Pathx -Expect 1 `
        -CliArgs @('commonpath', 'foo', 'bar')

    Invoke-Case -Name 'commonpath 段数不足（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('commonpath', 'a')

    Invoke-Case -Name 'change-extension 替换最后扩展' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', 'a.tar.gz', '--to', 'txt') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'a.tar.txt' }

    Invoke-Case -Name 'change-extension 隐藏文件添加扩展' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', '.gitignore', '--to', 'bak') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '.gitignore.bak' }

    Invoke-Case -Name 'change-extension 空 --to 删除扩展' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', 'a.txt', '--to', '') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'a' }

    Invoke-Case -Name 'change-extension 非法扩展（输入无效）' -Exe $Pathx -Expect 3 `
        -CliArgs @('change-extension', 'a.txt', '--to', 'tar.gz')

    Invoke-Case -Name 'change-extension stdin 批处理' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', '-', '--to', 'txt') -StdIn @('src/a.tar.gz', 'Makefile') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq "src/a.tar.txt`nMakefile.txt" }

    Invoke-Case -Name 'convert --to wsl' -Exe $Pathx -Expect 0 `
        -CliArgs @('convert', 'C:\Users\dev\project', '--to', 'wsl') `
        -Validate { param($r) $r.StdOut.Trim() -eq '/mnt/c/Users/dev/project' }

    Invoke-Case -Name 'quote --shell powershell' -Exe $Pathx -Expect 0 `
        -CliArgs @('quote', (Join-Path $Names 'with space.txt'), '--shell', 'powershell') `
        -Validate { param($r) $r.StdOut.Trim().StartsWith("'") -and $r.StdOut -match 'with space' }

    Invoke-Case -Name 'uri 路径 → file URI' -Exe $Pathx -Expect 0 `
        -CliArgs @('uri', (Join-Path $Names 'with space.txt')) `
        -Validate { param($r) $r.StdOut.Trim().StartsWith('file:///') -and $r.StdOut -match '%20' }

    Invoke-Case -Name 'uri --decode 反向' -Exe $Pathx -Expect 0 `
        -CliArgs @('uri', 'file:///C:/a%20b/c.txt', '--decode') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'C:\a b\c.txt' }

    Invoke-Case -Name 'stdin 批处理 normalize -' -Exe $Pathx -Expect 0 `
        -CliArgs @('normalize', '-') -StdIn @('C:\a\.\b', 'x\..\y') `
        -Validate { param($r) ($r.StdOut -split "`n").Count -eq 2 -and $r.StdOut -match 'C:\\a\\b' }

    Invoke-Case -Name 'man 输出 roff 手册页' -Exe $Pathx -Expect 0 `
        -CliArgs @('man') `
        -Validate { param($r) $r.StdOut -match '^\.TH PATHX 1' }

    Invoke-Case -Name 'completion pwsh 脚本' -Exe $Pathx -Expect 0 `
        -CliArgs @('completion', 'pwsh') `
        -Validate { param($r) $r.StdOut.Length -gt 0 }

    Invoke-Case -Name 'completion 非法 shell（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('completion', 'fish') `
        -Note 'pathx completion 只支持 bash|zsh|pwsh；fish 为解析错误 → 2'

    Invoke-Case -Name '--no-color 错误无 ANSI 转义' -Exe $Pathx -Expect 3 `
        -CliArgs @('normalize', '', '--no-color') `
        -Validate { param($r) -not $r.StdErr.Contains([char]27) -and $r.StdErr -match 'pathx:' }

    Invoke-Case -Name '-0 与 --json 互斥（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('normalize', $Tree, '-0', '--json')

    Invoke-Case -Name '空路径（输入无效）' -Exe $Pathx -Expect 3 `
        -CliArgs @('normalize', '')
}

# ---------------------------------------------------------------- whichx 用例

if ($needWhichx) {
    Write-Section 'whichx'
    # 本工具只查询合成 PATH，不依赖宿主 shell 的实际命令搜索环境。
    $whichxBin = Join-Path $Fixtures 'bin/bin1'
    $whichxSecondBin = Join-Path $Fixtures 'bin/bin2'
    $fakePwsh = Join-Path $whichxBin $(if ($IsWindows) { 'pwsh.EXE' } else { 'pwsh' })
    [IO.File]::WriteAllText($fakePwsh, '# whichx 查询夹具，绝不执行')
    if (-not $IsWindows) {
        [IO.File]::SetUnixFileMode($fakePwsh, [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite -bor [IO.UnixFileMode]::UserExecute)
    }
    $whichxEnvironment = @{ PATH = $whichxBin + [IO.Path]::PathSeparator + $whichxSecondBin; PATHEXT = '.EXE;.CMD'; NO_COLOR = '1' }
    # 框架依赖的普通Release apphost沿用任务私有运行时；AOT另行指定路径验收。
    if ($env:DOTNET_ROOT) { $whichxEnvironment.DOTNET_ROOT = $env:DOTNET_ROOT }

    Invoke-Case -Name '--version 输出' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'whichx 0.7.0' }

    Invoke-Case -Name 'resolve pwsh 命中' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'pwsh') `
        -Validate { param($r) $r.StdOut -match 'Selected:' -and $r.StdOut -match 'pwsh' }

    Invoke-Case -Name 'resolve 命令不存在（结果为否）' -Exe $Whichx -Environment $whichxEnvironment -Expect 1 `
        -CliArgs @('resolve', 'zz-no-such-command-zz')

    Invoke-Case -Name 'resolve --json envelope' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'pwsh', '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'whichx' -and $o.result.selected
        }

    Invoke-Case -Name 'resolve --env 夹具快照' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--env', $Snapshot) `
        -Validate { param($r) $r.StdOut -match $(if ($IsWindows) { 'bin1\\hellox\.EXE' } else { 'bin1/hellox' }) }

    Invoke-Case -Name 'resolve --all 影子重名' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--all', '--env', $Snapshot) `
        -Validate { param($r)
            $r.StdOut -match 'selected' -and $r.StdOut -match 'shadowed by 1' -and $r.StdOut -match 'bin2[\\/]hellox'
        }

    Invoke-Case -Name 'resolve --trace 类型判定' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--trace', '--json', '--env', $Snapshot) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.candidates[0].trace.type
        }

    Invoke-Case -Name 'resolve stdin 批处理' -Exe $Whichx -Environment $whichxEnvironment -Expect 1 `
        -CliArgs @('resolve', '-') -StdIn @('pwsh', 'zz-no-such-command-zz') `
        -Validate { param($r) $r.StdOut -match 'pwsh ->' } `
        -Note '批处理退出码取各行最大值：命中行 0 + 未命中行 1 → 1'

    Invoke-Case -Name 'resolve 非法命令名（输入无效）' -Exe $Whichx -Environment $whichxEnvironment -Expect 3 `
        -CliArgs @('resolve', 'a\b')

    Invoke-Case -Name 'resolve --env 文件不存在' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 `
        -CliArgs @('resolve', 'hellox', '--env', (Join-Path $Fixtures 'no-such-env.json'))

    Invoke-Case -Name 'path --env 空路径人类轨' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('path', '--env', '', '--no-color') `
        -Validate { param($r)
            $r.StdOut.Trim().Length -eq 0 -and $r.StdErr -match 'env snapshot file not found' -and
            $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'path --env 空路径 JSON' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('path', '--env', '', '--json', '--no-color') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'env_file_not_found' -and
            $r.StdOut.Trim().Length -gt 0 -and $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'resolve --env 空路径人类轨' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('resolve', 'not-a-real-command', '--env', '', '--no-color') `
        -Validate { param($r)
            $r.StdOut.Trim().Length -eq 0 -and $r.StdErr -match 'env snapshot file not found' -and
            $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'resolve --env 空路径 JSON' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('resolve', 'not-a-real-command', '--env', '', '--json', '--no-color') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'env_file_not_found' -and
            $r.StdOut.Trim().Length -gt 0 -and $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'path --env 非法路径 JSON' -Exe $Whichx -Environment $whichxEnvironment -Expect 4 -UseArgumentList `
        -CliArgs @('path', '--env', 'env|snap.json', '--json', '--no-color') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'env_file_not_found' -and
            $r.StdErr -notmatch 'ArgumentException'
        }

    Invoke-Case -Name 'resolve 未知 flag（用法错误）' -Exe $Whichx -Environment $whichxEnvironment -Expect 2 `
        -CliArgs @('resolve', 'pwsh', '--bogus')

    Invoke-Case -Name 'path 合成 PATH 诊断' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('path') `
        -Note '合成 PATH 两目录均存在且无重复，严格期望 0'

    Invoke-Case -Name 'path --env 夹具快照（健康）' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('path', '--env', $Snapshot) `
        -Validate { param($r) $r.StdOut -match 'bin1' -and $r.StdOut -match 'bin2' }

    Invoke-Case -Name 'path --duplicates --env 无重复' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('path', '--duplicates', '--env', $Snapshot)

    Invoke-Case -Name 'resolve --why 选中原因' -Exe $Whichx -Environment $whichxEnvironment -Expect 0 `
        -CliArgs @('resolve', 'hellox', '--why', '--env', $Snapshot) `
        -Validate { param($r) $r.StdOut -match 'Lookup:' -and $r.StdOut -match 'why:' }

    Invoke-Case -Name '-0 与 --json 互斥（用法错误）' -Exe $Whichx -Environment $whichxEnvironment -Expect 2 `
        -CliArgs @('resolve', 'pwsh', '-0', '--json')
}

# ---------------------------------------------------------------- sizex 用例

if ($needSizex) {
    Write-Section 'sizex'

    # --version/--help 冒烟（conventions §11.2 发布检查清单）
    Invoke-Case -Name '--version 输出' -Exe $Sizex -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'sizex 0.8.1' }

    Invoke-Case -Name '--help 含示例' -Exe $Sizex -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' }

    Invoke-Case -Name '默认人类轨汇总' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            # 人类轨每行 <size><TAB><path>（文档 §2.4）：至少一行含 TAB 且以 TAB 后接顶层路径结尾
            # @() 包裹：StrictMode 3 下单行结果无 .Count 属性
            @($r.StdOut -split "`n" | Where-Object { $_ -match "`t" }).Count -ge 1 -and
                $r.StdOut.TrimEnd().EndsWith("`t$Tree")
        }

    Invoke-Case -Name '--max-depth 1 子目录小计' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree, '--max-depth', '1') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r) @($r.StdOut -split "`n" | Where-Object { $_ }).Count -gt 1 }

    Invoke-Case -Name '--exclude build 子目录不可见' -Exe $Sizex -Expect 0 `
        -CliArgs @('--exclude', 'build', '--max-depth', '1', $Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            # v0.2：命中排除的子目录不下钻、不出现在 --max-depth 展开行中
            $r.StdOut -notmatch [regex]::Escape((Join-Path $Tree 'build')) -and
                $r.StdOut -match [regex]::Escape((Join-Path $Tree 'src'))
        }

    Invoke-Case -Name '--sort 降序' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree, '--sort') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    Invoke-Case -Name '--json envelope' -Exe $Sizex -Expect 0 `
        -CliArgs @($Tree, '--json') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'sizex' -and $o.command -eq 'sizex' -and
                $null -ne $o.result.paths -and $o.result.paths.Count -ge 1
        }

    Invoke-Case -Name '顶层路径不存在' -Exe $Sizex -Expect 4 `
        -CliArgs @(Join-Path $Fixtures 'no-such-dir') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    Invoke-Case -Name '--max-depth 负值（用法错误）' -Exe $Sizex -Expect 2 `
        -CliArgs @('--max-depth', '-1', $Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    Invoke-Case -Name '空路径（输入无效）' -Exe $Sizex -Expect 3 `
        -CliArgs @('') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason

    # v0.3：--allocated 普通文件（文档 §5.2）；断言 TAB 分隔且 size 为正整数，不写死簇大小
    $SizexPlainFile = Join-Path $Tree 'src\main.cpp'
    Invoke-Case -Name '--allocated 普通文件' -Exe $Sizex -Expect 0 `
        -CliArgs @('--allocated', '--bytes', $SizexPlainFile) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $line = ($r.StdOut -split "`n" | Where-Object { $_ }) | Select-Object -First 1
            $parts = $line -split "`t", 2
            $parts.Count -eq 2 -and $parts[0] -match '^\d+$' -and [int64]$parts[0] -ge 0
        }

    # v0.4：能构造硬链接时 --dedupe-hardlinks 只计一次；造不出则 SKIP 并注明
    $SizexHlRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('xutils-sizex-v08-hl-' + [guid]::NewGuid().ToString('N'))
    $SizexHlLink = Join-Path $SizexHlRoot 'b.txt'
    $SizexHlReady = $false
    if ($Sizex -and (Test-Path -LiteralPath $Sizex)) {
        try {
            New-Item -ItemType Directory -Path $SizexHlRoot | Out-Null
            $hlA = Join-Path $SizexHlRoot 'a.txt'
            [System.IO.File]::WriteAllBytes($hlA, [Text.Encoding]::ASCII.GetBytes('hello-hardlink'))
            New-Item -ItemType HardLink -Path $SizexHlLink -Target $hlA -ErrorAction Stop | Out-Null
            $SizexHlReady = Test-Path -LiteralPath $SizexHlLink
        } catch {
            $SizexHlReady = $false
        }
    }
    $SizexHlRequires = if ($SizexHlReady) { $Sizex } else { $SizexHlLink }
    $SizexHlSkip = if ($Sizex -and (Test-Path -LiteralPath $Sizex) -and -not $SizexHlReady) {
        '文件系统不支持硬链接，跳过 --dedupe-hardlinks 冒烟'
    } else {
        $SizexSkipReason
    }
    Invoke-Case -Name '--dedupe-hardlinks 硬链接只计一次' -Exe $Sizex -Expect 0 `
        -CliArgs @('--dedupe-hardlinks', '--bytes', $SizexHlRoot) `
        -RequiresPath $SizexHlRequires -SkipReason $SizexHlSkip `
        -Validate { param($r)
            $line = ($r.StdOut -split "`n" | Where-Object { $_ }) | Select-Object -First 1
            $parts = $line -split "`t", 2
            $parts.Count -eq 2 -and $parts[0] -eq '14'
        }
    Invoke-Case -Name '--dedupe-hardlinks --json hardlinks_deduped' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--dedupe-hardlinks', $SizexHlRoot) `
        -RequiresPath $SizexHlRequires -SkipReason $SizexHlSkip `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.8.1' -and
                $o.result.paths[0].bytes -eq 14 -and $o.result.paths[0].files -eq 2 -and
                $o.result.paths[0].hardlinks_deduped -eq 1
        }

    Invoke-Case -Name 'stdin - 合成一份汇总' -Exe $Sizex -Expect 0 `
        -CliArgs @('-') -StdIn @($Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $line = ($r.StdOut -split "`n" | Where-Object { $_ }) | Select-Object -First 1
            $line -match "`t" -and $line.TrimEnd().EndsWith("`t$Tree")
        }

    Invoke-Case -Name '--jobs 2 对本仓小树' -Exe $Sizex -Expect 0 `
        -CliArgs @('--jobs', '2', $Tree) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            @($r.StdOut -split "`n" | Where-Object { $_ -match "`t" }).Count -ge 1 -and
                $r.StdOut.TrimEnd().EndsWith("`t$Tree")
        }
    # v0.8：独占临时目录，不覆盖其他任务；精确统计与榜单共用本次遍历。
    $SizexTopRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('xutils-sizex-v08-top-' + [guid]::NewGuid().ToString('N'))
    $SizexTopDeep = Join-Path $SizexTopRoot 'sub/deep'
    $SizexTopEmpty = Join-Path $SizexTopRoot 'empty'
    $SizexTopLarge = Join-Path $SizexTopDeep 'large.bin'
    $SizexTopSmall = Join-Path $SizexTopRoot 'small.bin'
    $SizexTopZero = Join-Path $SizexTopRoot '中文 空格.bin'
    New-Item -ItemType Directory -Path $SizexTopDeep, $SizexTopEmpty | Out-Null
    [IO.File]::WriteAllBytes($SizexTopLarge, [byte[]]::new(8192))
    [IO.File]::WriteAllBytes($SizexTopSmall, [byte[]]::new(64))
    [IO.File]::WriteAllBytes($SizexTopZero, [byte[]]::new(0))

    Invoke-Case -Name '--top-files 深层查找不受 max-depth 限制' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '2', '--max-depth', '0', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $p = $o.result.paths[0]
            $o.ok -and $o.version -eq '0.8.1' -and $p.bytes -eq 8256 -and $p.files -eq 3 -and
                $p.children.Count -eq 0 -and $p.top_files.limit -eq 2 -and $p.top_files.rank_by -eq 'bytes' -and
                $p.top_files.entries.Count -eq 2 -and $p.top_files.entries[0].path -eq $SizexTopLarge -and
                $p.top_files.entries[0].bytes -eq 8192 -and $p.top_files.entries[1].path -eq $SizexTopSmall -and
                $p.top_files.entries[1].bytes -eq 64 -and $r.StdErr -eq ''
        }

    Invoke-Case -Name '--top-files N大于文件数保留零字节中文路径' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '10000', '--jobs', '4', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.bytes -eq 8256 -and $p.top_files.entries.Count -eq 3 -and
                $p.top_files.entries[2].path -eq $SizexTopZero -and $p.top_files.entries[2].bytes -eq 0
        }

    Invoke-Case -Name '--top-by allocated 单个模型含双指标' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '5', '--top-by', 'allocated', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $entries = @($p.top_files.entries)
            $p.top_files.rank_by -eq 'allocated' -and $entries.Count -eq 3 -and
                $entries[0].allocated_bytes -ge $entries[1].allocated_bytes -and
                $entries[1].allocated_bytes -ge $entries[2].allocated_bytes -and
                @($entries | Where-Object { $_.bytes -eq 8192 -and $_.path -eq $SizexTopLarge }).Count -eq 1
        }

    Invoke-Case -Name '--top-files 人类轨标明排序与双指标' -Exe $Sizex -Expect 0 `
        -CliArgs @('--top-files', '2', '--bytes', '--no-color', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "`n" | Where-Object { $_ })
            $lines[0].TrimEnd("`r").EndsWith("`t$SizexTopRoot") -and
                $r.StdOut -match '排序指标：bytes' -and $r.StdOut.Contains("bytes`tallocated_bytes`tpath") -and
                $r.StdOut -match '8192' -and $r.StdOut -notmatch "`e" -and $r.StdErr -eq ''
        }

    Invoke-Case -Name '--top-files quiet 只留旧顶层汇总' -Exe $Sizex -Expect 0 `
        -CliArgs @('--top-files', '2', '--max-depth', '2', '--bytes', '--quiet', '--verbose', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $r.StdOut.TrimEnd() -eq "8256`t$SizexTopRoot" -and $r.StdErr -eq ''
        }

    Invoke-Case -Name '--top-files JSON quiet 仍保留模型且子目录省略榜单' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '2', '--max-depth', '2', '--quiet', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.top_files.entries.Count -eq 2 -and $p.children.Count -gt 0 -and
                @($p.children | Where-Object { $_.PSObject.Properties.Name -contains 'top_files' }).Count -eq 0
        }

    Invoke-Case -Name '--top-files 空目录返回空数组' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '1', $SizexTopEmpty) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -and $o.result.paths[0].top_files.entries.Count -eq 0 -and $r.StdOut -match '"entries": \[\]'
        }

    Invoke-Case -Name '--top-files 顶层普通文件' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', '--top-files', '1', $SizexTopSmall) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.bytes -eq 64 -and $p.top_files.entries.Count -eq 1 -and $p.top_files.entries[0].path -eq $SizexTopSmall
        }

    Invoke-Case -Name '未启用榜单 JSON 字段完全省略' -Exe $Sizex -Expect 0 `
        -CliArgs @('--json', $SizexTopRoot) `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.paths[0]
            $p.bytes -eq 8256 -and $p.PSObject.Properties.Name -notcontains 'top_files'
        }

    foreach ($invalidTop in @('0', '-1', '10001', '999999999999999999999999999999')) {
        Invoke-Case -Name "--top-files 范围外 $invalidTop" -Exe $Sizex -Expect 3 `
            -CliArgs @('--json', '--top-files', $invalidTop, '-') `
            -RequiresPath $Sizex -SkipReason $SizexSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                -not $o.ok -and $o.error.code -eq 'invalid_input' -and $null -eq $o.result
            }
    }
    Invoke-Case -Name '--top-files 缺值' -Exe $Sizex -Expect 2 `
        -CliArgs @('--top-files') -RequiresPath $Sizex -SkipReason $SizexSkipReason
    Invoke-Case -Name '--top-files 非整数' -Exe $Sizex -Expect 2 `
        -CliArgs @('--json', '--top-files', '1.5', '-') -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $o.error.code -eq 'usage_error'
        }
    Invoke-Case -Name '--top-by 缺少 top-files' -Exe $Sizex -Expect 2 `
        -CliArgs @('--json', '--top-by', 'bytes', '-') -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $o.error.code -eq 'usage_error'
        }
    Invoke-Case -Name '--top-by 未知指标' -Exe $Sizex -Expect 3 `
        -CliArgs @('--json', '--top-files', '1', '--top-by', 'size', '-') `
        -RequiresPath $Sizex -SkipReason $SizexSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not $o.ok -and $o.error.code -eq 'invalid_input'
        }

    # 只删除本段明确创建的普通文件和空目录；未知额外内容使空目录删除失败并保留。
    foreach ($createdFile in @($SizexTopLarge, $SizexTopSmall, $SizexTopZero)) {
        [IO.File]::Delete($createdFile)
    }
    foreach ($createdDir in @($SizexTopDeep, (Join-Path $SizexTopRoot 'sub'), $SizexTopEmpty, $SizexTopRoot)) {
        [IO.Directory]::Delete($createdDir, $false)
    }
    if ($SizexHlReady) {
        [IO.File]::Delete($SizexHlLink)
        [IO.File]::Delete((Join-Path $SizexHlRoot 'a.txt'))
        [IO.Directory]::Delete($SizexHlRoot, $false)
    }
}

# ---------------------------------------------------------------- timex 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 timex 用例，不改其他工具。
# Windows 上 echo 是 cmd 内建，UseShellExecute=false 找不到 echo.exe；与 Timex.Tests Fixtures.Echo 同构。
# 被计时命令 stdout 继承 timex 句柄，故 --json 从首个 '{' 起解析 envelope。
# v0.4.1：单段超大与累计溢出的 --timeout 在启动命令前失败，stdout 即 envelope。
# v0.5.1：--min-time/--max-runs 成对自动采样；未开启时 JSON 不写 sampling。

if ($needTimex) {
    Write-Section 'timex'

    $timexEcho = if ($IsWindows) { @('--', 'cmd', '/c', 'echo', 'hello') } else { @('--', 'echo', 'hello') }

    Invoke-Case -Name '--version 输出' -Exe $Timex -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'timex 0.6.0' }

    Invoke-Case -Name '单次 -- echo' -Exe $Timex -Expect 0 `
        -CliArgs $timexEcho `
        -Validate { param($r) $r.StdOut -match 'Duration:' -and $r.StdOut -match 'Exit code:' }

    Invoke-Case -Name '--json envelope' -Exe $Timex -Expect 0 `
        -CliArgs (@('--json') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'timex' -and $o.version -eq '0.6.0' -and
                $o.command -eq 'timex' -and $null -eq $o.error -and
                $o.result.runs -eq 1 -and @($o.result.timings).Count -eq 1 -and
                ($o.result.PSObject.Properties.Name -notcontains 'sampling')
        }

    Invoke-Case -Name '自动采样达到轮次上限' -Exe $Timex -Expect 0 `
        -CliArgs (@('--json', '--min-time', '30m', '--max-runs', '2') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.runs -eq 2 -and
                $o.result.sampling.max_runs -eq 2 -and
                $o.result.sampling.stop_reason -eq 'max_runs' -and
                $o.result.sampling.target_met -eq $false
        }

    Invoke-Case -Name '采样选项缺项' -Exe $Timex -Expect 2 `
        -CliArgs (@('--min-time', '1s') + $timexEcho) `
        -Validate { param($r) $r.StdErr -match '必须同时指定' }

    Invoke-Case -Name '非法 --max-runs' -Exe $Timex -Expect 3 `
        -CliArgs (@('--json', '--min-time', '1s', '--max-runs', '0') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_max_runs' -and $null -eq $o.result
        }

    Invoke-Case -Name '单段超大 duration' -Exe $Timex -Expect 3 `
        -CliArgs (@('--json', '--timeout', ('9' * 300 + 's')) + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '累计溢出 duration' -Exe $Timex -Expect 3 `
        -CliArgs (@('--json', '--timeout', '600000000000s600000000000s') + $timexEcho) `
        -Validate { param($r)
            $start = $r.StdOut.IndexOf('{')
            if ($start -lt 0) { return $false }
            $o = $r.StdOut.Substring($start) | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }
}

# ---------------------------------------------------------------- jsoncheck 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 jsoncheck 最小用例，不改已发布工具行为。

if ($needJsoncheck) {
    Write-Section 'jsoncheck'

    $jsonObject = Join-Path $JsonDir 'valid-object.json'
    $jsonInvalid = Join-Path $JsonDir 'invalid-syntax.json'
    $jsonUnicode = Join-Path $JsonDir 'unicode.json'
    $jsonCompact = Join-Path $JsonDir 'compact.json'
    $jsonDup = Join-Path $JsonDir 'duplicate-keys.json'

    Invoke-Case -Name '--version 输出' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'jsoncheck 0.8.0' }

    Invoke-Case -Name '合法对象文件' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @($jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut -match 'valid' -and $r.StdOut -match 'root_kind  object' }

    Invoke-Case -Name '--json envelope' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'jsoncheck' -and $o.version -eq '0.8.0' -and
                $o.command -eq 'jsoncheck' -and $null -eq $o.error -and
                $o.result.valid -eq $true -and $o.result.root_kind -eq 'object'
        }

    Invoke-Case -Name 'stdin --json -' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', '-') `
        -StdIn @('{"ok":true}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.source -eq '-' -and $o.result.valid -eq $true
        }

    Invoke-Case -Name '非法 JSON（结果为否）' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @($jsonInvalid) `
        -RequiresPath $jsonInvalid `
        -Validate { param($r) $r.StdOut -match 'invalid' }

    Invoke-Case -Name 'Unicode 键值' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @($jsonUnicode) `
        -RequiresPath $jsonUnicode `
        -Validate { param($r) $r.StdOut -match 'valid' }

    Invoke-Case -Name '--pretty 只读美化' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--pretty', $jsonCompact) `
        -RequiresPath $jsonCompact `
        -Validate { param($r)
            $r.StdOut -match '"name": "xutils"' -and $r.StdOut -notmatch 'valid' -and $r.StdOut -notmatch "`r"
        }

    Invoke-Case -Name '--duplicate-keys 发现重复' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--duplicate-keys', $jsonDup) `
        -RequiresPath $jsonDup `
        -Validate { param($r) $r.StdOut -match 'invalid' -and $r.StdOut -match 'duplicate object key' }

    Invoke-Case -Name '--duplicate-keys 无重复' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--duplicate-keys', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut -match 'valid' }

    Invoke-Case -Name '两份合法 JSON' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @($jsonObject, $jsonUnicode) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            ($r.StdOut -split "`n" | Where-Object { $_.Trim() -ne '' }).Count -eq 2 -and
                $r.StdOut -match 'valid' -and $r.StdOut -notmatch '(?m)^invalid'
        }

    Invoke-Case -Name '一份非法最终 1' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @($jsonObject, $jsonInvalid) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $r.StdOut -match 'valid' -and $r.StdOut -match 'invalid'
        }

    Invoke-Case -Name '文件不存在' -Exe $Jsoncheck -Expect 4 `
        -CliArgs @('no-such-jsoncheck-file.json')

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-Case -Name '--get JSON Pointer' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--get', '/a/b', '-') `
        -StdIn @('{"a":{"b":1}}') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '1' }

    Invoke-Case -Name '--get 引用重复成员失败' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--json', '--get', '/a', $jsonDup) `
        -RequiresPath $jsonDup `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $names = @($o.result.PSObject.Properties.Name)
            $o.ok -eq $false -and $o.version -eq '0.8.0' -and $o.error.code -eq 'ambiguous_pointer' -and
                $o.result.valid -eq $false -and $null -eq $o.result.line -and $null -eq $o.result.column -and
                $names -notcontains 'get' -and $o.result.message -match 'not unique' -and
                $o.result.message -notmatch '"a":'
        }

    Invoke-Case -Name '--get 未引用的重复键仍成功' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--get', '/ok', '-') `
        -StdIn @('{"a":1,"a":2,"ok":3}') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '3' }

    Invoke-Case -Name '--get 空 pointer 不拒绝内部重复键' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--get', '', $jsonDup) `
        -RequiresPath $jsonDup `
        -UseArgumentList `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '{"a":1,"a":2}' }

    Invoke-Case -Name '--expect-type 根类型相符' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--expect-type', 'object', '--json', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.8.0' -and $o.result.valid -eq $true -and
                $o.result.root_kind -eq 'object' -and $o.result.expected_type -eq 'object' -and
                $null -eq $o.error
        }

    Invoke-Case -Name '--expect-type 根类型不符' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--expect-type', 'array', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $r.StdOut -match 'invalid' -and $r.StdOut -match "expected root type 'array', found 'object'" -and
                $r.StdOut -notmatch 'line='
        }

    $sortedPretty = "{`n  `"a`": [`n    {`n      `"x`": 2,`n      `"y`": 1`n    },`n    2,`n    1`n  ],`n  `"b`": 1,`n  `"b`": 3`n}`n"
    Invoke-Case -Name '--pretty --sort-keys 人类轨' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--pretty', '--sort-keys', '-') `
        -StdIn @('{"b":1,"a":[{"y":1,"x":2},2,1],"b":3}') `
        -Validate { param($r) $r.StdOut -ceq $sortedPretty.TrimEnd("`n") }

    Invoke-Case -Name '--pretty --sort-keys --json 同源' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', '--pretty', '--sort-keys', '-') `
        -StdIn @('{"b":1,"a":[{"y":1,"x":2},2,1],"b":3}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.8.0' -and $o.result.pretty -ceq $sortedPretty
        }

    Invoke-Case -Name '--sort-keys 缺 --pretty（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--sort-keys', 'no-such-jsoncheck-file.json') `
        -Validate { param($r) $r.StdErr -match '--sort-keys requires --pretty' }

    Invoke-Case -Name '--pretty --sort-keys 多文件（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--pretty', '--sort-keys', $jsonObject, $jsonUnicode) `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut -eq '' }

    Invoke-Case -Name '--input-format jsonl 好坏记录' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--input-format', 'jsonl', '--json', '-') `
        -StdIn @('{"ok":true}', '{]') `
        -Validate { param($r)
            $rows = @($r.StdOut -split "`n" | Where-Object { $_.Trim() -ne '' })
            $rows.Count -eq 2 -and
                (($rows[0] | ConvertFrom-Json).result.record_line -eq 1) -and
                (($rows[0] | ConvertFrom-Json).result.valid -eq $true) -and
                (($rows[1] | ConvertFrom-Json).ok -eq $false) -and
                (($rows[1] | ConvertFrom-Json).error.code -eq 'invalid_json') -and
                (($rows[1] | ConvertFrom-Json).result.record_line -eq 2)
        }

    Invoke-Case -Name '--input-format jsonl --get' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--input-format', 'jsonl', '--get', '/ok', '-') `
        -StdIn @('{"ok":1}', '{"ok":2}') `
        -Validate { param($r) ($r.StdOut -replace "`r", '').TrimEnd("`n") -eq "1`n2" }

    Invoke-Case -Name '--input-format jsonl 与 --pretty（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--input-format', 'jsonl', '--pretty', 'no-such-jsoncheck-file.json') `
        -Validate { param($r) $r.StdErr -match 'jsonl' -and $r.StdOut -eq '' }
}

# ---------------------------------------------------------------- gitrecent 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只改 gitrecent 用例。
# 不造 samples git 仓（幂等 wipe 不适合 .git）。行为验证用自建临时仓库，
# 提交身份只通过 git -c 传入，不写 git config。

if ($needGitrecent) {
    Write-Section 'gitrecent'

    $gitrecentRepo = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-' + [guid]::NewGuid().ToString('N'))
    $gitrecentHooks = Join-Path $gitrecentRepo '.empty-hooks'
    $gitrecentTemplate = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-template-' + [guid]::NewGuid().ToString('N'))
    $gitrecentConfig = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-gitconfig-' + [guid]::NewGuid().ToString('N'))
    $gitrecentHome = Join-Path ([System.IO.Path]::GetTempPath()) ('gitrecent-smoke-home-' + [guid]::NewGuid().ToString('N'))
    $gitrecentEnvNames = @(
        'GIT_CONFIG_GLOBAL', 'GIT_CONFIG_NOSYSTEM', 'GIT_CONFIG_SYSTEM',
        'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE', 'GIT_NAMESPACE', 'GIT_CONFIG_COUNT',
        'GIT_AUTHOR_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_AUTHOR_DATE',
        'GIT_COMMITTER_NAME', 'GIT_COMMITTER_EMAIL', 'GIT_COMMITTER_DATE',
        'GIT_TEMPLATE_DIR', 'GIT_COMMON_DIR', 'GIT_OBJECT_DIRECTORY',
        'GIT_ALTERNATE_OBJECT_DIRECTORIES', 'GIT_CEILING_DIRECTORIES',
        'HOME', 'XDG_CONFIG_HOME'
    )
    $gitrecentSavedEnv = @{}
    foreach ($name in $gitrecentEnvNames) {
        $gitrecentSavedEnv[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    try {
        New-Item -ItemType Directory -Path $gitrecentHooks -Force | Out-Null
        New-Item -ItemType Directory -Path $gitrecentTemplate -Force | Out-Null
        New-Item -ItemType Directory -Path $gitrecentHome -Force | Out-Null
        [System.IO.File]::WriteAllText($gitrecentConfig, '')
        foreach ($name in $gitrecentEnvNames) {
            Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
        }
        $env:GIT_CONFIG_GLOBAL = $gitrecentConfig
        $env:GIT_CONFIG_NOSYSTEM = '1'
        $env:GIT_CONFIG_SYSTEM = $gitrecentConfig
        $env:HOME = $gitrecentHome
        $env:XDG_CONFIG_HOME = $gitrecentHome
        $gitrecentUtf8 = [System.Text.UTF8Encoding]::new($false)

        function Invoke-GitRecentGit {
            param([Parameter(Mandatory)][string[]] $GitArgs)
            $gitOut = & git -C $gitrecentRepo -c "core.hooksPath=$gitrecentHooks" @GitArgs 2>&1
            if ($LASTEXITCODE -ne 0) {
                throw "gitrecent smoke 的临时仓库 git 失败（退出码 $LASTEXITCODE）：$($GitArgs -join ' ') $($gitOut -join ' ')"
            }
        }

        function Write-GitRecentFile {
            param([Parameter(Mandatory)][string] $Relative, [Parameter(Mandatory)][string] $Content)
            $path = Join-Path $gitrecentRepo ($Relative.Replace('/', [System.IO.Path]::DirectorySeparatorChar))
            $parent = Split-Path -Parent $path
            if ($parent) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            [System.IO.File]::WriteAllText($path, $Content, $gitrecentUtf8)
        }

        function Add-GitRecentCommit {
            param(
                [Parameter(Mandatory)][string] $Relative,
                [Parameter(Mandatory)][string] $Content,
                [Parameter(Mandatory)][string] $Message,
                [Parameter(Mandatory)][string] $Date)
            Write-GitRecentFile -Relative $Relative -Content $Content
            $stored = $Relative.Replace('/', [System.IO.Path]::DirectorySeparatorChar)
            Invoke-GitRecentGit @('add', '--', $stored)
            $env:GIT_AUTHOR_DATE = $Date
            $env:GIT_COMMITTER_DATE = $Date
            try {
                Invoke-GitRecentGit @(
                    '-c', 'user.name=Smoke',
                    '-c', 'user.email=smoke@example.com',
                    '-c', 'commit.gpgsign=false',
                    'commit', '-m', $Message)
            }
            finally {
                Remove-Item -LiteralPath 'Env:GIT_AUTHOR_DATE' -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath 'Env:GIT_COMMITTER_DATE' -ErrorAction SilentlyContinue
            }
        }

        Invoke-GitRecentGit @('init', '-b', 'master', "--template=$gitrecentTemplate")
        Add-GitRecentCommit -Relative 'README.md' -Content "hello`n" -Message 'init readme' -Date '2024-01-01T10:00:00+08:00'
        Add-GitRecentCommit -Relative 'src/App.cs' -Content "class App {}`n" -Message 'add source' -Date '2024-01-01T23:00:00+08:00'
        Add-GitRecentCommit -Relative 'docs/guide.md' -Content "guide`n" -Message 'add guide' -Date '2024-01-03T08:00:00+08:00'
        Invoke-GitRecentGit @('branch', 'base', 'HEAD~2')

        Invoke-Case -Name '--version 输出' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--version') `
            -Validate { param($r) $r.StdOut.TrimEnd() -eq 'gitrecent 0.7.0' }

        Invoke-Case -Name '仓库根摘要' -Exe $Gitrecent -Expect 0 `
            -CliArgs @($gitrecentRepo) `
            -Validate { param($r) $r.StdOut -match 'commits' -and $r.StdOut -match 'authors' -and $r.StdOut -match 'files' }

        Invoke-Case -Name '--json envelope' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.tool -eq 'gitrecent' -and $o.version -eq '0.7.0' -and
                    $o.command -eq 'gitrecent' -and $null -eq $o.error -and
                    $o.result.commit_count -ge 1 -and [int]$o.result.limit -eq 10 -and
                    $null -eq $o.result.PSObject.Properties['extensions'] -and
                    $null -eq $o.result.PSObject.Properties['heatmap'] -and
                    $null -eq $o.result.PSObject.Properties['range']
            }

        Invoke-Case -Name '路径不存在' -Exe $Gitrecent -Expect 4 `
            -CliArgs @('no-such-gitrecent-repo-dir')

        Invoke-Case -Name '未知 flag（用法错误）' -Exe $Gitrecent -Expect 2 `
            -CliArgs @('--no-such-flag')

        Invoke-Case -Name '--since 时间串' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--since', '2023-01-01', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.since -eq '2023-01-01' -and [int]$o.result.commit_count -eq 3
            }

        Invoke-Case -Name '--first-parent' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--first-parent', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.first_parent -eq $true -and $o.result.commit_count -ge 1
            }

        Invoke-Case -Name '--group directory' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--group', 'directory', '--limit', '5', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.7.0' -and
                    $o.result.group -eq 'directory' -and
                    $null -ne $o.result.groups -and $o.result.groups.Count -ge 1 -and
                    $o.result.groups[0].name -and $o.result.groups[0].files -ge 1 -and
                    $o.result.groups[0].commits -ge 1 -and
                    $o.result.commit_count -le 5
            }

        Invoke-Case -Name '--extensions 过滤' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--extensions', 'CS,.cs', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $files = @($o.result.files)
                @($o.result.extensions) -join ',' -eq '.cs' -and
                    $o.ok -eq $true -and $o.version -eq '0.7.0' -and
                    $o.result.commit_count -eq 1 -and
                    $files.Count -eq 1 -and $files[0].path -eq 'src/App.cs' -and
                    $o.result.commits[0].subject -eq 'add source'
            }

        Invoke-Case -Name '--extensions 非法' -Exe $Gitrecent -Expect 3 `
            -CliArgs @('--json', '--extensions', '*.cs', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.error.code -eq 'invalid_extensions'
            }

        Invoke-Case -Name '--extensions 缺值' -Exe $Gitrecent -Expect 2 `
            -CliArgs @('--extensions')

        Invoke-Case -Name '--heatmap 按日计数' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--heatmap', '--json', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $days = @($o.result.heatmap)
                $sum = 0
                foreach ($d in $days) { $sum += [int]$d.commits }
                $r.Exit -eq 0 -and $o.ok -eq $true -and $o.version -eq '0.7.0' -and
                    $days.Count -eq 2 -and
                    $days[0].date -eq '2024-01-01' -and [int]$days[0].commits -eq 2 -and
                    $days[1].date -eq '2024-01-03' -and [int]$days[1].commits -eq 1 -and
                    $sum -eq [int]$o.result.commit_count -and
                    $null -eq $o.result.PSObject.Properties['extensions']
            }

        Invoke-Case -Name '--heatmap 人类轨' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--heatmap', '--no-color', $gitrecentRepo) `
            -Validate { param($r)
                $r.Exit -eq 0 -and $r.StdOut -match '(?m)^heatmap$' -and
                    $r.StdOut -match '2024-01-01  2' -and $r.StdOut -match '2024-01-03  1' -and
                    $r.StdOut -notmatch '2024-01-02'
            }

        Invoke-Case -Name '--heatmap quiet 仍只列文件' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('-q', '--heatmap', $gitrecentRepo) `
            -Validate { param($r)
                $r.Exit -eq 0 -and $r.StdOut -notmatch 'heatmap' -and $r.StdOut -match 'src/App.cs'
            }

        Invoke-Case -Name '--group heatmap 仍非法' -Exe $Gitrecent -Expect 3 `
            -CliArgs @('--json', '--group', 'heatmap', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 3 -and $o.ok -eq $false -and $o.error.code -eq 'invalid_group'
            }

        Invoke-Case -Name '--range base..master 完整范围' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--json', '--range', 'base..master', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 0 -and $o.ok -eq $true -and $null -eq $o.result.limit -and
                    [int]$o.result.commit_count -eq 2 -and
                    $o.result.range.expression -eq 'base..master' -and
                    $o.result.range.truncated -eq $false -and
                    $o.result.range.from_sha -and $o.result.range.to_sha -and
                    $o.result.head -ne $o.result.range.from_sha
            }

        Invoke-Case -Name '--range 同端点为空' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('--json', '--range', 'base..base', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 0 -and $o.ok -eq $true -and [int]$o.result.commit_count -eq 0
            }

        Invoke-Case -Name '--range 三点非法' -Exe $Gitrecent -Expect 3 `
            -CliArgs @('--json', '--range', 'base...master', $gitrecentRepo) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.Exit -eq 3 -and $o.ok -eq $false -and $o.error.code -eq 'invalid_range'
            }

        Invoke-Case -Name '--range quiet 仍只列文件' -Exe $Gitrecent -Expect 0 `
            -CliArgs @('-q', '--range', 'base..master', $gitrecentRepo) `
            -Validate { param($r)
                $r.Exit -eq 0 -and $r.StdOut -match 'src/App.cs' -and $r.StdOut -notmatch 'status'
            }
    }
    finally {
        foreach ($name in $gitrecentEnvNames) {
            $value = $gitrecentSavedEnv[$name]
            if ([string]::IsNullOrEmpty($value)) {
                Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
            }
            else {
                Set-Item -LiteralPath "Env:$name" -Value $value
            }
        }
        foreach ($path in @($gitrecentRepo, $gitrecentTemplate, $gitrecentHome)) {
            if (Test-Path -LiteralPath $path) {
                Get-ChildItem -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue |
                    ForEach-Object { $_.Attributes = 'Normal' }
                Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        if (Test-Path -LiteralPath $gitrecentConfig) {
            Remove-Item -LiteralPath $gitrecentConfig -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- linex 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 linex 最小用例，不改已发布工具行为。

if ($needLinex) {
    Write-Section 'linex'

    $linexMain = Join-Path $Tree 'src\main.cpp'

    Invoke-Case -Name '--version 输出' -Exe $Linex -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'linex 0.6.0' }

    Invoke-Case -Name '单文件行统计' -Exe $Linex -Expect 0 `
        -CliArgs @($linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r) $r.StdOut -match 'files\s+1' -and $r.StdOut -match 'lines\s+1' -and $r.StdOut -match 'nonempty\s+1' }

    Invoke-Case -Name '--json envelope' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'linex' -and $o.version -eq '0.6.0' -and
                $o.command -eq 'linex' -and $null -eq $o.error -and
                $o.result.files -eq 1 -and $o.result.lines -eq 1
        }

    Invoke-Case -Name '目录扩展名过滤' -Exe $Linex -Expect 0 `
        -CliArgs @('--extensions', 'md', '--json', $Tree) `
        -RequiresPath $Tree `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files -ge 2 -and $o.result.lines -ge 2
        }

    Invoke-Case -Name 'stdin --json -' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', '-') `
        -StdIn @('hello') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files -eq 1 -and $o.result.lines -eq 1 -and
                $o.result.items[0].path -eq '-'
        }

    Invoke-Case -Name '路径不存在' -Exe $Linex -Expect 4 `
        -CliArgs @('no-such-linex-file.txt')

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Linex -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-Case -Name '--longer-than 列出超长行' -Exe $Linex -Expect 0 `
        -CliArgs @('--longer-than', '10', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r) $r.StdOut -match 'main\.cpp:1\s+24' }

    Invoke-Case -Name '--longer-than --json hits' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', '--longer-than', '10', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hits = @($o.result.hits)
            $o.ok -eq $true -and $o.version -eq '0.6.0' -and
                $o.result.longer_than -eq 10 -and $hits.Count -eq 1 -and
                $hits[0].line -eq 1 -and $hits[0].length -eq 24
        }

    Invoke-Case -Name '--histogram 四桶人类轨' -Exe $Linex -Expect 0 `
        -CliArgs @('--histogram', '--no-color', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $r.StdOut -match '0-40\s+1' -and $r.StdOut -match '41-80\s+0' -and
                $r.StdOut -match '81-120\s+0' -and $r.StdOut -match '121\+\s+0'
        }

    Invoke-Case -Name '--histogram --json histogram' -Exe $Linex -Expect 0 `
        -CliArgs @('--json', '--histogram', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $h = $o.result.histogram
            $o.ok -eq $true -and $o.version -eq '0.6.0' -and
                $h.'0-40' -eq 1 -and $h.'41-80' -eq 0 -and
                $h.'81-120' -eq 0 -and $h.'121+' -eq 0 -and
                $o.result.lines -eq 1 -and
                $null -eq $o.result.PSObject.Properties['longer_than']
        }

    Invoke-Case -Name '--text-metrics 字节标量空白分词' -Exe $Linex -Expect 0 `
        -CliArgs @('--text-metrics', '--no-color', $linexMain) `
        -RequiresPath $linexMain `
        -Validate { param($r)
            $r.StdOut -match 'lines\s+1' -and $r.StdOut -match 'longest\s+24' -and
                $r.StdOut -match 'bytes\s+25' -and $r.StdOut -match 'scalars\s+25' -and
                $r.StdOut -match 'words\s+6'
        }

    Invoke-Case -Name '--text-metrics 与投影互斥' -Exe $Linex -Expect 2 `
        -CliArgs @('--text-metrics', '--histogram', 'no-such-linex-metrics.txt') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name 'completion bash 静态脚本' -Exe $Linex -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -Validate { param($r)
            $r.StdOut -match '_linex_complete' -and $r.StdOut -match 'complete -F' -and
                $r.StdOut -notmatch "`r"
        }

    Invoke-Case -Name 'completion 缺少 shell' -Exe $Linex -Expect 2 `
        -CliArgs @('completion') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name 'man 静态手册' -Exe $Linex -Expect 0 `
        -CliArgs @('man') `
        -Validate { param($r) $r.StdOut -match 'USAGE' -and $r.StdOut -match '\.SH OPTIONS' }

    Invoke-Case -Name 'man 多余参数' -Exe $Linex -Expect 2 `
        -CliArgs @('man', 'extra') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name 'man 拒绝 --json' -Exe $Linex -Expect 2 `
        -CliArgs @('--json', 'man') `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) -and $r.StdErr -match 'json' }
}

# ---------------------------------------------------------------- diffline 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 diffline 最小用例，不改已发布工具行为。

if ($needDiffline) {
    Write-Section 'diffline'

    $difflineLeft = Join-Path $Tree 'src\main.cpp'
    $difflineRight = Join-Path $Tree 'docs\README.md'

    Invoke-Case -Name '--version 输出' -Exe $Diffline -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'diffline 0.6.0' }

    Invoke-Case -Name '同一文件相同' -Exe $Diffline -Expect 0 `
        -CliArgs @($difflineLeft, $difflineLeft) `
        -RequiresPath $difflineLeft `
        -Validate { param($r) $r.StdOut -match 'identical\s+true' -and $r.StdOut -match 'changed\s+0' }

    Invoke-Case -Name '--json 两文件有差异' -Exe $Diffline -Expect 1 `
        -CliArgs @('--json', $difflineLeft, $difflineRight) `
        -RequiresPath $difflineLeft `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.0' -and
                $o.command -eq 'diffline' -and $o.error.code -eq 'different' -and
                $o.result.identical -eq $false -and $o.result.changed -eq 1 -and
                $o.result.first_line -eq 1
        }

    Invoke-Case -Name '路径不存在' -Exe $Diffline -Expect 4 `
        -CliArgs @($difflineLeft, 'no-such-diffline-file.txt') `
        -RequiresPath $difflineLeft

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Diffline -Expect 2 `
        -CliArgs @('--no-such-flag')

    $difflineTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("diffline-smoke-" + [guid]::NewGuid().ToString('N'))
    try {
        [void](New-Item -ItemType Directory -Path $difflineTmp -Force)
        $difflinePad = Join-Path $difflineTmp 'pad.txt'
        $difflineBare = Join-Path $difflineTmp 'bare.txt'
        $utf8NoBom = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText($difflinePad, "  hello  ", $utf8NoBom)
        [System.IO.File]::WriteAllText($difflineBare, "hello", $utf8NoBom)
        $difflineUpper = Join-Path $difflineTmp 'upper.txt'
        $difflineLower = Join-Path $difflineTmp 'lower.txt'
        [System.IO.File]::WriteAllText($difflineUpper, "Hello", $utf8NoBom)
        [System.IO.File]::WriteAllText($difflineLower, "hello", $utf8NoBom)
        $difflineWide = Join-Path $difflineTmp 'wide.txt'
        $difflineNarrow = Join-Path $difflineTmp 'narrow.txt'
        [System.IO.File]::WriteAllText($difflineWide, "foo  bar", $utf8NoBom)
        [System.IO.File]::WriteAllText($difflineNarrow, "foo bar", $utf8NoBom)
        Invoke-Case -Name '缺省保留首尾空白' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflinePad, $difflineBare) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.version -eq '0.6.0' -and $o.error.code -eq 'different'
            }
        Invoke-Case -Name '--ignore-space 去首尾空白后相同' -Exe $Diffline -Expect 0 `
            -CliArgs @('--ignore-space', '--json', $difflinePad, $difflineBare) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.0' -and $o.result.identical -eq $true -and
                    @($o.result.PSObject.Properties.Name) -notcontains 'ignore_space'
            }
        Invoke-Case -Name '缺省区分大小写' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflineUpper, $difflineLower) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.version -eq '0.6.0' -and $o.error.code -eq 'different'
            }
        Invoke-Case -Name '--ignore-case 忽略大小写后相同' -Exe $Diffline -Expect 0 `
            -CliArgs @('--ignore-case', '--json', $difflineUpper, $difflineLower) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.0' -and $o.result.identical -eq $true -and
                    @($o.result.PSObject.Properties.Name) -notcontains 'ignore_case'
            }
        Invoke-Case -Name '缺省保留行内连续空白' -Exe $Diffline -Expect 1 `
            -CliArgs @('--json', $difflineWide, $difflineNarrow) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.version -eq '0.6.0' -and $o.error.code -eq 'different'
            }
        Invoke-Case -Name '--collapse-space 折叠行内空白后相同' -Exe $Diffline -Expect 0 `
            -CliArgs @('--collapse-space', '--json', $difflineWide, $difflineNarrow) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.0' -and $o.result.identical -eq $true -and
                    @($o.result.PSObject.Properties.Name) -notcontains 'collapse_space'
            }

        # 原始字节进 stdin。不用 PowerShell 文本管道，避免改编码或换行。
        function Invoke-DifflineBytes {
            param(
                [Parameter(Mandatory)][string] $Name,
                [Parameter(Mandatory)][AllowEmptyCollection()][string[]] $CliArgs,
                [byte[]] $StdinBytes,
                [switch] $HoldStdin,
                [Parameter(Mandatory)][int] $Expect,
                [scriptblock] $Validate
            )
            $commandLine = Format-CommandLine -Exe $Diffline -CliArgs $CliArgs
            $note = ''
            $stdout = ''
            $stderr = ''
            $actual = '-'
            $status = 'FAIL'
            $process = $null
            try {
                $psi = [System.Diagnostics.ProcessStartInfo]::new()
                $psi.FileName = $Diffline
                $psi.UseShellExecute = $false
                $psi.CreateNoWindow = $true
                $psi.RedirectStandardInput = $true
                $psi.RedirectStandardOutput = $true
                $psi.RedirectStandardError = $true
                foreach ($arg in $CliArgs) { [void]$psi.ArgumentList.Add($arg) }
                $process = [System.Diagnostics.Process]::Start($psi)
                if (-not $HoldStdin) {
                    if ($StdinBytes -and $StdinBytes.Length -gt 0) {
                        $process.StandardInput.BaseStream.Write($StdinBytes, 0, $StdinBytes.Length)
                        $process.StandardInput.BaseStream.Flush()
                    }
                    $process.StandardInput.Close()
                }
                $outTask = $process.StandardOutput.ReadToEndAsync()
                $errTask = $process.StandardError.ReadToEndAsync()
                $exited = $process.WaitForExit(5000)
                if (-not $exited) {
                    try { $process.Kill($true) } catch { }
                    $process.WaitForExit(5000) | Out-Null
                    $note = '超时，已终止自建进程'
                }
                else {
                    $actual = [string]$process.ExitCode
                    $stdout = $outTask.GetAwaiter().GetResult()
                    $stderr = $errTask.GetAwaiter().GetResult()
                    $status = if ([int]$actual -eq $Expect) { 'PASS' } else { 'FAIL' }
                    if ($status -eq 'PASS' -and $Validate) {
                        $context = [pscustomobject]@{ Exit = [int]$actual; StdOut = $stdout; StdErr = $stderr }
                        $ok = $false
                        try { $ok = [bool](& $Validate $context) }
                        catch { $ok = $false; $note = "输出校验异常：$($_.Exception.Message)" }
                        if (-not $ok) {
                            $status = 'FAIL'
                            if (-not $note) { $note = '退出码正确但 stdout 内容校验失败' }
                        }
                    }
                }
            }
            catch {
                $note = "启动失败：$($_.Exception.Message)"
            }
            finally {
                if ($process) {
                    if ($HoldStdin) {
                        try { $process.StandardInput.Close() } catch { }
                    }
                    if (-not $process.HasExited) {
                        try { $process.Kill($true) } catch { }
                        $process.WaitForExit(5000) | Out-Null
                    }
                    $process.Dispose()
                }
            }
            $summary = if ($stdout) { (($stdout -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1) }
            elseif ($stderr) { 'stderr: ' + (($stderr -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1) }
            else { '(无输出)' }
            $script:Results.Add([pscustomobject]@{
                Name = $Name; Command = $commandLine; Expected = [string]$Expect
                Actual = [string]$actual; Status = $status; Summary = [string]$summary
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }

        $difflinePeer = Join-Path $difflineTmp 'peer.txt'
        $sameBytes = [byte[]](0x68, 0x65, 0x6C, 0x6C, 0x6F, 0x0A)
        $diffBytes = [byte[]](0x77, 0x6F, 0x72, 0x6C, 0x64, 0x0A)
        [System.IO.File]::WriteAllBytes($difflinePeer, $sameBytes)
        Invoke-DifflineBytes -Name '左侧 stdin 与文件相同' -CliArgs @('--json', '-', $difflinePeer) -StdinBytes $sameBytes -Expect 0 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.6.0' -and $o.result.left -eq '-' -and
                $o.result.right -eq $difflinePeer -and $o.result.identical -eq $true -and $null -eq $o.error
        }
        Invoke-DifflineBytes -Name '右侧 stdin 与文件不同' -CliArgs @('--json', $difflinePeer, '-') -StdinBytes $diffBytes -Expect 1 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.version -eq '0.6.0' -and $o.result.right -eq '-' -and
                $o.result.left -eq $difflinePeer -and $o.error.code -eq 'different'
        }
        Invoke-DifflineBytes -Name '两个 - 在 stdin 打开时用法错误' -CliArgs @('--no-color', '-', '-') -HoldStdin -Expect 2 -Validate {
            param($r)
            $r.StdErr -match "at most one input may be '-'" -and [string]::IsNullOrEmpty($r.StdOut.Trim())
        }

        $difflineBad = Join-Path $difflineTmp 'bad-utf8.txt'
        [System.IO.File]::WriteAllBytes($difflineBad, [byte[]](0xFF))
        $difflineMissing = Join-Path $difflineTmp 'missing-right.txt'
        Invoke-Case -Name '坏左文件优先于缺失右文件' -Exe $Diffline -Expect 3 `
            -CliArgs @('--json', $difflineBad, $difflineMissing) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.0' -and
                    $o.command -eq 'diffline' -and $null -eq $o.result -and
                    $o.error.code -eq 'invalid_encoding' -and
                    $o.error.message -eq "invalid UTF-8 encoding: '$difflineBad'"
            }
        Invoke-DifflineBytes -Name '坏左文件在 stdin 仍打开时退出' -CliArgs @('--json', $difflineBad, '-') -HoldStdin -Expect 3 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.0' -and
                $o.command -eq 'diffline' -and $null -eq $o.result -and $o.error.code -eq 'invalid_encoding' -and
                $o.error.message -eq "invalid UTF-8 encoding: '$difflineBad'"
        }
        Invoke-DifflineBytes -Name '坏右文件在 stdin 仍打开时退出' -CliArgs @('--json', '-', $difflineBad) -HoldStdin -Expect 3 -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'diffline' -and $o.version -eq '0.6.0' -and
                $o.command -eq 'diffline' -and $null -eq $o.result -and $o.error.code -eq 'invalid_encoding' -and
                $o.error.message -eq "invalid UTF-8 encoding: '$difflineBad'"
        }
    }
    finally {
        if (Test-Path -LiteralPath $difflineTmp) {
            Remove-Item -LiteralPath $difflineTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- newerx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 newerx 最小用例，不改已发布工具行为。
# 与 diffline / kvx 抢本文件时后合并者 rebase。mtime 是 I/O：容差用例用临时文件设定 LastWriteTimeUtc。

if ($needNewerx) {
    Write-Section 'newerx'

    $newerxFirst = Join-Path $Tree 'src\main.cpp'
    $newerxSecond = Join-Path $Tree 'docs\README.md'

    Invoke-Case -Name '--version 输出' -Exe $Newerx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'newerx 0.5.0' }

    Invoke-Case -Name '同一文件 mtime 相同' -Exe $Newerx -Expect 1 `
        -CliArgs @($newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r) $r.StdOut -match 'newer\s+equal' }

    Invoke-Case -Name '--json 两文件比较形状' -Exe $Newerx -Expect @(0, 1) `
        -CliArgs @('--json', $newerxFirst, $newerxSecond) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.tool -eq 'newerx' -and $o.version -eq '0.5.0' -and
                $o.command -eq 'newerx' -and $null -ne $o.result -and
                $o.result.newer -in @('first', 'second', 'equal')
        }

    Invoke-Case -Name '路径不存在' -Exe $Newerx -Expect 4 `
        -CliArgs @($newerxFirst, 'no-such-newerx-file.txt') `
        -RequiresPath $newerxFirst

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Newerx -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-Case -Name '非法 duration' -Exe $Newerx -Expect 3 `
        -CliArgs @('--json', '--tolerance', 'notaduration', $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '单段超大 duration' -Exe $Newerx -Expect 3 `
        -CliArgs @('--json', '--tolerance', ('9' * 300 + 's'), $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '累计溢出 duration' -Exe $Newerx -Expect 3 `
        -CliArgs @('--json', '--tolerance', '600000000000s600000000000s', $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '同一文件加 --tolerance 1s' -Exe $Newerx -Expect 1 `
        -CliArgs @('--tolerance', '1s', $newerxFirst, $newerxFirst) `
        -RequiresPath $newerxFirst `
        -Validate { param($r) $r.StdOut -match 'newer\s+equal' }

    $newerxDirSrc = Join-Path $Tree 'src'
    $newerxDirDocs = Join-Path $Tree 'docs'
    Invoke-Case -Name '两目录比较节点 mtime' -Exe $Newerx -Expect @(0, 1) `
        -CliArgs @($newerxDirSrc, $newerxDirDocs) `
        -RequiresPath $newerxDirSrc `
        -Validate { param($r) $r.StdOut -match 'newer\s+(first|second|equal)' }

    $newerxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("newerx-smoke-" + [guid]::NewGuid().ToString('N'))
    try {
        [void](New-Item -ItemType Directory -Path $newerxTmp -Force)
        $newerxA = Join-Path $newerxTmp 'a.txt'
        $newerxB = Join-Path $newerxTmp 'b.txt'
        Set-Content -LiteralPath $newerxA -Value 'a' -Encoding utf8
        Set-Content -LiteralPath $newerxB -Value 'b' -Encoding utf8
        $baseUtc = [datetime]::new(2026, 9, 17, 5, 0, 0, [datetimekind]::Utc)
        [System.IO.File]::SetLastWriteTimeUtc($newerxB, $baseUtc)
        [System.IO.File]::SetLastWriteTimeUtc($newerxA, $baseUtc.AddMilliseconds(200))
        Invoke-Case -Name '200ms 间隔落入 --tolerance 1s' -Exe $Newerx -Expect 1 `
            -CliArgs @('--json', '--tolerance', '1s', $newerxA, $newerxB) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.result.newer -eq 'equal' -and $o.error.code -eq 'equal'
            }
    }
    finally {
        if (Test-Path -LiteralPath $newerxTmp) {
            Remove-Item -LiteralPath $newerxTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $newerxRec = Join-Path ([System.IO.Path]::GetTempPath()) ("newerx-rec-" + [guid]::NewGuid().ToString('N'))
    try {
        $newerxLeft = Join-Path $newerxRec 'left'
        $newerxRight = Join-Path $newerxRec 'right'
        $newerxNest = Join-Path $newerxLeft 'sub\nest'
        New-Item -ItemType Directory -Path $newerxNest -Force | Out-Null
        New-Item -ItemType Directory -Path $newerxRight -Force | Out-Null
        $newerxDeep = Join-Path $newerxNest 'winner.txt'
        $newerxOld = Join-Path $newerxLeft 'old.txt'
        Set-Content -LiteralPath $newerxDeep -Value 'new' -Encoding utf8
        Set-Content -LiteralPath $newerxOld -Value 'old' -Encoding utf8
        $newerxOldUtc = [datetime]::new(2026, 1, 1, 0, 0, 0, [datetimekind]::Utc)
        $newerxNewUtc = [datetime]::new(2026, 6, 1, 12, 0, 0, [datetimekind]::Utc)
        foreach ($newerxPath in @($newerxLeft, (Join-Path $newerxLeft 'sub'), $newerxNest, $newerxRight, $newerxOld)) {
            if ((Get-Item -LiteralPath $newerxPath).PSIsContainer) {
                [System.IO.Directory]::SetLastWriteTimeUtc($newerxPath, $newerxOldUtc)
            }
            else {
                [System.IO.File]::SetLastWriteTimeUtc($newerxPath, $newerxOldUtc)
            }
        }
        [System.IO.File]::SetLastWriteTimeUtc($newerxDeep, $newerxNewUtc)
        $newerxActual = [System.IO.File]::GetLastWriteTimeUtc($newerxDeep)
        $newerxMtimeText = $newerxActual.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffff'Z'", [cultureinfo]::InvariantCulture)
        $newerxEvidence = [System.IO.Path]::GetFullPath($newerxDeep)
        $newerxRightFull = [System.IO.Path]::GetFullPath($newerxRight)
        Invoke-Case -Name '--recursive 深层文件决定赢家与证据' -Exe $Newerx -Expect 0 `
            -CliArgs @('--json', '--recursive', $newerxLeft, $newerxRight) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                # ConvertFrom-Json 会把 ISO 时间收成 DateTime，再按契约格式化回 UTC 字符串比较。
                $gotMtime = $o.result.first_mtime
                if ($gotMtime -is [datetime]) {
                    $gotMtime = $gotMtime.ToUniversalTime().ToString(
                        "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffff'Z'",
                        [cultureinfo]::InvariantCulture)
                }
                $o.version -eq '0.5.0' -and $o.ok -eq $true -and $o.result.newer -eq 'first' -and
                    $gotMtime -eq $newerxMtimeText -and
                    $o.result.first_evidence_path -eq $newerxEvidence -and
                    $o.result.second_evidence_path -eq $newerxRightFull
            }
    }
    finally {
        if (Test-Path -LiteralPath $newerxRec) {
            Remove-Item -LiteralPath $newerxRec -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- envx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只改 envx。
# 无 --file 的查询在隔离子进程里跑：清空继承环境，只设置合成变量和 stub PATH，
# 可执行文件用绝对路径。不修改当前进程或用户环境，不用无参数 envx 枚举真实环境。
# 原有覆盖（列出、PATH、未设置、--target process、--file 夹具）保留，只换安全数据源。

function Invoke-EnvxIsolated {
    param(
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $Exe,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]] $CliArgs,
        [Parameter(Mandatory)][int] $Expect,
        [byte[]] $StdinBytes,
        [scriptblock] $Validate
    )

    $exeFull = [System.IO.Path]::GetFullPath($Exe)
    $commandLine = Format-CommandLine -Exe $exeFull -CliArgs $CliArgs
    $stub = $IsWindows ? 'X:\envx-smoke-stub' : '/envx-smoke-stub'
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $exeFull
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    # 替换整个环境块，不读写当前进程的环境变量。
    $start.Environment.Clear()
    $start.Environment['PATH'] = $stub
    $start.Environment['ENVX_SMOKE_PRESENT'] = 'synthetic-present'
    # Linux 私有运行时的框架依赖 apphost 需要启动根；只传入明确的引导路径，不继承宿主环境块。
    $runtimeRoot = $null
    if (-not $IsWindows -and (Test-Path -LiteralPath ([System.IO.Path]::ChangeExtension($exeFull, '.dll'))) -and $env:DOTNET_ROOT) {
        $runtimeRoot = $env:DOTNET_ROOT
        $start.Environment['DOTNET_ROOT'] = $runtimeRoot
    }
    foreach ($arg in @($CliArgs)) {
        $start.ArgumentList.Add([string]$arg)
    }

    $process = [System.Diagnostics.Process]::Start($start)
    if (-not $process) { throw "无法启动 $exeFull" }
    $stdout = ''
    $stderr = ''
    $actual = 124
    $note = ''
    try {
        try {
            if ($StdinBytes -and $StdinBytes.Length -gt 0) {
                $process.StandardInput.BaseStream.Write($StdinBytes, 0, $StdinBytes.Length)
                $process.StandardInput.BaseStream.Flush()
            }
            $process.StandardInput.Close()
        }
        catch [System.IO.IOException] {
            # 启动器提前失败时保留退出码与stderr，让该例正常记FAIL，不能因断管丢掉整份报告。
        }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $timeoutMs = 15000
        if (-not $process.WaitForExit($timeoutMs)) {
            try { $process.Kill($true) } catch { }
            $process.WaitForExit($timeoutMs)
            $actual = 124
            $stderr = 'envx 隔离子进程在期限内未退出'
        }
        elseif (-not [System.Threading.Tasks.Task]::WaitAll(@($stdoutTask, $stderrTask), $timeoutMs)) {
            try { $process.Kill($true) } catch { }
            $actual = 124
            $stderr = 'envx 隔离输出未在期限内排空'
        }
        else {
            $actual = $process.ExitCode
            $stdout = $stdoutTask.Result
            $stderr = $stderrTask.Result
        }
    }
    finally {
        $process.Dispose()
    }

    $stdout = $stdout -replace "`r`n", "`n"
    $status = if ($Expect -eq $actual) { 'PASS' } else { 'FAIL' }
    if ($status -eq 'PASS' -and $Validate) {
        $context = [pscustomobject]@{ Exit = $actual; StdOut = $stdout; StdErr = $stderr; StubPath = $stub; RuntimeRoot = $runtimeRoot }
        $ok = $false
        try { $ok = [bool](& $Validate $context) }
        catch { $ok = $false; $note = "输出校验异常：$($_.Exception.Message)" }
        if (-not $ok) {
            $status = 'FAIL'
            if (-not $note) { $note = '退出码正确但 stdout 内容校验失败' }
        }
    }

    $stdoutLines = @($stdout -split "`n")
    $firstOut = (@($stdoutLines) | Where-Object { $_ -and $_.ToString().Trim() } | Select-Object -First 1)
    $summary = if ($firstOut) { [string]$firstOut }
        elseif ($stderr) { 'stderr: ' + (($stderr -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1) }
        else { '(无输出)' }

    $script:Results.Add([pscustomobject]@{
        Name = $Name; Command = $commandLine; Expected = [string]$Expect
        Actual = [string]$actual; Status = $status; Summary = $summary
        Note = $note; StdOut = $stdout; StdErr = $stderr
    })
}

if ($needEnvx) {
    Write-Section 'envx'

    Invoke-Case -Name '--version 输出' -Exe $Envx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'envx 0.6.0' }

    Invoke-EnvxIsolated -Name '无参数列出' -Exe $Envx -Expect 0 -CliArgs @() -Validate {
        param($r)
        $expected = "ENVX_SMOKE_PRESENT=synthetic-present`nPATH=$($r.StubPath)`n"
        if ($r.RuntimeRoot) { $expected = "DOTNET_ROOT=$($r.RuntimeRoot)`n" + $expected }
        $r.StdOut -eq $expected
    }

    Invoke-EnvxIsolated -Name 'PATH 已设置' -Exe $Envx -Expect 0 -CliArgs @('PATH') -Validate {
        param($r)
        $r.StdOut -match 'exists\s+true' -and
            $r.StdOut -match ('(?m)^value\s+' + [regex]::Escape($r.StubPath) + '\s*$') -and
            $r.StdOut -notmatch 'synthetic-present'
    }

    Invoke-EnvxIsolated -Name '--json PATH 形状' -Exe $Envx -Expect 0 -CliArgs @('--json', 'PATH') -Validate {
        param($r)
        $o = $r.StdOut | ConvertFrom-Json
        $o.tool -eq 'envx' -and $o.version -eq '0.6.0' -and
            $o.command -eq 'envx' -and $o.ok -eq $true -and
            $o.result.exists -eq $true -and $o.result.value -eq $r.StubPath -and
            $o.result.target -eq 'process' -and $null -eq $o.result.file -and
            $o.result.name -eq 'PATH'
    }

    Invoke-EnvxIsolated -Name '变量未设置' -Exe $Envx -Expect 1 -CliArgs @('ENVX_SMOKE_NO_SUCH_VAR') -Validate {
        param($r)
        $r.StdOut -match 'exists\s+false' -and
            $r.StdOut -match 'ENVX_SMOKE_NO_SUCH_VAR' -and
            $r.StdOut -notmatch 'synthetic-present'
    }

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Envx -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-EnvxIsolated -Name '--target process PATH' -Exe $Envx -Expect 0 `
        -CliArgs @('--target', 'process', 'PATH') -Validate {
        param($r)
        $r.StdOut -match 'exists\s+true' -and
            $r.StdOut -match ('(?m)^value\s+' + [regex]::Escape($r.StubPath) + '\s*$')
    }

    Invoke-Case -Name '未知 target 退出 3' -Exe $Envx -Expect 3 `
        -CliArgs @('--target', 'no-such')

    $envxDotenv = Join-Path $EnvxDir '.env'
    Invoke-Case -Name '--file .env 列出' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', $envxDotenv) `
        -Validate { param($r) $r.StdOut -match '(?m)^FOO=bar' }

    Invoke-Case -Name '--file .env FOO 存在' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', $envxDotenv, 'FOO') `
        -Validate { param($r) $r.StdOut -match 'exists\s+true' }

    Invoke-Case -Name '--file .env 不存在键' -Exe $Envx -Expect 1 `
        -CliArgs @('--file', $envxDotenv, 'ENVX_SMOKE_NO_SUCH_KEY')

    Invoke-Case -Name '--file 缺文件退出 4' -Exe $Envx -Expect 4 `
        -CliArgs @('--file', (Join-Path $EnvxDir 'no-such.env'))

    Invoke-Case -Name '--file 与 --target 同现退出 2' -Exe $Envx -Expect 2 `
        -CliArgs @('--file', $envxDotenv, '--target', 'process', 'FOO')

    $envxStdin = [System.Text.UTF8Encoding]::new($false).GetBytes("FOO=synthetic-stdin`n")
    Invoke-EnvxIsolated -Name '--file - FOO 原始 stdin' -Exe $Envx -Expect 0 `
        -CliArgs @('--file', '-', 'FOO') -StdinBytes $envxStdin -Validate {
        param($r)
        $r.StdOut -match 'exists\s+true' -and
            $r.StdOut -match 'synthetic-stdin' -and
            $r.StdOut -notmatch 'synthetic-present'
    }
}

# ---------------------------------------------------------------- kvx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 kvx 最小用例，不改已发布工具行为。
# 读文件是 I/O：夹具由 samples/generate.ps1 生成。

if ($needKvx) {
    Write-Section 'kvx'

    $appEnv = Join-Path $KvDir 'app.env'
    $appIni = Join-Path $KvDir 'app.ini'
    $appToml = Join-Path $KvDir 'app.toml'
    $devEnv = Join-Path $KvDir 'dev.env'
    $prodEnv = Join-Path $KvDir 'prod.env'

    Invoke-Case -Name '--version 输出' -Exe $Kvx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'kvx 0.8.0' }

    Invoke-Case -Name 'inspect 列键且不打印值' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'inspect', $appEnv) `
        -Validate { param($r)
            $r.StdOut -match 'DB_HOST' -and $r.StdOut -match 'PASSWORD' -and
                $r.StdOut -notmatch 's3cret' -and $r.StdOut -notmatch 'localhost'
        }

    Invoke-Case -Name 'get DB_HOST' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'get', $appEnv, 'DB_HOST') `
        -Validate { param($r) $r.StdOut -match 'localhost' }

    Invoke-Case -Name '--json inspect 形状' -Exe $Kvx -Expect 0 `
        -CliArgs @('--json', 'inspect', $appEnv) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.tool -eq 'kvx' -and $o.version -eq '0.8.0' -and
                $o.command -eq 'inspect' -and $o.ok -eq $true -and
                $null -eq $o.error -and $o.result.count -ge 1
        }

    Invoke-Case -Name 'get INI section 限定名' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'get', $appIni, 'database.host') `
        -Validate { param($r)
            $r.StdOut -match 'localhost' -and $r.StdOut -match 'database.host'
        }

    Invoke-Case -Name 'inspect --format toml' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'inspect', '--format', 'toml', $appToml) `
        -Validate { param($r)
            $r.StdOut -match 'database.host' -and $r.StdOut -match 'database.port' -and
                $r.StdOut -notmatch 'localhost'
        }

    Invoke-Case -Name '缺文件（资源不存在）' -Exe $Kvx -Expect 4 `
        -CliArgs @('inspect', 'no-such-kvx-file.env')

    Invoke-Case -Name 'diff 有差异' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', 'diff', $devEnv, $prodEnv)

    # 合成数据。默认人类轨不打印值。StdIn 由冒烟脚本写入后关闭；保持打开的双 stdin 拒绝在测试里覆盖。
    Invoke-Case -Name 'diff 左侧 stdin' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', 'diff', '-', $prodEnv) `
        -StdIn @('DEBUG=true', 'DB_HOST=localhost') `
        -Validate { param($r)
            $r.StdOut -match 'DEBUG' -and $r.StdOut -notmatch 'localhost' -and
                $r.StdOut -notmatch 'prod-secret' -and $r.StdOut -notmatch 'db.prod'
        }

    Invoke-Case -Name 'diff 右侧 stdin' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', '-q', 'diff', $devEnv, '-') `
        -StdIn @('DB_HOST=db.prod.example') `
        -Validate { param($r)
            $r.StdOut -match '(?m)^-DEBUG' -and $r.StdOut -match '(?m)^~DB_HOST' -and
                $r.StdOut -notmatch 'localhost' -and $r.StdOut -notmatch 'db.prod'
        }

    Invoke-Case -Name 'diff 两侧 stdin 为用法错误' -Exe $Kvx -Expect 2 `
        -CliArgs @('--json', 'diff', '-', '-') `
        -StdIn @('A=1') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -eq 'diff' -and $null -eq $o.result -and $o.error.code -eq 'usage'
        }

    Invoke-Case -Name 'completion bash 静态脚本' -Exe $Kvx -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -Validate { param($r)
            $r.StdOut -match '_kvx_complete' -and $r.StdOut -match 'inspect' -and
                $r.StdOut -notmatch "`r"
        }

    Invoke-Case -Name 'man 含版本且无 CR' -Exe $Kvx -Expect 0 `
        -CliArgs @('man') `
        -Validate { param($r)
            $r.StdOut.StartsWith('.TH') -and $r.StdOut -match 'kvx 0.8.0' -and
                $r.StdOut -notmatch "`r"
        }

    # v0.6 --format auto：只按文件名后缀推断，不嗅探内容、不读 stdin。
    Invoke-Case -Name 'inspect --format auto 推断 .toml' -Exe $Kvx -Expect 0 `
        -CliArgs @('--no-color', 'inspect', '--format', 'auto', $appToml) `
        -Validate { param($r)
            $r.StdOut -match 'database.host' -and $r.StdOut -match 'database.enabled' -and
                $r.StdOut -notmatch 'localhost'
        }

    Invoke-Case -Name '--json get --format auto --section 推断 .ini' -Exe $Kvx -Expect 0 `
        -CliArgs @('--json', 'get', '--format', 'auto', '--section', 'database', $appIni, 'host') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.version -eq '0.8.0' -and $o.ok -eq $true -and
                $o.result.key -eq 'database.host' -and $o.result.value -eq 'localhost'
        }

    Invoke-Case -Name 'diff --format auto 同方言有差异' -Exe $Kvx -Expect 1 `
        -CliArgs @('--no-color', '-q', 'diff', '--format', 'auto', $devEnv, $prodEnv) `
        -Validate { param($r) $r.StdOut -match '(?m)^-DEBUG' -and $r.StdOut -notmatch 'prod-secret' }

    Invoke-Case -Name 'diff --format auto 混合方言为用法错误' -Exe $Kvx -Expect 2 `
        -CliArgs @('--json', 'diff', '--format', 'auto', $appToml, $appEnv) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'usage'
        }

    Invoke-Case -Name 'inspect --format auto 拒绝 stdin' -Exe $Kvx -Expect 2 `
        -CliArgs @('--json', 'inspect', '--format', 'auto', '-') `
        -StdIn @('A=1') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'usage'
        }

    # 后缀先于读取裁决：不建该文件，也应报 unsupported_format 而非 not_found。
    Invoke-Case -Name 'inspect --format auto 不支持的后缀' -Exe $Kvx -Expect 3 `
        -CliArgs @('--json', 'inspect', '--format', 'auto', (Join-Path $KvDir 'no-such-kvx.xml')) `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'unsupported_format'
        }

    $yamlRoot = [System.IO.Directory]::CreateTempSubdirectory('kvx-smoke-yaml-').FullName
    $yamlFile = Join-Path $yamlRoot 'app.YML'
    $yamlBad = Join-Path $yamlRoot 'bad.yaml'
    try {
        [System.IO.File]::WriteAllText($yamlFile, "database:`n  connection:`n    host: localhost`n    password: synthetic-yaml-secret`n")
        [System.IO.File]::WriteAllText($yamlBad, "password: synthetic-yaml-secret`nbad: [unsupported]`n")

        Invoke-Case -Name 'YAML inspect 不泄漏默认值' -Exe $Kvx -Expect 0 `
            -CliArgs @('--no-color', 'inspect', '--format', 'yaml', $yamlFile) `
            -Validate { param($r)
                $r.StdOut -match 'database.connection.host' -and
                    $r.StdOut -notmatch 'localhost|synthetic-yaml-secret'
            }

        Invoke-Case -Name 'YAML auto 推断 YML 与嵌套 section' -Exe $Kvx -Expect 0 `
            -CliArgs @('--json', 'get', '--format', 'auto', '--section', 'database.connection', $yamlFile, 'host') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.version -eq '0.8.0' -and $o.result.key -eq 'database.connection.host' -and
                    $o.result.section -eq 'database.connection' -and $o.result.value -eq 'localhost'
            }

        Invoke-Case -Name 'YAML diff 左侧 stdin 同映射' -Exe $Kvx -Expect 0 `
            -CliArgs @('--json', 'diff', '--format', 'yaml', '-', $yamlFile) `
            -StdIn @('database: { connection: { host: localhost, password: synthetic-yaml-secret } }') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.identical -eq $true
            }

        Invoke-Case -Name 'YAML JSON 原值' -Exe $Kvx -Expect 0 `
            -CliArgs @('--json', 'inspect', '--format', 'yaml', $yamlFile) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.result.entries[1].value -eq 'synthetic-yaml-secret' -and $o.result.count -eq 2
            }

        Invoke-Case -Name 'YAML 结构拒绝无部分结果与秘密' -Exe $Kvx -Expect 3 `
            -CliArgs @('--json', 'inspect', '--format', 'yaml', $yamlBad) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'invalid_line' -and
                    $r.StdOut -notmatch 'synthetic-yaml-secret'
            }
    }
    finally {
        [System.IO.File]::Delete($yamlFile)
        [System.IO.File]::Delete($yamlBad)
        [System.IO.Directory]::Delete($yamlRoot)
    }
}

# ---------------------------------------------------------------- gitwhy 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 gitwhy 用例。
# 用临时仓库，不读取本仓库源码。子进程不继承 GIT_DIR / 用户全局配置。

if ($needGitwhy) {
    Write-Section 'gitwhy'

    $gitwhyRepo = Join-Path ([System.IO.Path]::GetTempPath()) ('gitwhy-smoke-' + [guid]::NewGuid().ToString('N'))
    $gitwhyHome = Join-Path $gitwhyRepo '.home'
    $gitwhyTemplate = Join-Path $gitwhyRepo '.template'
    New-Item -ItemType Directory -Path $gitwhyHome, $gitwhyTemplate | Out-Null
    $gitwhyGlobal = Join-Path $gitwhyHome 'global.gitconfig'
    $gitwhySystem = Join-Path $gitwhyHome 'system.gitconfig'
    Set-Content -Path $gitwhyGlobal -Value '' -Encoding ascii
    Set-Content -Path $gitwhySystem -Value '' -Encoding ascii

    function Invoke-GitwhySmokeGit {
        param([Parameter(Mandatory)][string[]] $GitArgs, [string] $StdIn = '')
        $start = [System.Diagnostics.ProcessStartInfo]::new()
        $start.FileName = 'git'
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($name in @(
                'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE', 'GIT_OBJECT_DIRECTORY', 'GIT_NAMESPACE',
                'GIT_COMMON_DIR', 'GIT_CONFIG_COUNT', 'GIT_CONFIG_PARAMETERS', 'GIT_AUTHOR_NAME',
                'GIT_AUTHOR_EMAIL', 'GIT_AUTHOR_DATE', 'GIT_COMMITTER_NAME', 'GIT_COMMITTER_EMAIL',
                'GIT_COMMITTER_DATE', 'GIT_TEMPLATE_DIR', 'GIT_LITERAL_PATHSPECS')) {
            if ($start.Environment.ContainsKey($name)) { [void]$start.Environment.Remove($name) }
        }
        $start.Environment['HOME'] = $gitwhyHome
        $start.Environment['USERPROFILE'] = $gitwhyHome
        $start.Environment['GIT_CONFIG_NOSYSTEM'] = '1'
        $start.Environment['GIT_CONFIG_GLOBAL'] = $gitwhyGlobal
        $start.Environment['GIT_CONFIG_SYSTEM'] = $gitwhySystem
        $start.Environment['GIT_TEMPLATE_DIR'] = $gitwhyTemplate
        $start.Environment['GIT_AUTHOR_NAME'] = 'Smoke'
        $start.Environment['GIT_AUTHOR_EMAIL'] = 'smoke@example.com'
        $start.Environment['GIT_AUTHOR_DATE'] = '2020-01-01T00:00:00+00:00'
        $start.Environment['GIT_COMMITTER_NAME'] = 'Smoke'
        $start.Environment['GIT_COMMITTER_EMAIL'] = 'smoke@example.com'
        $start.Environment['GIT_COMMITTER_DATE'] = '2020-01-01T00:00:00+00:00'
        $start.ArgumentList.Add('-C')
        $start.ArgumentList.Add($gitwhyRepo)
        foreach ($arg in $GitArgs) { $start.ArgumentList.Add($arg) }
        $proc = [System.Diagnostics.Process]::Start($start)
        if (-not $proc) { throw '无法启动 git' }
        if ($StdIn) { $proc.StandardInput.Write($StdIn) }
        $proc.StandardInput.Close()
        $out = $proc.StandardOutput.ReadToEnd()
        $err = $proc.StandardError.ReadToEnd()
        $proc.WaitForExit()
        if ($proc.ExitCode -ne 0) { throw "git $($GitArgs -join ' ') failed ($($proc.ExitCode)): $err" }
        return $out
    }

    # PowerShell 把 $null 传给 SetEnvironmentVariable 会变成空字符串。空的 GIT_DIR 会让 git 拒绝工作树。
    function Set-GitwhySmokeEnv {
        param([Parameter(Mandatory)][string] $Name, [AllowNull()][string] $Value)
        if ([string]::IsNullOrEmpty($Value)) {
            Remove-Item -LiteralPath "Env:$Name" -ErrorAction SilentlyContinue
        }
        else {
            Set-Item -LiteralPath "Env:$Name" -Value $Value
        }
    }

    $gitwhyLeaks = @(
        'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE', 'GIT_OBJECT_DIRECTORY', 'GIT_NAMESPACE',
        'GIT_COMMON_DIR', 'GIT_CEILING_DIRECTORIES', 'GIT_CONFIG_COUNT', 'GIT_CONFIG_PARAMETERS',
        'GIT_CONFIG_GLOBAL', 'GIT_CONFIG_SYSTEM', 'GIT_CONFIG_NOSYSTEM', 'GIT_TEMPLATE_DIR',
        'GIT_AUTHOR_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_AUTHOR_DATE', 'GIT_COMMITTER_NAME',
        'GIT_COMMITTER_EMAIL', 'GIT_COMMITTER_DATE')
    for ($i = 0; $i -lt 8; $i++) {
        $gitwhyLeaks += "GIT_CONFIG_KEY_$i"
        $gitwhyLeaks += "GIT_CONFIG_VALUE_$i"
    }
    $gitwhySaved = @{}
    foreach ($name in $gitwhyLeaks) {
        $current = [Environment]::GetEnvironmentVariable($name)
        if ($null -ne $current) { $gitwhySaved[$name] = $current }
        Set-GitwhySmokeEnv -Name $name -Value $null
    }
    Set-GitwhySmokeEnv -Name 'GIT_CONFIG_NOSYSTEM' -Value '1'
    Set-GitwhySmokeEnv -Name 'GIT_CONFIG_GLOBAL' -Value $gitwhyGlobal
    Set-GitwhySmokeEnv -Name 'GIT_CONFIG_SYSTEM' -Value $gitwhySystem
    Set-GitwhySmokeEnv -Name 'GIT_TEMPLATE_DIR' -Value $gitwhyTemplate

    try {
        Invoke-GitwhySmokeGit -GitArgs @('init', '-b', 'master') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'user.name', 'Smoke') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'user.email', 'smoke@example.com') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'commit.gpgsign', 'false') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('config', 'core.autocrlf', 'false') | Out-Null
        $note = Join-Path $gitwhyRepo 'note.txt'
        Set-Content -Path $note -Value "alpha`n" -Encoding utf8NoBOM -NoNewline
        Invoke-GitwhySmokeGit -GitArgs @('add', '--', 'note.txt') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('commit', '-m', 'first note') | Out-Null
        $first = (Invoke-GitwhySmokeGit -GitArgs @('rev-parse', '--verify', '--end-of-options', 'HEAD^{commit}')).Trim()
        Set-Content -Path $note -Value "alpha`nbeta`n" -Encoding utf8NoBOM -NoNewline
        Invoke-GitwhySmokeGit -GitArgs @('add', '--', 'note.txt') | Out-Null
        Invoke-GitwhySmokeGit -GitArgs @('commit', '-m', 'second note') | Out-Null

        Invoke-Case -Name '--version 输出' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--version') `
            -Validate { param($r) $r.StdOut.TrimEnd() -eq 'gitwhy 0.6.0' }

        Invoke-Case -Name '临时文件最后变更' -Exe $Gitwhy -Expect 0 `
            -CliArgs @($note) `
            -Validate { param($r) $r.StdOut -match 'commit' -and $r.StdOut -match 'second note' -and $r.StdOut -notmatch 'alpha' }

        Invoke-Case -Name '--json envelope' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $hasRevision = $null -ne $o.result.PSObject.Properties['revision']
                $o.ok -eq $true -and $o.tool -eq 'gitwhy' -and $o.version -eq '0.6.0' -and
                    $o.command -eq 'gitwhy' -and $null -eq $o.error -and
                    $o.result.follow -eq $false -and $null -eq $o.result.line -and
                    $null -eq $o.result.history -and $null -eq $o.result.commits -and
                    -not $hasRevision -and $o.result.subject -eq 'second note' -and
                    $r.StdOut -notmatch 'alpha'
            }

        Invoke-Case -Name '--follow 临时路径' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--follow', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.0' -and $o.result.follow -eq $true -and
                    $null -eq $o.result.line -and $o.result.subject -eq 'second note'
            }

        Invoke-Case -Name '--line 1 临时路径' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--line', '1', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.0' -and $o.result.line -eq 1 -and
                    $o.result.follow -eq $false -and $o.result.subject -eq 'first note' -and
                    $r.StdOut -notmatch 'alpha'
            }

        Invoke-Case -Name '--history 2 临时路径' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--history', '2', '--json', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.0' -and $o.result.history -eq 2 -and
                    @($o.result.commits).Count -eq 2 -and
                    $o.result.sha -eq $o.result.commits[0].sha -and
                    $o.result.subject -eq 'second note'
            }

        Invoke-Case -Name '--lines 1:2 快照归属' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--json', '--lines', '1:2', $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.6.0' -and
                    $o.result.start_line -eq 1 -and $o.result.end_line -eq 2 -and
                    @($o.result.lines).Count -eq 2 -and
                    $o.result.lines[0].subject -eq 'first note' -and
                    $o.result.lines[1].subject -eq 'second note' -and
                    $null -eq $o.result.PSObject.Properties['author_name'] -and
                    $r.StdOut -notmatch 'alpha' -and $r.StdOut -notmatch 'beta'
            }

        Invoke-Case -Name '--revision 固定到第一次提交' -Exe $Gitwhy -Expect 0 `
            -CliArgs @('--json', '--revision', $first, $note) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.revision -eq $first -and
                    $o.result.subject -eq 'first note' -and $o.result.sha -eq $first
            }

        Invoke-Case -Name '--lines 越界' -Exe $Gitwhy -Expect 3 `
            -CliArgs @('--json', '--lines', '2:1', $note) `
            -Validate { param($r) ($r.StdOut | ConvertFrom-Json).error.code -eq 'invalid_lines' }

        Invoke-Case -Name '非 git 仓（资源不存在）' -Exe $Gitwhy -Expect 4 `
            -CliArgs @((Join-Path ([System.IO.Path]::GetTempPath()) 'gitwhy-smoke-no-such.txt'))

        Invoke-Case -Name '未知 flag（用法错误）' -Exe $Gitwhy -Expect 2 `
            -CliArgs @('--no-such-flag')
    }
    finally {
        foreach ($name in $gitwhyLeaks) {
            # 空值与不存在不同：GIT_CONFIG_VALUE_n允许空值，删除后恢复COUNT会让后续git报错。
            if ($gitwhySaved.ContainsKey($name)) {
                Set-Item -LiteralPath "Env:$name" -Value $gitwhySaved[$name]
            }
            else {
                Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
            }
        }
        if (Test-Path -LiteralPath $gitwhyRepo) {
            Remove-Item -LiteralPath $gitwhyRepo -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- runx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 runx 最小用例，不改已发布工具行为。
# 子进程是 I/O：用本机 dotnet --version（真实可执行文件，不是 shell 内建）。

if ($needRunx) {
    Write-Section 'runx'

    Invoke-Case -Name '--version 输出' -Exe $Runx -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'runx 0.7.1' }

    Invoke-Case -Name 'dotnet --version 报告' -Exe $Runx -Expect 0 `
        -CliArgs @('--', 'dotnet', '--version') `
        -Validate { param($r) $r.StdOut -match 'exit' -and $r.StdOut -match 'duration' -and $r.StdOut -match 'stdout' }

    Invoke-Case -Name '--json envelope' -Exe $Runx -Expect 0 `
        -CliArgs @('--json', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hasEnv = $null -ne $o.result.PSObject.Properties['env']
            $hasTail = $null -ne $o.result.PSObject.Properties['tail_bytes']
            $hasStdoutTail = $null -ne $o.result.PSObject.Properties['stdout_tail']
            $hasStderrTail = $null -ne $o.result.PSObject.Properties['stderr_tail']
            $o.ok -eq $true -and $o.tool -eq 'runx' -and $o.version -eq '0.7.1' -and
                $o.command -eq 'runx' -and $null -eq $o.error -and
                $o.result.exit_code -eq 0 -and $o.result.stdout_bytes -gt 0 -and
                -not $hasEnv -and -not $hasTail -and -not $hasStdoutTail -and -not $hasStderrTail
        }

    Invoke-Case -Name '--tail-bytes 尾段' -Exe $Runx -Expect 0 `
        -CliArgs @('--tail-bytes', '256', '--json', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $tail = $o.result.stdout_tail
            $o.ok -eq $true -and $o.version -eq '0.7.1' -and
                $o.result.tail_bytes -eq 256 -and $null -ne $tail -and
                $tail.bytes -gt 0 -and -not [string]::IsNullOrEmpty($tail.base64) -and
                -not [string]::IsNullOrEmpty($tail.text) -and
                $o.result.stdout_bytes -ge $tail.bytes -and
                $null -ne $o.result.stderr_tail
        }

    Invoke-Case -Name '--tee 转发到 stderr' -Exe $Runx -Expect 0 `
        -CliArgs @('--tee', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $r.StdOut -match 'exit' -and -not [string]::IsNullOrWhiteSpace($r.StdErr)
        }

    Invoke-Case -Name '--env --json 含 PATH 类键' -Exe $Runx -Expect 0 `
        -CliArgs @('--env', '--json', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $envObj = $o.result.env
            if ($null -eq $envObj) { return $false }
            $names = @($envObj.PSObject.Properties.Name)
            $hasPath = $false
            foreach ($n in $names) {
                if ([string]::Equals($n, 'PATH', [System.StringComparison]::OrdinalIgnoreCase)) { $hasPath = $true; break }
            }
            $o.ok -eq $true -and $o.version -eq '0.7.1' -and $names.Count -gt 0 -and $hasPath
        }

    Invoke-Case -Name '单段超大 --timeout' -Exe $Runx -Expect 3 `
        -CliArgs @('--json', '--timeout', ('9' * 300 + 's'), '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'runx' -and $o.version -eq '0.7.1' -and
                $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '累计溢出 --timeout' -Exe $Runx -Expect 3 `
        -CliArgs @('--json', '--timeout', '600000000000s600000000000s', '--', 'dotnet', '--version') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'runx' -and $o.version -eq '0.7.1' -and
                $o.error.code -eq 'invalid_duration' -and $null -eq $o.result
        }

    Invoke-Case -Name '缺少 --（用法错误）' -Exe $Runx -Expect 2 `
        -CliArgs @()

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Runx -Expect 2 `
        -CliArgs @('--no-such-flag')

    $runxRecord = Join-Path ([System.IO.Path]::GetTempPath()) ('runx-smoke-' + [guid]::NewGuid().ToString('n'))
    $runxBad = Join-Path ([System.IO.Path]::GetTempPath()) ('runx-smoke-bad-' + [guid]::NewGuid().ToString('n'))
    try {
        Invoke-Case -Name '--out 写入 run.json' -Exe $Runx -Expect 0 `
            -CliArgs @('--json', '--out', $runxRecord, '--', 'dotnet', '--version') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $recordPath = Join-Path $runxRecord 'run.json'
                if (-not (Test-Path -LiteralPath $recordPath)) { return $false }
                $file = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
                $hasRecordVersion = $null -ne $o.PSObject.Properties['record_version']
                $fileHasEnv = $null -ne $file.result.PSObject.Properties['env']
                -not $hasRecordVersion -and $o.command -eq 'runx' -and $o.version -eq '0.7.1' -and
                    $file.tool -eq 'runx' -and $file.record_version -eq 1 -and $file.command -eq 'runx' -and
                    -not $fileHasEnv -and $file.result.exit_code -eq 0 -and
                    $file.result.stdout_bytes -eq $o.result.stdout_bytes
            }

        Invoke-Case -Name 'show 往返' -Exe $Runx -Expect 0 `
            -CliArgs @('show', '--json', $runxRecord) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'show' -and $o.version -eq '0.7.1' -and
                    $null -eq $o.error -and $o.result.exit_code -eq 0 -and $o.result.stdout_bytes -gt 0 -and
                    $null -eq $o.PSObject.Properties['record_version']
            }

        Invoke-Case -Name 'output 字节预览' -Exe $Runx -Expect 0 `
            -CliArgs @('output', $runxRecord, '--offset', '0', '--limit', '1', '--json') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -and $o.command -eq 'output' -and $o.result.bytes -eq 1 -and $o.result.truncated
            }

        Invoke-Case -Name 'show 目录不存在' -Exe $Runx -Expect 4 `
            -CliArgs @('show', '--json', (Join-Path $runxRecord 'missing')) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'show' -and $o.error.code -eq 'record_not_found'
            }

        New-Item -ItemType Directory -Path $runxBad | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $runxBad 'run.json'), "{`n", [System.Text.UTF8Encoding]::new($false))
        Invoke-Case -Name 'show 损坏记录' -Exe $Runx -Expect 3 `
            -CliArgs @('show', '--json', $runxBad) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'show' -and $o.error.code -eq 'invalid_record'
            }
    }
    finally {
        if (Test-Path -LiteralPath $runxRecord) { Remove-Item -LiteralPath $runxRecord -Recurse -Force }
        if (Test-Path -LiteralPath $runxBad) { Remove-Item -LiteralPath $runxBad -Recurse -Force }
    }
}

# ---------------------------------------------------------------- retryx 用例

if ($needRetryx) {
    Write-Section 'retryx'

    $okCmd = if ($IsWindows) { @('cmd', '/C', 'exit', '0') } else { @('true') }
    $failCmd = if ($IsWindows) { @('cmd', '/C', 'exit', '1') } else { @('false') }

    Invoke-Case -Name '--version 输出' -Exe $Retryx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'retryx 0.4.0' }

    Invoke-Case -Name '--help 含示例' -Exe $Retryx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'retryx -- hostname' }

    Invoke-Case -Name '首次成功' -Exe $Retryx -Expect 0 `
        -CliArgs (@('--max-attempts', '2', '--') + $okCmd) `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '--json 耗尽透传退出码' -Exe $Retryx -Expect 1 `
        -CliArgs (@('--json', '--max-attempts', '2', '--delay', '10ms', '--') + $failCmd) `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'retryx' -and $o.command -eq 'retryx' -and
                $o.error.code -eq 'retries_exhausted' -and $o.result.attempts_used -eq 2
        }

    Invoke-Case -Name '缺少 --（用法错误）' -Exe $Retryx -Expect 2 `
        -CliArgs @('--max-attempts', '1', 'true') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '命令未找到' -Exe $Retryx -Expect 127 `
        -CliArgs @('--', 'nonexist-retryx-cmd-xyz') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '非法 duration（输入无效）' -Exe $Retryx -Expect 3 `
        -CliArgs @('--delay', 'notaduration', '--', 'true') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '--seed 未启用 jitter' -Exe $Retryx -Expect 2 `
        -CliArgs @('--seed', '1', '--max-attempts', '1', '--', 'nonexist-retryx-seed-cmd') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    Invoke-Case -Name '--seed 溢出' -Exe $Retryx -Expect 2 `
        -CliArgs @('--jitter', '--seed', '18446744073709551616', '--', 'nonexist-retryx-seed-cmd') `
        -RequiresPath $Retryx -SkipReason $RetryxSkipReason

    $helperName = if ($IsWindows) { 'retryx-helper.exe' } else { 'retryx-helper' }
    $helperOut = Join-Path $GoRoot "dist/$helperName"
    if ($Retryx -and (Test-Path -LiteralPath $Retryx) -and (Get-Command go -ErrorAction SilentlyContinue)) {
        Write-Note "构建：go -C `"$GoRoot`" build -o dist/$helperName ./internal/retryx/testdata/helper"
        go -C $GoRoot build -o "dist/$helperName" ./internal/retryx/testdata/helper 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "go build retryx-helper 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
            exit 1
        }
    }
    $script:RetryxSeedDelays = $null
    $seedArgs = @('--json', '--jitter', '--seed', '1', '--max-attempts', '3', '--delay', '10ms', '--backoff', 'exponential', '--max-delay', '50ms', '--', $helperOut, '-exit', '1')
    Invoke-Case -Name '固定种子计划延迟' -Exe $Retryx -Expect 1 `
        -CliArgs $seedArgs `
        -RequiresPath $helperOut -SkipReason $RetryxSkipReason `
        -Validate {
            param($r)
            $o = $r.StdOut | ConvertFrom-Json
            if ($o.version -ne '0.4.0' -or $null -eq $o.result) { return $false }
            if ($o.PSObject.Properties.Name -contains 'seed') { return $false }
            if ($o.result.PSObject.Properties.Name -contains 'seed') { return $false }
            $script:RetryxSeedDelays = @($o.result.history | ForEach-Object { [string]$_.delay_before_ms })
            return ($script:RetryxSeedDelays.Count -eq 3 -and $script:RetryxSeedDelays[0] -eq '0')
        }
    Invoke-Case -Name '相同种子计划延迟一致' -Exe $Retryx -Expect 1 `
        -CliArgs $seedArgs `
        -RequiresPath $helperOut -SkipReason $RetryxSkipReason `
        -Validate {
            param($r)
            if (-not $script:RetryxSeedDelays) { return $false }
            $o = $r.StdOut | ConvertFrom-Json
            $again = @($o.result.history | ForEach-Object { [string]$_.delay_before_ms })
            return (($again -join ',') -eq ($script:RetryxSeedDelays -join ','))
        }

    $treePidFile = Join-Path ([System.IO.Path]::GetTempPath()) ("retryx-tree-" + [guid]::NewGuid().ToString('n') + '.txt')
    try {
    Invoke-Case -Name '超时终止进程树（含孙子进程）' -Exe $Retryx -Expect 124 `
        -CliArgs @('-n', '1', '--timeout', '400ms', '--', $helperOut, '-spawn-hang', '-pidfile', $treePidFile) `
        -RequiresPath $helperOut -SkipReason $RetryxSkipReason `
        -Validate {
            param($r)
            Start-Sleep -Milliseconds 250
            if (-not (Test-Path -LiteralPath $treePidFile)) { return $false }
            $line = Get-Content -LiteralPath $treePidFile -TotalCount 1
            $fields = @($line -split '\s+' | Where-Object { $_ -ne '' })
            if ($fields.Count -lt 2) { return $false }
            $parentAlive = $null -ne (Get-Process -Id ([int]$fields[0]) -ErrorAction SilentlyContinue)
            $childAlive = $null -ne (Get-Process -Id ([int]$fields[1]) -ErrorAction SilentlyContinue)
            -not $parentAlive -and -not $childAlive
        }
    } finally {
        # 仅删除本例自建的原子 pidfile；不触碰其他进程或目录。
        Remove-Item -LiteralPath $treePidFile -Force -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- waitx 用例

if ($needWaitx) {
    Write-Section 'waitx'

    $missing = Join-Path $Fixtures 'no-such-waitx-file'

    Invoke-Case -Name '--version 输出' -Exe $Waitx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'waitx 0.10.1' }

    Invoke-Case -Name '--help 含示例' -Exe $Waitx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'waitx --once file \.' }

    Invoke-Case -Name '--once file . 就绪' -Exe $Waitx -Expect 0 `
        -CliArgs @('--once', 'file', '.') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'file' -and $r.StdOut -match 'ready' }

    Invoke-Case -Name '--json --once file .' -Exe $Waitx -Expect 0 `
        -CliArgs @('--json', '--once', 'file', '.') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'waitx' -and $o.command -eq 'waitx' -and
                $o.result.kind -eq 'file' -and $o.result.satisfied -eq $true
        }

    Invoke-Case -Name '--once tcp 关闭端口' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', 'tcp', '127.0.0.1:1') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '短超时缺文件' -Exe $Waitx -Expect 124 `
        -CliArgs @('--timeout', '50ms', '--interval', '10ms', 'file', $missing) `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    # Linux不保证设置TEMP；使用平台API和唯一名称，避免并行smoke共享文件。
    $ready = Join-Path ([System.IO.Path]::GetTempPath()) ("waitx-ready-" + [guid]::NewGuid().ToString('n') + '.txt')
    try {
        Set-Content -LiteralPath $ready -Value 'ok' -Encoding utf8
        Invoke-Case -Name '文件出现后执行命令' -Exe $Waitx -Expect 0 `
            -CliArgs @('--timeout', '5s', 'file', $ready, '--', 'hostname') `
            -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
            -Validate { param($r) -not [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        Remove-Item -LiteralPath $ready -Force -ErrorAction SilentlyContinue
    }

    Invoke-Case -Name '--invert --once 文件不存在' -Exe $Waitx -Expect 0 `
        -CliArgs @('--invert', '--once', 'file', $missing) `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'ready' }

    Invoke-Case -Name '--invert --once 文件存在' -Exe $Waitx -Expect 1 `
        -CliArgs @('--invert', '--once', 'file', '.') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '--once pid 不存在' -Exe $Waitx -Expect 0 `
        -CliArgs @('--once', 'pid', '999999') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'pid' -and $r.StdOut -match 'ready' }

    $waitxHttpListener = $null
    $waitxHttpPs = $null
    $waitxHttpAsync = $null
    $waitxHttpPort = 0
    if ($Waitx -and (Test-Path -LiteralPath $Waitx)) {
        foreach ($tryPort in (Get-Random -Minimum 18000 -Maximum 19000 -Count 8)) {
            $candidate = [System.Net.HttpListener]::new()
            $candidate.Prefixes.Add("http://127.0.0.1:$tryPort/")
            try {
                $candidate.Start()
                $waitxHttpListener = $candidate
                $waitxHttpPort = [int]$tryPort
                break
            }
            catch {
                try { $candidate.Close() } catch {}
            }
        }
    }
    if ($waitxHttpListener) {
        $waitxHttpPs = [powershell]::Create()
        [void]$waitxHttpPs.AddScript({
            param($l)
            while ($l.IsListening) {
                try {
                    $ctx = $l.GetContext()
                    $ctx.Response.StatusCode = 200
                    $ctx.Response.Close()
                }
                catch {
                    break
                }
            }
        }).AddArgument($waitxHttpListener)
        $waitxHttpAsync = $waitxHttpPs.BeginInvoke()
        try {
            Invoke-Case -Name '--once --method HEAD 本地 http' -Exe $Waitx -Expect 0 `
                -CliArgs @('--once', '--method', 'HEAD', 'http', "http://127.0.0.1:$waitxHttpPort/") `
                -RequiresPath $Waitx -SkipReason $WaitxSkipReason `
                -Validate { param($r) $r.StdOut -match 'http' -and $r.StdOut -match 'ready' }
        }
        finally {
            try { $waitxHttpListener.Stop() } catch {}
            try { $waitxHttpListener.Close() } catch {}
            if ($waitxHttpPs -and $waitxHttpAsync) {
                try { $waitxHttpPs.EndInvoke($waitxHttpAsync) } catch {}
            }
            if ($waitxHttpPs) { try { $waitxHttpPs.Dispose() } catch {} }
        }
    }
    else {
        Invoke-Case -Name '--once --method HEAD 本地 http' -Exe $Waitx -Expect 0 `
            -CliArgs @('--once', '--method', 'HEAD', 'http', 'http://127.0.0.1:1/') `
            -RequiresPath (Join-Path $Fixtures 'no-such-waitx-http-stub') `
            -SkipReason '本机 HttpListener 无法绑定环回地址，HEAD 用例跳过'
    }

    $unixMissing = Join-Path $Fixtures 'no-such-waitx.sock'
    $unixSkipReason = $null
    if ($Waitx -and (Test-Path -LiteralPath $Waitx)) {
        $null = & $Waitx --json --once unix $unixMissing 2>&1
        if ($LASTEXITCODE -eq 3) {
            $unixSkipReason = '本机不支持 AF_UNIX，unix --once 用例跳过'
        }
    }
    if ($unixSkipReason) {
        Invoke-Case -Name '--once unix 不存在路径' -Exe $Waitx -Expect 1 `
            -CliArgs @('--once', 'unix', $unixMissing) `
            -RequiresPath (Join-Path $Fixtures 'no-such-waitx-unix-stub') `
            -SkipReason $unixSkipReason
    }
    else {
        Invoke-Case -Name '--once unix 不存在路径' -Exe $Waitx -Expect 1 `
            -CliArgs @('--once', 'unix', $unixMissing) `
            -RequiresPath $Waitx -SkipReason $WaitxSkipReason
    }

    Invoke-Case -Name '--once name 不存在进程' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', 'name', 'no-such-waitx-proc-xyz') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '--once udp 关闭高位端口' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', '--timeout', '2s', 'udp', '127.0.0.1:59999') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason

    Invoke-Case -Name '--once --user http 关闭端口' -Exe $Waitx -Expect 1 `
        -CliArgs @('--once', '--user', 'waitx:secret', 'http', 'http://127.0.0.1:1/') `
        -RequiresPath $Waitx -SkipReason $WaitxSkipReason
}

# ---------------------------------------------------------------- portcheck 用例

if ($needPortcheck) {
    Write-Section 'portcheck'

    Invoke-Case -Name '--version 输出' -Exe $Portcheck -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'portcheck 0.4.1' }

    Invoke-Case -Name '--help 含示例' -Exe $Portcheck -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'portcheck 127\.0\.0\.1:1' -and $r.StdOut -match 'portcheck --udp 127\.0\.0\.1:1' -and $r.StdOut -match '\| portcheck -q -' -and $r.StdOut -match 'portcheck 127\.0\.0\.1:8080' -and $r.StdOut -match '\| portcheck -\r?\n' }

    Invoke-Case -Name '关闭端口 host:port' -Exe $Portcheck -Expect 1 `
        -CliArgs @('127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match 'closed' }

    Invoke-Case -Name '关闭端口 host port' -Exe $Portcheck -Expect 1 `
        -CliArgs @('127.0.0.1', '1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match 'closed' }

    Invoke-Case -Name '--json 关闭端口' -Exe $Portcheck -Expect 1 `
        -CliArgs @('--json', '127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.tool -eq 'portcheck' -and $o.command -eq 'portcheck' -and
                $o.version -eq '0.4.1' -and
                $o.result.reachable -eq $false -and $o.error.code -eq 'unreachable'
        }

    Invoke-Case -Name '--ipv4 本机回环关闭端口' -Exe $Portcheck -Expect 1 `
        -CliArgs @('--ipv4', '127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match 'closed' }

    Invoke-Case -Name '--udp 关闭端口' -Exe $Portcheck -Expect 1 `
        -CliArgs @('--udp', '127.0.0.1:1') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
        -Validate { param($r) $r.StdOut -match 'closed' }

    # v0.4 stdin 批处理：本机监听器（通）+ 先监听再关闭的端口（不通），只用 localhost。
    $pcOpen = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $pcOpen.Start()
    try {
        $pcOpenAddr = "127.0.0.1:$($pcOpen.LocalEndpoint.Port)"
        $pcGone = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $pcGone.Start()
        $pcClosedAddr = "127.0.0.1:$($pcGone.LocalEndpoint.Port)"
        $pcGone.Stop()

        Invoke-Case -Name '单目标受控监听成功' -Exe $Portcheck -Expect 0 `
            -CliArgs @($pcOpenAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r) $r.StdOut.StartsWith("$pcOpenAddr  open  ") -and $r.StdErr -eq '' }

        Invoke-Case -Name 'stdin 批处理 -q 监听器 + 关闭端口' -Exe $Portcheck -Expect 1 `
            -CliArgs @('-q', '-') -StdIn @($pcOpenAddr, $pcClosedAddr, $pcOpenAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r) $r.StdOut -ceq "open`nclosed`nopen" }

        Invoke-Case -Name 'stdin 批处理 --json JSONL' -Exe $Portcheck -Expect 1 `
            -CliArgs @('--json', '-') -StdIn @($pcOpenAddr, $pcClosedAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut -split "`n" | Where-Object { $_ })
                $o = @($lines | ForEach-Object { $_ | ConvertFrom-Json })
                $lines.Count -eq 2 -and $o[0].version -eq '0.4.1' -and $o[0].ok -eq $true -and
                    $o[1].ok -eq $false -and $o[1].error.code -eq 'unreachable' -and
                    $o[1].result.target -eq $pcClosedAddr
            }

        Invoke-Case -Name 'stdin 批处理全通退出 0' -Exe $Portcheck -Expect 0 `
            -CliArgs @('--no-color', '-') -StdIn @($pcOpenAddr, $pcOpenAddr) `
            -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
            -Validate { param($r) @($r.StdOut -split "`n" | Where-Object { $_ -match '  open  ' }).Count -eq 2 }

        $pcBad = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $pcBad.Start()
        try {
            $pcBadAddr = "127.0.0.1:$($pcBad.LocalEndpoint.Port)"
            Invoke-Case -Name 'stdin 批处理坏行零探测退出 3' -Exe $Portcheck -Expect 3 `
                -CliArgs @('--json', '-') -StdIn @($pcBadAddr, '127.0.0.1 80') `
                -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $null -eq $o.result -and $o.error.code -eq 'invalid_input' -and
                        $o.error.message -match '第 2 行' -and -not $pcBad.Pending()
                }
        }
        finally {
            $pcBad.Stop()
        }
    }
    finally {
        $pcOpen.Stop()
    }

    Invoke-Case -Name '- 与其它位置参数同用退出 2' -Exe $Portcheck -Expect 2 `
        -CliArgs @('-', '80') `
        -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason

    $udpStubName = if ($IsWindows) { 'portcheck-udp-stub.exe' } else { 'portcheck-udp-stub' }
    $udpStubBin = Join-Path $GoRoot "dist/$udpStubName"
    $udpStubSkip = $PortcheckSkipReason
    if ($Portcheck -and (Test-Path -LiteralPath $Portcheck) -and (Get-Command go -ErrorAction SilentlyContinue)) {
        Write-Note "构建：go -C `"$GoRoot`" build -o dist/$udpStubName ./internal/portcheck/udptest/cmdstub"
        go -C $GoRoot build -o "dist/$udpStubName" ./internal/portcheck/udptest/cmdstub 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "go build portcheck-udp-stub 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
            exit 1
        }
    }
    else {
        $udpStubBin = $null
        if (-not $udpStubSkip) { $udpStubSkip = 'portcheck UDP 测试桩未构建' }
    }

    $udpStubNameCase = '--udp 本机应答桩'
    $udpStubCmd = 'portcheck --udp <stub>'
    if (-not $Portcheck -or -not (Test-Path -LiteralPath $Portcheck) -or -not $udpStubBin -or -not (Test-Path -LiteralPath $udpStubBin)) {
        $script:Results.Add([pscustomobject]@{
            Name = $udpStubNameCase; Command = $udpStubCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $udpStubSkip; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('portcheck-udp-stub-smoke-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        $outFile = Join-Path $tmp 'addr.txt'
        $errFile = Join-Path $tmp 'err.txt'
        $p = $null
        try {
            $p = Start-Process -FilePath $udpStubBin -WorkingDirectory $tmp `
                -RedirectStandardOutput $outFile -RedirectStandardError $errFile `
                -NoNewWindow -PassThru
            $addr = $null
            for ($i = 0; $i -lt 50; $i++) {
                Start-Sleep -Milliseconds 100
                if (Test-Path -LiteralPath $outFile) {
                    $line = ([string](Get-Content -LiteralPath $outFile -Raw -ErrorAction SilentlyContinue)).Trim()
                    if ($line -match '^\d+\.\d+\.\d+\.\d+:\d+$') {
                        $addr = $line
                        break
                    }
                }
                if ($p.HasExited) { break }
            }
            if (-not $addr) {
                $errText = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $udpStubNameCase; Command = $udpStubCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
            }
            else {
                Invoke-Case -Name $udpStubNameCase -Exe $Portcheck -Expect 0 `
                    -CliArgs @('--udp', $addr) `
                    -RequiresPath $Portcheck -SkipReason $PortcheckSkipReason `
                    -Note "桩 $addr" `
                    -Validate { param($r) $r.StdOut -match 'open' }
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000) | Out-Null
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- dnsx 用例

if ($needDnsx) {
    Write-Section 'dnsx'

    Invoke-Case -Name '--version 输出' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'dnsx 0.12.0' }

    Invoke-Case -Name '--help 含示例' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'dnsx localhost' -and $r.StdOut -match 'dnsx --json localhost' -and $r.StdOut -match 'dnsx --type A localhost' -and $r.StdOut -match '--compare-system' -and $r.StdOut -match '--repeat 2' -and $r.StdOut -match '--ttl' -and $r.StdOut -match 'dnsx --jobs 4 --type A -' -and $r.StdOut -match '--completion' }

    Invoke-Case -Name 'localhost 解析' -Exe $Dnsx -Expect 0 `
        -CliArgs @('localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut -match 'elapsed:' }

    Invoke-Case -Name '--json localhost' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--json', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'dnsx' -and $o.command -eq 'dnsx' -and
                $null -ne $o.result.records -and $o.result.records.Count -gt 0
        }

    Invoke-Case -Name '非法 --server 退出 3' -Exe $Dnsx -Expect 3 `
        -CliArgs @('--server', 'bad server', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '无 --server 却 --compare-system 退出 2' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--compare-system', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '非法 --repeat 退出 3' -Exe $Dnsx -Expect 3 `
        -CliArgs @('--repeat', '1', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '无 --server 却 --ttl 退出 2' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--ttl', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name 'stdin 批量 localhost' -Exe $Dnsx -Expect 0 `
        -CliArgs @('--type', 'A', '-') `
        -StdIn @('localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut -match 'localhost' -and $r.StdOut -match 'elapsed:' }

    Invoke-Case -Name 'stdin 批量与 --repeat 互斥' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--repeat', '2', '-') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason

    Invoke-Case -Name '非法 jobs JSON 保留输入错误' -Exe $Dnsx -Expect 3 `
        -CliArgs @('--json', '--jobs', '0', '-') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.version -eq '0.12.0' -and $o.ok -eq $false -and $null -eq $o.result -and
                $o.error.code -eq 'invalid_input' -and $r.StdErr -notmatch 'io_error'
        }

    Invoke-Case -Name '未知 flag JSON 保留用法错误' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--nope', '--json', '-') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'usage_error' -and
                $r.StdErr -match 'dnsx --help' -and $r.StdErr -notmatch 'io_error'
        }

    Invoke-Case -Name '单名字 jobs 人类错误仅 stderr' -Exe $Dnsx -Expect 2 `
        -CliArgs @('--jobs', '1', 'localhost') `
        -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
        -Validate { param($r) $r.StdOut.Length -eq 0 -and $r.StdErr -match '--jobs' -and $r.StdErr -notmatch 'io_error' }

    $stubName = if ($IsWindows) { 'dnsx-stub.exe' } else { 'dnsx-stub' }
    $stubBin = Join-Path $GoRoot "dist/$stubName"
    $stubSkip = $DnsxSkipReason
    if ($Dnsx -and (Test-Path -LiteralPath $Dnsx) -and (Get-Command go -ErrorAction SilentlyContinue)) {
        Write-Note "构建：go -C `"$GoRoot`" build -o dist/$stubName ./internal/dnsx/dnstest/cmdstub"
        go -C $GoRoot build -o "dist/$stubName" ./internal/dnsx/dnstest/cmdstub 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) {
            Write-Host "go build dnsx-stub 失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
            exit 1
        }
    }
    else {
        $stubBin = $null
        if (-not $stubSkip) { $stubSkip = 'dnsx 测试桩未构建' }
    }

    $stubNameCase = '--server 指向本机测试桩'
    $stubCmd = 'dnsx --json --type A --server <stub> dnsx-stub.test'
    $compareNameCase = '--server + --compare-system 指向本机测试桩'
    $compareCmd = 'dnsx --json --type A --server <stub> --compare-system localhost'
    $mxNameCase = '--json --type MX 指向本机测试桩'
    $mxCmd = 'dnsx --json --type MX --server <stub> dnsx-stub.test'
    $nxNameCase = 'stdin 批量 NXDOMAIN 指向本机测试桩'
    $nxCmd = 'dnsx --json --type A --server <stub> -'
    $cnameNameCase = '--server + --cname 指向本机测试桩'
    $cnameCmd = 'dnsx --json --type A --server <stub> --cname alias.dnsx-stub.test'
    $repeatNameCase = '--server + --repeat 2 指向本机测试桩'
    $repeatCmd = 'dnsx --json --type A --server <stub> --repeat 2 dnsx-stub.test'
    $ttlNameCase = '--server + --ttl 指向本机测试桩'
    $ttlCmd = 'dnsx --json --type A --server <stub> --ttl dnsx-stub.test'
    $ptrNameCase = '--server + --type PTR 指向本机测试桩'
    $ptrCmd = 'dnsx --json --type PTR --server <stub> 127.0.0.1'
    $soaNameCase = '--server + --type SOA 指向本机测试桩'
    $soaCmd = 'dnsx --json --type SOA --server <stub> dnsx-stub.test'
    $batchNameCase = 'stdin 批量指向本机测试桩'
    $batchCmd = 'dnsx --json --type A --server <stub> -'
    $jobsNameCase = 'stdin 批量 --jobs 4 指向本机测试桩'
    $jobsCmd = 'dnsx --jobs 4 --json --type A --server <stub> -'
    if (-not $Dnsx -or -not (Test-Path -LiteralPath $Dnsx) -or -not $stubBin -or -not (Test-Path -LiteralPath $stubBin)) {
        $script:Results.Add([pscustomobject]@{
            Name = $stubNameCase; Command = $stubCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $compareNameCase; Command = $compareCmd; Expected = '1'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $cnameNameCase; Command = $cnameCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $repeatNameCase; Command = $repeatCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $ttlNameCase; Command = $ttlCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $ptrNameCase; Command = $ptrCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $soaNameCase; Command = $soaCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $batchNameCase; Command = $batchCmd; Expected = '4'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $jobsNameCase; Command = $jobsCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $mxNameCase; Command = $mxCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
        $script:Results.Add([pscustomobject]@{
            Name = $nxNameCase; Command = $nxCmd; Expected = '4'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $stubSkip; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('dnsx-stub-smoke-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        $outFile = Join-Path $tmp 'addr.txt'
        $errFile = Join-Path $tmp 'err.txt'
        $p = $null
        try {
            $p = Start-Process -FilePath $stubBin -WorkingDirectory $tmp `
                -RedirectStandardOutput $outFile -RedirectStandardError $errFile `
                -NoNewWindow -PassThru
            $addr = $null
            for ($i = 0; $i -lt 50; $i++) {
                Start-Sleep -Milliseconds 100
                if (Test-Path -LiteralPath $outFile) {
                    $line = ([string](Get-Content -LiteralPath $outFile -Raw -ErrorAction SilentlyContinue)).Trim()
                    if ($line -match '^\d+\.\d+\.\d+\.\d+:\d+$') {
                        $addr = $line
                        break
                    }
                }
                if ($p.HasExited) { break }
            }
            if (-not $addr) {
                $errText = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $stubNameCase; Command = $stubCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $compareNameCase; Command = $compareCmd; Expected = '1'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $cnameNameCase; Command = $cnameCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $repeatNameCase; Command = $repeatCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $ttlNameCase; Command = $ttlCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $ptrNameCase; Command = $ptrCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $soaNameCase; Command = $soaCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $batchNameCase; Command = $batchCmd; Expected = '4'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $jobsNameCase; Command = $jobsCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $mxNameCase; Command = $mxCmd; Expected = '0'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
                $script:Results.Add([pscustomobject]@{
                    Name = $nxNameCase; Command = $nxCmd; Expected = '4'
                    Actual = '-'; Status = 'FAIL'; Summary = ''
                    Note = "测试桩未打印地址 stderr=$errText"; StdOut = ''; StdErr = $errText
                })
            }
            else {
                Invoke-Case -Name $stubNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            @($o.result.PSObject.Properties.Name) -notcontains 'cname' -and
                            (@($o.result.records | ForEach-Object { $_.PSObject.Properties.Name }) -notcontains 'ttl')
                    }
                Invoke-Case -Name $compareNameCase -Exe $Dnsx -Expect 1 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--compare-system', 'localhost') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；系统侧为 localhost，桩对未知名 NXDOMAIN，集合不同退出 1" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $sys = @($o.result.system | ForEach-Object { $_.value })
                        $o.ok -eq $false -and $o.version -eq '0.12.0' -and
                            $o.error.code -eq 'mismatch' -and $o.result.match -eq $false -and
                            $o.result.server -eq $addr -and
                            $o.result.name -eq 'localhost' -and
                            ($sys -contains '127.0.0.1')
                    }
                Invoke-Case -Name $cnameNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--cname', 'alias.dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；CNAME 链 + records 仍为 A" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.records | ForEach-Object { $_.type }) -contains 'A' -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            @($o.result.cname) -contains 'dnsx-stub.test.'
                    }
                Invoke-Case -Name $repeatNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--repeat', '2', 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--repeat 2 两次相同 match=true" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                            $o.result.server -eq $addr -and
                            $o.result.match -eq $true -and
                            @($o.result.attempts).Count -eq 2 -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1'
                    }
                Invoke-Case -Name $ttlNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '--ttl', 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--ttl 写入 records[].ttl=300" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            @($o.result.records | ForEach-Object { $_.ttl }) -contains 300
                    }
                Invoke-Case -Name $ptrNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'PTR', '--server', $addr, '127.0.0.1') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--type PTR 对 127.0.0.1 写成 arpa 再查" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                            $o.result.server -eq $addr -and
                            $o.result.name -eq '127.0.0.1' -and
                            @($o.result.types) -contains 'PTR' -and
                            @($o.result.records | ForEach-Object { $_.type }) -contains 'PTR' -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains 'localhost.'
                    }
                Invoke-Case -Name $soaNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'SOA', '--server', $addr, 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--type SOA 锁死权威字段" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $rec = @($o.result.records)[0]
                        $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                            $o.result.server -eq $addr -and
                            @($o.result.types) -contains 'SOA' -and
                            $rec.type -eq 'SOA' -and
                            $rec.mname -eq 'ns.dnsx-stub.test.' -and
                            $rec.rname -eq 'hostmaster.dnsx-stub.test.' -and
                            $rec.serial -eq 2026010101 -and
                            $rec.refresh -eq 3600 -and
                            $rec.retry -eq 600 -and
                            $rec.expire -eq 86400 -and
                            $rec.minimum -eq 300 -and
                            $rec.value -eq 'ns.dnsx-stub.test. hostmaster.dnsx-stub.test. 2026010101 3600 600 86400 300'
                    }
                Invoke-Case -Name $batchNameCase -Exe $Dnsx -Expect 4 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '-') `
                    -StdIn @('dnsx-stub.test', 'nx.dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；成功后 NXDOMAIN，聚合退出码 4" `
                    -Validate { param($r)
                        $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_.Trim() })
                        if ($lines.Count -ne 2) { return $false }
                        $ok = $lines[0] | ConvertFrom-Json
                        $nx = $lines[1] | ConvertFrom-Json
                        $ok.ok -eq $true -and $ok.version -eq '0.12.0' -and $ok.result.name -eq 'dnsx-stub.test' -and
                            @($ok.result.records | ForEach-Object { $_.value }) -contains '192.0.2.1' -and
                            $nx.ok -eq $false -and $nx.error.code -eq 'not_found' -and $nx.result.name -eq 'nx.dnsx-stub.test'
                    }
                Invoke-Case -Name $jobsNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--jobs', '4', '--json', '--type', 'A', '--server', $addr, '-') `
                    -StdIn @('dnsx-stub.test', 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；--jobs 4 仍按输入顺序输出重复名字" `
                    -Validate { param($r)
                        $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_.Trim() })
                        if ($lines.Count -ne 2) { return $false }
                        $first = $lines[0] | ConvertFrom-Json
                        $second = $lines[1] | ConvertFrom-Json
                        $first.ok -eq $true -and $first.version -eq '0.12.0' -and $first.result.name -eq 'dnsx-stub.test' -and
                            $second.ok -eq $true -and $second.version -eq '0.12.0' -and $second.result.name -eq 'dnsx-stub.test'
                    }
                Invoke-Case -Name $mxNameCase -Exe $Dnsx -Expect 0 `
                    -CliArgs @('--json', '--type', 'MX', '--server', $addr, 'dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；MX 不访问系统解析器" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                            @($o.result.types) -contains 'MX' -and
                            @($o.result.records | ForEach-Object { $_.value }) -contains '10 mail.dnsx-stub.test.'
                    }
                Invoke-Case -Name $nxNameCase -Exe $Dnsx -Expect 4 `
                    -CliArgs @('--json', '--type', 'A', '--server', $addr, '-') `
                    -StdIn @('nx.dnsx-stub.test') `
                    -RequiresPath $Dnsx -SkipReason $DnsxSkipReason `
                    -Note "桩 $addr；.test NXDOMAIN 不访问系统解析器" `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $o.ok -eq $false -and $o.version -eq '0.12.0' -and
                            $o.error.code -eq 'not_found' -and $o.result.name -eq 'nx.dnsx-stub.test'
                    }
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000) | Out-Null
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- emptyx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 emptyx 最小用例，不改已发布工具行为。

if ($needEmptyx) {
    Write-Section 'emptyx'

    Invoke-Case -Name '--version 输出' -Exe $Emptyx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'emptyx 0.4.4' }

    Invoke-Case -Name '--help 含示例与退出码层次' -Exe $Emptyx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r)
            $s = $r.StdOut
            $s.Contains('emptyx --kind file .') -and
                $s.Contains('emptyx --kind dir --exclude build .') -and
                $s.Contains('emptyx --json --kind file .') -and
                $s.Contains('emptyx --max-depth 0 .') -and
                $s.Contains('emptyx -q --kind dir .') -and
                $s.Contains('没有找到空项仍算成功') -and
                $s.Contains('扫描成功（含 0 条空项）') -and
                $s.Contains('docs/tools/emptyx.md') -and
                (-not $s.Contains('--remove'))
        }

    Invoke-Case -Name 'tree 夹具无空项' -Exe $Emptyx -Expect 0 `
        -CliArgs @($Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    Invoke-Case -Name '--json tree ok=true items 空' -Exe $Emptyx -Expect 0 `
        -CliArgs @('--json', $Tree) `
        -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'emptyx' -and $o.command -eq 'emptyx' -and
                $o.version -eq '0.4.4' -and $null -eq $o.error -and
                $o.result.empty_files -eq 0 -and $o.result.empty_dirs -eq 0 -and
                @($o.result.items).Count -eq 0
        }

    $emptyxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("emptyx-smoke-" + [guid]::NewGuid().ToString('N'))
    try {
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'empty') -Force)
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'sub') -Force)
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'full') -Force)
        [void](New-Item -ItemType Directory -Path (Join-Path $emptyxTmp 'build\empty-cache') -Force)
        [System.IO.File]::WriteAllBytes((Join-Path $emptyxTmp 'z.txt'), @())
        [System.IO.File]::WriteAllBytes((Join-Path (Join-Path $emptyxTmp 'sub') 'inner.txt'), @())
        [System.IO.File]::WriteAllBytes((Join-Path (Join-Path $emptyxTmp 'build') 'empty.txt'), @())
        [System.IO.File]::WriteAllBytes((Join-Path $emptyxTmp 'n.txt'), [byte[]](0x78))
        [System.IO.File]::WriteAllBytes((Join-Path (Join-Path $emptyxTmp 'full') 'f.txt'), [byte[]](0x78))
        Invoke-Case -Name '临时树：空文件、空目录与非空项' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.empty_files -eq 3 -and $o.result.empty_dirs -eq 2 -and
                    @($paths | Where-Object { $_ -match 'z\.txt$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'sub/inner\.txt$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'build/empty\.txt$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'build/empty-cache$' }).Count -eq 1 -and
                    @($paths | Where-Object { $_ -match 'n\.txt$' -or $_ -match 'full/' }).Count -eq 0
            }
        Invoke-Case -Name '--json --max-depth 0 仅顶层' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '--max-depth', '0', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $bases = @($o.result.items | ForEach-Object { [IO.Path]::GetFileName($_.path) })
                $o.ok -eq $true -and $o.result.max_depth -eq 0 -and
                    $o.result.empty_files -eq 1 -and $o.result.empty_dirs -eq 1 -and
                    $bases -contains 'z.txt' -and $bases -contains 'empty' -and
                    $bases -notcontains 'inner.txt' -and $bases -notcontains 'empty.txt'
            }
        Invoke-Case -Name '--kind file 只列空文件' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '--kind', 'file', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.empty_files -eq 3 -and $o.result.empty_dirs -eq 0 -and
                    @($o.result.items).Count -eq 3
            }
        Invoke-Case -Name '--kind dir 只列空目录' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '--kind', 'dir', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.empty_files -eq 0 -and $o.result.empty_dirs -eq 2 -and
                    @($o.result.items).Count -eq 2 -and
                    @($o.result.items | Where-Object { $_.kind -ne 'dir' }).Count -eq 0 -and
                    @($paths | Where-Object { $_ -match 'build/empty-cache$' }).Count -eq 1
            }
        Invoke-Case -Name '代表任务：空目录并排除 build' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--kind', 'dir', '--exclude', 'build', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut.TrimEnd() -split "`r?`n" | Where-Object { $_ })
                $lines.Count -eq 1 -and $lines[0] -match '^dir\t.*empty$' -and
                    ($r.StdOut -notmatch 'empty-cache')
            }
        Invoke-Case -Name '代表任务：人类轨列出零字节文件' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--kind', 'file', $emptyxTmp) `
            -RequiresPath $Emptyx -SkipReason $EmptyxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut.TrimEnd() -split "`r?`n" | Where-Object { $_ })
                $lines.Count -eq 3 -and
                    @($lines | Where-Object { $_ -match '^file\t' }).Count -eq 3 -and
                    ($r.StdOut -match 'z\.txt') -and ($r.StdOut -match 'inner\.txt')
            }
    }
    finally {
        if (Test-Path -LiteralPath $emptyxTmp) {
            Remove-Item -LiteralPath $emptyxTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $emptyxFollowTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("emptyx-smoke-follow-" + [guid]::NewGuid().ToString('N'))
    $emptyxFollowTree = Join-Path $emptyxFollowTmp 'tree'
    $emptyxFollowReal = Join-Path $emptyxFollowTree 'real'
    $emptyxFollowLink = Join-Path $emptyxFollowTree 'via-link'
    New-Item -ItemType Directory -Path $emptyxFollowReal | Out-Null
    try {
        [System.IO.File]::WriteAllBytes((Join-Path $emptyxFollowReal 'z.txt'), @())
        $linkOk = $false
        try {
            $linkType = if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }
            [void](New-Item -ItemType $linkType -Path $emptyxFollowLink -Target $emptyxFollowReal)
            $linkOk = Test-Path -LiteralPath $emptyxFollowLink
        } catch {
            $linkOk = $false
        }
        $followReq = $Emptyx
        $followSkip = $EmptyxSkipReason
        if ($Emptyx -and -not $linkOk) {
            $followReq = Join-Path $emptyxFollowTmp '__no_junction__'
            $followSkip = '无法创建目录链接，emptyx -L 用例跳过'
        }

        Invoke-Case -Name '-L --json 进入目录链接' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', '-L', $emptyxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $bases = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.follow -eq $true -and
                    @($bases | Where-Object { $_ -match 'via-link/z\.txt$' }).Count -ge 1
            }

        Invoke-Case -Name '缺省不进入目录链接' -Exe $Emptyx -Expect 0 `
            -CliArgs @('--json', $emptyxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $bases = @($o.result.items | ForEach-Object { $_.path -replace '\\', '/' })
                $o.ok -eq $true -and $o.result.follow -eq $false -and
                    @($bases | Where-Object { $_ -match 'via-link/' }).Count -eq 0
            }
    }
    finally {
        $linkItem = Get-Item -LiteralPath $emptyxFollowLink -Force -ErrorAction SilentlyContinue
        if ($linkItem) {
            if (-not ($linkItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "emptyx 临时链接被替换为普通路径，保留现场：$emptyxFollowLink"
            }
            Remove-Item -LiteralPath $emptyxFollowLink -Force
        }
        if (Test-Path -LiteralPath $emptyxFollowTmp) {
            $resolvedTmp = (Resolve-Path -LiteralPath $emptyxFollowTmp).Path
            if ($resolvedTmp -ne [IO.Path]::GetFullPath($emptyxFollowTmp) -or
                ((Get-Item -LiteralPath $resolvedTmp -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "emptyx 临时根路径归属变化，保留现场：$emptyxFollowTmp"
            }
            Remove-Item -LiteralPath $emptyxFollowTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- exitx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 exitx 最小用例，不改已发布工具行为。

if ($needExitx) {
    Write-Section 'exitx'

    Invoke-Case -Name '--version 输出' -Exe $Exitx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'exitx 0.4.2' }

    Invoke-Case -Name '--help 含示例' -Exe $Exitx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'exitx 127' -and $r.StdOut -match 'exitx --json 0xC0000005' -and $r.StdOut -match 'exitx --domain posix 1' -and $r.StdOut -match 'LASTEXITCODE=1 exitx last' -and $r.StdOut -match 'exitx last' -and $r.StdOut -match 'exitx run -- cmd /c exit 1' -and $r.StdOut -match 'exitx --json run -- cmd /c exit 1' }

    Invoke-Case -Name '解释 127 退出 0' -Exe $Exitx -Expect 0 `
        -CliArgs @('127') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r) $r.StdOut -match 'command_not_found' }

    Invoke-Case -Name '--json 0xC0000005 ok=true' -Exe $Exitx -Expect 0 `
        -CliArgs @('--json', '0xC0000005') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'exitx' -and $o.command -eq 'exitx' -and
                $o.version -eq '0.4.2' -and $null -eq $o.error -and
                $o.result.value.hex -eq '0xC0000005' -and
                (@($o.result.matches) | Where-Object { $_.name -eq 'STATUS_ACCESS_VIOLATION' }).Count -ge 1
        }

    Invoke-Case -Name '--domain posix 1 只列 posix' -Exe $Exitx -Expect 0 `
        -CliArgs @('--json', '--domain', 'posix', '1') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.4.2' -and $null -eq $o.error -and
                (@($o.result.matches).Count -eq 1) -and
                (@($o.result.matches)[0].domain -eq 'posix') -and
                (@($o.result.matches)[0].name -eq 'general_error')
        }

    Invoke-Case -Name '无法解析退出 3' -Exe $Exitx -Expect 3 `
        -CliArgs @('not-a-code') `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason

    $prevLastExit = $env:LASTEXITCODE
    try {
        $env:LASTEXITCODE = '1'
        Invoke-Case -Name 'last 读 LASTEXITCODE=1' -Exe $Exitx -Expect 0 `
            -CliArgs @('--json', 'last') `
            -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'last' -and $o.version -eq '0.4.2' -and
                    $null -eq $o.error -and $o.result.input -eq '1' -and
                    (@($o.result.matches) | Where-Object { $_.name -eq 'general_error' }).Count -ge 1
            }
    } finally {
        if ($null -eq $prevLastExit) {
            Remove-Item Env:LASTEXITCODE -ErrorAction SilentlyContinue
        } else {
            $env:LASTEXITCODE = $prevLastExit
        }
    }

    $prevLastExit = $env:LASTEXITCODE
    try {
        Remove-Item Env:LASTEXITCODE -ErrorAction SilentlyContinue
        Invoke-Case -Name 'last 未设置退出 3' -Exe $Exitx -Expect 3 `
            -CliArgs @('--json', 'last') `
            -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'last' -and $null -eq $o.result -and
                    $o.error.code -eq 'no_last'
            }
    } finally {
        if ($null -eq $prevLastExit) {
            Remove-Item Env:LASTEXITCODE -ErrorAction SilentlyContinue
        } else {
            $env:LASTEXITCODE = $prevLastExit
        }
    }

    # 使用真实平台命令；Linux 不把未执行的 Windows cmd 记成通过。
    $exitxRunArgv = if ($IsWindows) { @('cmd', '/c', 'exit', '1') } else { @('sh', '-c', 'exit 1') }
    $exitxRunText = $exitxRunArgv -join ' '
    Invoke-Case -Name "run -- $exitxRunText 解释成功退出 0" -Exe $Exitx -Expect 0 `
        -CliArgs (@('--json', 'run', '--') + $exitxRunArgv) `
        -RequiresPath $Exitx -SkipReason $ExitxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.command -eq 'run' -and $o.version -eq '0.4.2' -and
                $null -eq $o.error -and $o.result.code -eq 1 -and $o.result.input -eq '1' -and
                (@($o.result.argv) -join ' ') -eq $exitxRunText -and
                (@($o.result.matches) | Where-Object { $_.name -eq 'general_error' }).Count -ge 1
        }
}

# ---------------------------------------------------------------- recentx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 recentx 最小用例，不改已发布工具行为。

if ($needRecentx) {
    Write-Section 'recentx'

    Invoke-Case -Name '--version 输出' -Exe $Recentx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'recentx 0.5.2' }

    Invoke-Case -Name '--help 含示例' -Exe $Recentx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'recentx samples/fixtures/tree' -and $r.StdOut -match 'recentx --json --top 3 samples/fixtures/tree' -and $r.StdOut -match 'recentx --max-depth 1 samples/fixtures/tree' -and $r.StdOut -match 'recentx --exclude build samples/fixtures/tree' -and $r.StdOut -match 'recentx --group samples/fixtures/tree' -and $r.StdOut -match 'recentx --time atime samples/fixtures/tree' -and $r.StdOut -match 'recentx --group-by extension samples/fixtures/tree' -and $r.StdOut -match 'recentx --group-by directory samples/fixtures/tree' }

    Invoke-Case -Name 'tree 夹具列出文件' -Exe $Recentx -Expect 0 `
        -CliArgs @($Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $r.StdOut -match "`t" -and $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json --top 3 tree ok=true' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--top', '3', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'recentx' -and $o.command -eq 'recentx' -and
                $o.version -eq '0.5.2' -and $null -eq $o.error -and
                $o.result.top -eq 3 -and @($o.result.files).Count -le 3 -and
                $o.result.count -eq @($o.result.files).Count -and
                $o.result.group -eq $false -and $null -eq $o.result.groups -and
                $o.result.time_field -eq 'mtime'
        }

    Invoke-Case -Name '--max-depth 1 不含深层文件' -Exe $Recentx -Expect 0 `
        -CliArgs @('--max-depth', '1', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $r.StdOut -match 'main\.cpp' -and $r.StdOut -notmatch 'parser\.cpp' -and $r.StdOut -notmatch 'lexer'
        }

    Invoke-Case -Name '--group 两层目录分块' -Exe $Recentx -Expect 0 `
        -CliArgs @('--group', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $slash = $r.StdOut.Replace('\', '/')
            $slash -match '/src' -and $slash -match '/docs' -and $r.StdOut -match "`t"
        }

    Invoke-Case -Name '--json --group 不含 group_by' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--group', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $g0 = @($o.result.groups)[0]
            $o.ok -eq $true -and $o.result.group -eq $true -and
                $o.result.PSObject.Properties.Name -notcontains 'group_by' -and
                @($o.result.groups).Count -ge 1 -and
                $g0.PSObject.Properties.Name -contains 'dir' -and
                $g0.PSObject.Properties.Name -notcontains 'extension'
        }

    Invoke-Case -Name '--group-by directory 人类轨同 --group' -Exe $Recentx -Expect 0 `
        -CliArgs @('--group-by', 'directory', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $legacy = @(& $Recentx --group $Tree 2>$null) -join "`n"
            ($r.StdOut.TrimEnd() -replace "`r", '') -eq ($legacy.TrimEnd() -replace "`r", '')
        }

    Invoke-Case -Name '--json --group-by directory 含 group_by' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--group-by', 'directory', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.group_by -eq 'directory' -and $o.result.group -eq $true -and
                $null -ne @($o.result.groups)[0].dir
        }

    Invoke-Case -Name '--group-by extension 按扩展名分块' -Exe $Recentx -Expect 0 `
        -CliArgs @('--group-by', 'extension', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut
            $hasSrc = $text -match '(?m)^\.cpp$' -or $text -match '(?m)^\.hpp$'
            $hasSrc -and $text -match '(?m)^\.gz$' -and $text -match 'app\.tar\.gz' -and $text -match "`t" -and $text -match '[\\/]app\.tar\.gz'
        }

    Invoke-Case -Name '--group-by extension -q 保留标题与完整路径' -Exe $Recentx -Expect 0 `
        -CliArgs @('-q', '--group-by', 'extension', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $r.StdOut -notmatch "`t" -and $r.StdOut -match '(?m)^\.md$' -and $r.StdOut -match '[\\/]README\.md'
        }

    Invoke-Case -Name '--json --group-by extension --top 1 全局截断' -Exe $Recentx -Expect 0 `
        -CliArgs @('--json', '--group-by', 'extension', '--top', '1', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $g0 = @($o.result.groups)[0]
            $o.ok -eq $true -and $o.result.group_by -eq 'extension' -and
                $o.result.count -eq 1 -and @($o.result.groups).Count -eq 1 -and
                @($o.result.files).Count -eq 1 -and @($g0.files).Count -eq 1 -and
                $g0.PSObject.Properties.Name -notcontains 'dir' -and
                $null -ne $g0.extension
        }

    Invoke-Case -Name '--group-by 缺值退出 2' -Exe $Recentx -Expect 2 `
        -CliArgs @('--group-by') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason

    Invoke-Case -Name '--group-by 未知值退出 3' -Exe $Recentx -Expect 3 `
        -CliArgs @('--json', '--group-by', 'nope', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_group_by'
        }

    Invoke-Case -Name '--group=false 与 --group-by 冲突退出 2' -Exe $Recentx -Expect 2 `
        -CliArgs @('--json', '--group=false', '--group-by', 'extension', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'usage_error'
        }

    Invoke-Case -Name '--top 非整数按输入无效退出 3' -Exe $Recentx -Expect 3 `
        -CliArgs @('--json', '--top', 'abc', $Tree) `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason `
        -Validate { param($r) $o = $r.StdOut | ConvertFrom-Json; $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_top' }

    Invoke-Case -Name '缺失路径退出 4' -Exe $Recentx -Expect 4 `
        -CliArgs @('no-such-recentx-path') `
        -RequiresPath $Recentx -SkipReason $RecentxSkipReason

    $mtimeEqName = '--time mtime 与缺省一致'
    $mtimeEqCmd = 'recentx --time mtime <tree>'
    if (-not $Recentx -or -not (Test-Path -LiteralPath $Recentx)) {
        $script:Results.Add([pscustomobject]@{
            Name = $mtimeEqName; Command = $mtimeEqCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $RecentxSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $defOut = @(& $Recentx $Tree 2>$script:StdErrFile)
        $defCode = $LASTEXITCODE
        $mtimeOut = @(& $Recentx --time mtime $Tree 2>$script:StdErrFile)
        $mtimeCode = $LASTEXITCODE
        $defText = ($defOut -join "`n")
        $mtimeText = ($mtimeOut -join "`n")
        $ok = ($defCode -eq 0 -and $mtimeCode -eq 0 -and $defText -eq $mtimeText)
        $script:Results.Add([pscustomobject]@{
            Name = $mtimeEqName; Command = $mtimeEqCmd; Expected = '0'
            Actual = "$defCode/$mtimeCode"; Status = $(if ($ok) { 'PASS' } else { 'FAIL' }); Summary = ''
            Note = $(if ($ok) { '' } else { '缺省 stdout 与 --time mtime 不一致' })
            StdOut = $mtimeText; StdErr = ''
        })
    }

    $atimeDir = Join-Path ([System.IO.Path]::GetTempPath()) ('recentx-atime-' + [guid]::NewGuid().ToString('N'))
    $atimeReady = $false
    $oldA = Join-Path $atimeDir 'old-atime.txt'
    $newA = Join-Path $atimeDir 'new-atime.txt'
    try {
        New-Item -ItemType Directory -Path $atimeDir -Force | Out-Null
        $oldA = Join-Path $atimeDir 'old-atime.txt'
        $newA = Join-Path $atimeDir 'new-atime.txt'
        Set-Content -LiteralPath $oldA -Value 'old' -Encoding utf8NoBOM
        Set-Content -LiteralPath $newA -Value 'new' -Encoding utf8NoBOM
        $now = [datetime]::UtcNow
        [System.IO.File]::SetLastWriteTimeUtc($oldA, $now.AddSeconds(-2))
        [System.IO.File]::SetLastAccessTimeUtc($oldA, $now.AddSeconds(-10))
        [System.IO.File]::SetLastWriteTimeUtc($newA, $now.AddSeconds(-10))
        [System.IO.File]::SetLastAccessTimeUtc($newA, $now.AddSeconds(-2))
        $ra = [System.IO.File]::GetLastAccessTimeUtc($newA)
        $rb = [System.IO.File]::GetLastAccessTimeUtc($oldA)
        if ($ra -gt $rb.AddSeconds(2)) { $atimeReady = $true }
    }
    catch {
        $atimeReady = $false
    }
    $atimeRequire = $Recentx
    $atimeSkip = $RecentxSkipReason
    if ($Recentx -and (Test-Path -LiteralPath $Recentx)) {
        if ($atimeReady) {
            $atimeRequire = $atimeDir
            $atimeSkip = ''
        }
        else {
            $atimeRequire = Join-Path $atimeDir 'atime-not-sticky'
            $atimeSkip = '无法造出可区分的 atime（LastAccessTime 可能被策略关闭），用例跳过'
        }
    }
    try {
        Invoke-Case -Name '--time atime 按访问时间排序' -Exe $Recentx -Expect 0 `
            -CliArgs @('--time', 'atime', $atimeDir) `
            -RequiresPath $atimeRequire -SkipReason $atimeSkip `
            -Validate { param($r)
                $first = (($r.StdOut -split "`n") | Where-Object { $_.Trim() -ne '' } | Select-Object -First 1)
                $first -match 'new-atime\.txt'
            }
    }
    finally {
        # 仅回收本段刚创建且不含链接的两个合成文件与目录。
        if (Test-Path -LiteralPath $oldA) { Remove-Item -LiteralPath $oldA -Force }
        if (Test-Path -LiteralPath $newA) { Remove-Item -LiteralPath $newA -Force }
        if (Test-Path -LiteralPath $atimeDir) { Remove-Item -LiteralPath $atimeDir }
    }
}

# ---------------------------------------------------------------- urlx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 urlx 最小用例，不改已发布工具行为。

if ($needUrlx) {
    Write-Section 'urlx'

    Invoke-Case -Name '--version 输出' -Exe $Urlx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'urlx 0.9.3' }

    Invoke-Case -Name '--help 含示例' -Exe $Urlx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'urlx "https://user@example.com:8443/api\?a=1#result"' -and $r.StdOut -match 'urlx --json "https://example.com/search\?q=xutils"' -and $r.StdOut -match 'urlx encode "中文 文件.txt"' -and $r.StdOut -match 'urlx join "https://example.com/api/" "../users"' -and $r.StdOut -match 'urlx set "https://example.com/search\?q=old" "q=xutils"' -and $r.StdOut -match 'urlx --json "https://例子.com/"' -and $r.StdOut -match 'urlx --normalize -q "https://example.com:443/a"' -and $r.StdOut -match 'urlx "https://xn--fsqu00a.com/"' -and $r.StdOut -match '\| urlx -' -and $r.StdOut -match '\| urlx --json -' -and $r.StdOut -match 'urlx "https://example.com/search\?q=old" --set q=xutils' }

    Invoke-Case -Name '分解 HTTPS 分量' -Exe $Urlx -Expect 0 `
        -CliArgs @('https://user@example.com:8443/api?a=1#result') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match 'scheme: https' -and $r.StdOut -match 'host: example.com' -and $r.StdOut -match 'port: 8443' }

    Invoke-Case -Name '--json 搜索 URL ok=true' -Exe $Urlx -Expect 0 `
        -CliArgs @('--json', 'https://example.com/search?q=xutils') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'urlx' -and $o.command -eq 'urlx' -and
                $o.version -eq '0.9.3' -and $null -eq $o.error -and
                $o.result.host -eq 'example.com' -and $o.result.path -eq '/search' -and
                $o.result.host_unicode -eq 'example.com'
        }

    Invoke-Case -Name 'encode 百分号空格' -Exe $Urlx -Expect 0 `
        -CliArgs @('encode', '中文 文件.txt') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt' }

    Invoke-Case -Name 'decode --json command=decode' -Exe $Urlx -Expect 0 `
        -CliArgs @('--json', 'decode', '%E4%B8%AD%E6%96%87') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'urlx' -and $o.command -eq 'decode' -and
                $o.version -eq '0.9.3' -and $null -eq $o.error -and
                $o.result.output -eq '中文'
        }

    Invoke-Case -Name 'join 相对路径' -Exe $Urlx -Expect 0 `
        -CliArgs @('join', 'https://example.com/api/', '../users') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/users' }

    Invoke-Case -Name 'set 覆盖 query' -Exe $Urlx -Expect 0 `
        -CliArgs @('set', 'https://example.com/search?q=old', 'q=xutils') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/search?q=xutils' }

    Invoke-Case -Name 'parse --set 覆盖 query' -Exe $Urlx -Expect 0 `
        -CliArgs @('https://example.com/search?q=old', '--set', 'q=xutils') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/search?q=xutils' }

    Invoke-Case -Name 'Unicode host 转 A-label' -Exe $Urlx -Expect 0 `
        -CliArgs @('--json', 'https://例子.com/') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'urlx' -and $o.command -eq 'urlx' -and
                $o.version -eq '0.9.3' -and $null -eq $o.error -and
                $o.result.host -eq 'xn--fsqu00a.com' -and
                $o.result.host_unicode -eq '例子.com' -and
                $o.result.normalized -eq 'https://xn--fsqu00a.com/'
        }

    Invoke-Case -Name 'A-label 人类轨见到汉字' -Exe $Urlx -Expect 0 `
        -CliArgs @('https://xn--fsqu00a.com/') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match 'host: xn--fsqu00a.com \(例子.com\)' }

    Invoke-Case -Name '--normalize 剥 https 默认端口 443' -Exe $Urlx -Expect 0 `
        -CliArgs @('--normalize', '-q', 'https://example.com:443/a') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'https://example.com/a' }

    Invoke-Case -Name 'stdin 两条 URL' -Exe $Urlx -Expect 0 `
        -CliArgs @('-') -StdIn @('https://example.com/', 'https://example.org/') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason `
        -Validate { param($r) $r.StdOut -match 'host: example.com' -and $r.StdOut -match 'host: example.org' }

    Invoke-Case -Name '无法解析退出 3' -Exe $Urlx -Expect 3 `
        -CliArgs @('http://[') `
        -RequiresPath $Urlx -SkipReason $UrlxSkipReason
}

# ---------------------------------------------------------------- logx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 logx 最小用例，不改已发布工具行为。

if ($needLogx) {
    Write-Section 'logx'

    $logxApp = Join-Path $LogxDir 'app.log'

    $structured = Join-Path $Fixtures 'logx-jsonl'
    Invoke-Case -Name 'JSONL 标准字段与级别过滤' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--level','warn','--json',(Join-Path $structured 'app.jsonl')) `
        -Validate { param($r) $o = $r.StdOut | ConvertFrom-Json; $o.result.matched -eq 1 -and $o.result.events[0].message -ceq '重试' }
    Invoke-Case -Name 'JSONL 字段映射与 quiet 输出' -Exe $Logx -Expect 0 `
        -CliArgs @('--input-format','jsonl','--message-field','body','-q',(Join-Path $structured 'custom.jsonl')) `
        -Validate { param($r) $r.StdOut.TrimEnd() -ceq '完成' }

    Invoke-Case -Name '--version 输出' -Exe $Logx -Expect 0 `
        -CliArgs @('--version') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'logx 0.11.3' }

    Invoke-Case -Name '--help 含示例' -Exe $Logx -Expect 0 `
        -CliArgs @('--help') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'logx samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --level error --json samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --json samples/fixtures/logx/app.log samples/fixtures/logx/worker.log' -and $r.StdOut -match 'logx --since 10m --json samples/fixtures/logx/recent.log' -and $r.StdOut -match 'logx -f --idle-timeout 500ms samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --json -f --idle-timeout 500ms samples/fixtures/logx/app.log' -and $r.StdOut -match 'logx --json samples/fixtures/logx' -and $r.StdOut -match 'logx --exclude worker.log --json samples/fixtures/logx' -and $r.StdOut -match 'logx --contains "connection refused" --json samples/fixtures/logx/app.log' -and $r.StdOut -match [regex]::Escape('logx --regex "^connection (refused|reset)" --json samples/fixtures/logx/app.log') -and $r.StdOut -match [regex]::Escape('logx -C 1 --contains "connection refused" --json samples/fixtures/logx/app.log') -and $r.StdOut -match [regex]::Escape('logx -f -C 1 --contains "connection refused" --idle-timeout 500ms samples/fixtures/logx/app.log') }

    Invoke-Case -Name '人类轨时间线' -Exe $Logx -Expect 0 `
        -CliArgs @($logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match "`tinfo`tstarted" -and $r.StdOut -match "`terror`tconnection refused" }

    Invoke-Case -Name '--level error --json ok=true' -Exe $Logx -Expect 0 `
        -CliArgs @('--level', 'error', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'logx' -and $o.command -eq 'logx' -and
                $o.version -eq '0.11.3' -and $null -eq $o.error -and
                $o.result.matched -eq 2 -and @($o.result.events).Count -eq 2 -and
                $r.StdOut -notmatch '"contains":' -and $r.StdOut -notmatch '"regex":' -and
                $r.StdOut -notmatch '"role"' -and $r.StdOut -notmatch 'before_context' -and $r.StdOut -notmatch 'after_context'
        }

    Invoke-Case -Name '--contains 字面量过滤' -Exe $Logx -Expect 0 `
        -CliArgs @('--contains', 'connection refused', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and $o.result.contains -eq 'connection refused' -and
                $o.result.scanned -eq 6 -and $o.result.matched -eq 1 -and
                $msgs.Count -eq 1 -and $msgs[0] -eq 'connection refused'
        }

    Invoke-Case -Name '--regex 正则过滤' -Exe $Logx -Expect 0 `
        -CliArgs @('--regex', '^connection (refused|reset)', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and $o.result.regex -eq '^connection (refused|reset)' -and
                $r.StdOut -notmatch '"contains":' -and
                $o.result.scanned -eq 6 -and $o.result.matched -eq 1 -and
                $msgs.Count -eq 1 -and $msgs[0] -eq 'connection refused'
        }

    Invoke-Case -Name '--regex (?i) 与 --contains 取 AND' -Exe $Logx -Expect 0 `
        -CliArgs @('--regex', '(?i)^CONNECTION', '--contains', 'refused', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.regex -eq '(?i)^CONNECTION' -and $o.result.contains -eq 'refused' -and
                $o.result.matched -eq 1 -and @($o.result.events)[0].message -eq 'connection refused'
        }

    Invoke-Case -Name '--regex 非法表达式退出 3' -Exe $Logx -Expect 3 `
        -CliArgs @('--json', '--regex', '(', 'no-such-logx-file.log') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_input'
        }

    Invoke-Case -Name '--regex 缺值退出 2' -Exe $Logx -Expect 2 `
        -CliArgs @('--regex') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason

    Invoke-Case -Name '-C 1 静态上下文' -Exe $Logx -Expect 0 `
        -CliArgs @('-C', '1', '--contains', 'connection refused', '--json', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $roles = @($o.result.events | ForEach-Object { $_.role })
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and
                $o.result.before_context -eq 1 -and $o.result.after_context -eq 1 -and
                $o.result.scanned -eq 6 -and $o.result.matched -eq 1 -and
                @($o.result.events).Count -eq 3 -and
                $roles[0] -eq 'context' -and $roles[1] -eq 'match' -and $roles[2] -eq 'context'
        }

    Invoke-Case -Name '-f -C 0 只带 role 列' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '-C', '0', '--contains', 'connection refused', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            $lines.Count -eq 1 -and $lines[0] -match "^match`t.+`terror`tconnection refused$"
        }

    Invoke-Case -Name '-f -C 1 人类轨流式上下文' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '-C', '1', '--contains', 'connection refused', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            $lines.Count -eq 3 -and
                $lines[0] -match "^context`t.+`tconnecting to db$" -and
                $lines[1] -match "^match`t.+`terror`tconnection refused$" -and
                $lines[2] -match "^context`t.+`t    at Worker\.Run line 42$"
        }

    Invoke-Case -Name '--json -f -C 1 每条输出事件一行' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '-C', '1', '--contains', 'connection refused', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -ne 3) { return $false }
            $o = @($lines | ForEach-Object { $_ | ConvertFrom-Json })
            $roles = @($o | ForEach-Object { @($_.result.events)[0].role })
            $matched = @($o | ForEach-Object { $_.result.matched })
            @($o | Where-Object { -not $_.ok -or $_.version -ne '0.11.3' -or $_.result.before_context -ne 1 -or $_.result.after_context -ne 1 -or @($_.result.events).Count -ne 1 }).Count -eq 0 -and
                $roles[0] -eq 'context' -and $roles[1] -eq 'match' -and $roles[2] -eq 'context' -and
                $matched[0] -eq 0 -and $matched[1] -eq 1 -and $matched[2] -eq 1
        }

    Invoke-Case -Name '-A 非法值先于缺失路径' -Exe $Logx -Expect 3 `
        -CliArgs @('--json', '-A', '-1', 'no-such-logx-file.log') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'invalid_input'
        }

    $logxWorker = Join-Path $LogxDir 'worker.log'
    Invoke-Case -Name '多文件 JSON 按时间戳合并' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', $logxApp, $logxWorker) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $paths = @($o.result.events | ForEach-Object { $_.path })
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and $o.result.matched -eq 9 -and
                $msgs[0] -eq 'started' -and $msgs[1] -eq 'worker up' -and
                $msgs[-1] -eq 'worker done' -and
                $paths[0] -eq $logxApp -and $paths[1] -eq $logxWorker
        }

    Invoke-Case -Name '缺失路径退出 4' -Exe $Logx -Expect 4 `
        -CliArgs @('no-such-logx-file.log') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason

    $logxRecentDir = Join-Path ([System.IO.Path]::GetTempPath()) 'xutils-logx-smoke'
    New-Item -ItemType Directory -Force -Path $logxRecentDir | Out-Null
    $logxRecent = Join-Path $logxRecentDir 'recent.log'
    $utcNow = [DateTime]::UtcNow
    $inWindow = $utcNow.AddMinutes(-1).ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ')
    $tooOld = '2020-01-01T00:00:00Z'
    [System.IO.File]::WriteAllText($logxRecent, "${tooOld} WARN too-old`n${inWindow} INFO recent-in-window`n")
    Invoke-Case -Name '--since 10m 相对窗' -Exe $Logx -Expect 0 `
        -CliArgs @('--since', '10m', '--json', $logxRecent) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $msgs = @($o.result.events | ForEach-Object { $_.message })
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and $o.result.matched -eq 1 -and
                $msgs[0] -eq 'recent-in-window'
        }

    Invoke-Case -Name '-f --idle-timeout 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match "`tinfo`tstarted" -and $r.StdOut -match "`terror`tconnection refused" }

    Invoke-Case -Name '--json -f JSONL 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '--idle-timeout', '500ms', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -lt 2) { return $false }
            $o1 = $lines[0] | ConvertFrom-Json
            $o2 = $lines[1] | ConvertFrom-Json
            $o1.ok -eq $true -and $o2.ok -eq $true -and
                $o1.tool -eq 'logx' -and $o1.version -eq '0.11.3' -and
                $o2.version -eq '0.11.3' -and
                @($o1.result.events).Count -eq 1 -and @($o2.result.events).Count -eq 1
        }

    Invoke-Case -Name '--json -f --regex 每行带 regex' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '--idle-timeout', '500ms', '--regex', '^(started|retrying)$', $logxApp) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -ne 2) { return $false }
            $o1 = $lines[0] | ConvertFrom-Json
            $o2 = $lines[1] | ConvertFrom-Json
            $o1.ok -eq $true -and $o2.ok -eq $true -and
                $o1.result.regex -eq '^(started|retrying)$' -and $o2.result.regex -eq '^(started|retrying)$' -and
                $o1.result.matched -eq 1 -and $o2.result.matched -eq 2 -and
                @($o1.result.events)[0].message -eq 'started' -and @($o2.result.events)[0].message -eq 'retrying'
        }

    Invoke-Case -Name '目录递归 --json' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', $LogxDir) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $evPaths = @($o.result.events | ForEach-Object { $_.path })
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and $o.result.matched -gt 0 -and
                ($evPaths | Where-Object { $_ -like '*app.log' }).Count -ge 1
        }

    Invoke-Case -Name '-f stdin EOF 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('-f', '-') `
        -StdIn @('2026-07-27T17:10:00Z INFO started') `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r) $r.StdOut -match "`tinfo`tstarted" }

    # 合成两行：第二行末尾有一个空格。不读真实日志。
    $logxContDir = Join-Path ([System.IO.Path]::GetTempPath()) 'xutils-logx-smoke'
    New-Item -ItemType Directory -Force -Path $logxContDir | Out-Null
    $logxCont = Join-Path $logxContDir 'continuation-trail.log'
    $logxContBody = "2026-10-24T00:00:00Z INFO parent`n    child "
    [System.IO.File]::WriteAllText($logxCont, $logxContBody)

    Invoke-Case -Name '续行 message 保留尾部空白' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', $logxCont) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $child = @($o.result.events)[1]
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and
                @($o.result.events)[0].message -eq 'parent' -and
                $child.message -eq '    child ' -and $child.raw -eq '    child ' -and
                $child.message.EndsWith(' ')
        }

    Invoke-Case -Name '续行尾空格 --regex 命中 1' -Exe $Logx -Expect 0 `
        -CliArgs @('--regex', ' $', '--json', $logxCont) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and $o.result.regex -eq ' $' -and
                $o.result.matched -eq 1 -and @($o.result.events).Count -eq 1 -and
                @($o.result.events)[0].message -eq '    child '
        }

    Invoke-Case -Name '续行尾空格 --json -f 可结束' -Exe $Logx -Expect 0 `
        -CliArgs @('--json', '-f', '--idle-timeout', '500ms', '--regex', ' $', $logxCont) `
        -RequiresPath $Logx -SkipReason $LogxSkipReason `
        -Validate { param($r)
            $lines = @($r.StdOut -split "(`r`n|`n)" | Where-Object { $_.Trim() -ne '' })
            if ($lines.Count -ne 1) { return $false }
            $o = $lines[0] | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.11.3' -and
                $o.result.matched -eq 1 -and $o.result.regex -eq ' $' -and
                @($o.result.events)[0].message -eq '    child '
        }
}

# ---------------------------------------------------------------- driftx 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只改 driftx。
# snapshot / probe-version / check 使用自建 stub 与清空后的子进程环境，不读取真实环境，不运行真实 git/go。
# Invoke-Case 的 -Environment 仅在本段传入；其他工具不传，仍继承原环境。

if ($needDriftx) {
    function New-DriftxSmokeStubBin {
        param([Parameter(Mandatory)][string] $Root)
        $src = Join-Path $Root 'stubsrc'
        $bin = Join-Path $Root 'bin'
        New-Item -ItemType Directory -Force -Path $src, $bin | Out-Null
        $code = @'
package main

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

func main() {
	name := strings.TrimSuffix(strings.ToLower(filepath.Base(os.Args[0])), ".exe")
	if len(os.Args) > 1 && (os.Args[1] == "--version" || os.Args[1] == "version") {
		fmt.Printf("driftx-stub %s 1.0.0\n", name)
		return
	}
	os.Exit(2)
}
'@
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText((Join-Path $src 'main.go'), $code, $utf8)
        Push-Location $src
        try {
            & go mod init example.com/driftxstub | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "driftx stub: go mod init 失败（$LASTEXITCODE）" }
            $out = Join-Path $bin ($(if ($IsWindows) { 'stub.exe' } else { 'stub' }))
            & go build -trimpath -o $out .
            if ($LASTEXITCODE -ne 0) { throw "driftx stub: go build 失败（$LASTEXITCODE）" }
        }
        finally {
            Pop-Location
        }
        $ext = $IsWindows ? '.exe' : ''
        foreach ($name in @('git', 'go', 'python', 'python3', 'node', 'dotnet', 'cmake', 'gcc', 'docker', 'pwsh')) {
            $dest = Join-Path $bin ($name + $ext)
            Copy-Item -LiteralPath $out -Destination $dest -Force
            if (-not $IsWindows) {
                & chmod +x $dest
                if ($LASTEXITCODE -ne 0) { throw "chmod $dest 失败" }
            }
        }
        return $bin
    }

    function New-DriftxSmokeEnv {
        param([Parameter(Mandatory)][string] $StubBin, [Parameter(Mandatory)][string] $Root)
        $homeDir = Join-Path $Root 'home'
        $tempDir = Join-Path $Root 'tmp'
        New-Item -ItemType Directory -Force -Path $homeDir, $tempDir | Out-Null
        $map = @{
            'PATH'               = $StubBin
            'HOME'               = $homeDir
            'USERPROFILE'        = $homeDir
            'USER'               = 'driftx-smoke'
            'USERNAME'           = 'driftx-smoke'
            'TEMP'               = $tempDir
            'TMP'                = $tempDir
            'GOPATH'             = (Join-Path $Root 'gopath')
            'DRIFTX_SMOKE_SYNTH' = '1'
        }
        if ($IsWindows) {
            $map['PATHEXT'] = '.COM;.EXE;.BAT;.CMD'
            foreach ($key in @('SYSTEMROOT', 'WINDIR', 'SYSTEMDRIVE')) {
                $val = [System.Environment]::GetEnvironmentVariable($key)
                if ($val) { $map[$key] = $val }
            }
        }
        return $map
    }

    Write-Section 'driftx'

    $driftxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("driftx-smoke-" + [guid]::NewGuid().ToString('N'))
    $driftxEnv = $null
    $driftxStub = $null
    try {
        [void](New-Item -ItemType Directory -Path $driftxTmp -Force)
        $driftxReady = $Driftx -and (Test-Path -LiteralPath $Driftx)
        if ($driftxReady) {
            if (-not (Get-Command go -ErrorAction SilentlyContinue)) {
                $driftxReady = $false
                $DriftxSkipReason = '无法构建 driftx 合成 stub（go 不可用），不读取真实环境'
            }
            else {
                $driftxStub = New-DriftxSmokeStubBin -Root $driftxTmp
                $driftxEnv = New-DriftxSmokeEnv -StubBin $driftxStub -Root $driftxTmp
            }
        }
        $driftxCase = @{ Exe = $Driftx; RequiresPath = $Driftx; SkipReason = $DriftxSkipReason }
        if ($null -ne $driftxEnv) { $driftxCase.Environment = $driftxEnv }

        Invoke-Case @driftxCase -Name '--version 输出' -Expect 0 `
            -CliArgs @('--version') `
            -Validate { param($r) $r.StdOut.TrimEnd() -eq 'driftx 0.7.0' }

        Invoke-Case @driftxCase -Name '--help 含任务示例' -Expect 0 `
            -CliArgs @('--help') `
            -Validate { param($r) $r.StdOut -match '示例' -and $r.StdOut -match 'driftx snapshot env.json' -and $r.StdOut -match 'driftx check env.json' -and $r.StdOut -match 'driftx snapshot --help' -and $r.StdOut -match '变量原值' }

        Invoke-Case @driftxCase -Name 'snapshot 帮助含采集示例' -Expect 0 `
            -CliArgs @('snapshot', 'env.json', '--help') `
            -Validate { param($r) $r.StdOut -match 'driftx snapshot --scope path env.json' -and $r.StdOut -match 'driftx snapshot --scope tools --probe-version env.json' -and $r.StdOut -match 'driftx snapshot --scope tools --tools-file extra.txt env.json' -and $r.StdOut -match 'driftx snapshot --scope env --vars-file vars.txt env.json' }

        Invoke-Case @driftxCase -Name 'diff 帮助含比较示例' -Expect 0 `
            -CliArgs @('diff', 'before.json', 'after.json', '--help') `
            -Validate { param($r) $r.StdOut -match 'driftx diff before.json after.json' -and $r.StdOut -match 'driftx diff --scope path before.json after.json' -and $r.StdOut -notmatch '--probe-version' }

        Invoke-Case @driftxCase -Name 'check 帮助含对照示例' -Expect 0 `
            -CliArgs @('check', 'env.json', '--help') `
            -Validate { param($r) $r.StdOut -match 'driftx check env.json' -and $r.StdOut -match 'driftx check --scope path env.json' -and $r.StdOut -match '不会从空数组猜测' -and $r.StdOut -match 'driftx check --scope env --vars-file vars.txt env.json' -and $r.StdOut -notmatch '--dry-run' }
        $captureCase = @{ Exe = $Driftx; RequiresPath = $Driftx; SkipReason = $DriftxSkipReason }
        if ($null -ne $driftxEnv) {
            $captureCase.Environment = $driftxEnv
        }
        else {
            $captureCase.RequiresPath = Join-Path $driftxTmp 'driftx-stub-missing'
            $captureCase.SkipReason = '无合成 stub，跳过会读取环境的 driftx 用例'
        }
        $driftxLeftHash = $null
        $left = Join-Path $driftxTmp 'before.json'
        $right = Join-Path $driftxTmp 'after.json'
        if ($null -ne $driftxEnv) { Push-Location $driftxEnv['HOME'] }
        try {
        $snap = Join-Path $driftxTmp 'env.json'
        Invoke-Case @captureCase -Name 'snapshot 写出 JSON' -Expect 0 `
            -CliArgs @('--json', 'snapshot', $snap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $user = @($o.result.snapshot.env) | Where-Object { $_.name -eq 'USERNAME' } | Select-Object -First 1
                $git = @($o.result.snapshot.tools) | Where-Object { $_.name -eq 'git' } | Select-Object -First 1
                $o.ok -eq $true -and $o.tool -eq 'driftx' -and $o.command -eq 'snapshot' -and
                    $o.version -eq '0.7.0' -and $null -eq $o.error -and
                    $o.result.written -eq $true -and $o.result.snapshot.schema -eq 'driftx.snapshot.v1' -and
                    (@($o.result.scope) -join ',') -eq 'path,tools,env' -and
                    @($o.result.snapshot.path).Count -eq 1 -and @($o.result.snapshot.path)[0] -eq $driftxStub -and
                    $user.set -eq $true -and $user.value -eq 'driftx-smoke' -and
                    $git.found -eq $true -and $null -eq $git.version -and
                    (Test-Path -LiteralPath $snap)
            }

        Invoke-Case @captureCase -Name 'snapshot before.json' -Expect 0 `
            -CliArgs @('snapshot', $left)
        Invoke-Case @captureCase -Name 'snapshot after.json' -Expect 0 `
            -CliArgs @('snapshot', $right)
        Invoke-Case @captureCase -Name 'diff 无差异退出 0' -Expect 0 `
            -CliArgs @('diff', $left, $right) `
            -Validate { param($r) $r.StdOut -match 'identical  true' }

        $scoped = Join-Path $driftxTmp 'scoped.json'
        Invoke-Case @captureCase -Name 'snapshot --scope path' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--scope', 'path', $scoped) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.version -eq '0.7.0' -and
                    (@($o.result.scope) -join ',') -eq 'path' -and
                    @($o.result.snapshot.tools).Count -eq 0 -and
                    @($o.result.snapshot.env).Count -eq 0
            }

        if ($driftxReady -and (Test-Path -LiteralPath $right)) {
            $rightDoc = Get-Content -Raw -LiteralPath $right | ConvertFrom-Json
            if ($rightDoc.env -and @($rightDoc.env).Count -gt 0) {
                $rightDoc.env[0].set = $true
                $rightDoc.env[0].value = 'driftx-smoke-scope'
                $utf8 = New-Object System.Text.UTF8Encoding $false
                [System.IO.File]::WriteAllText($right, ($rightDoc | ConvertTo-Json -Depth 8), $utf8)
            }
        }
        Invoke-Case @captureCase -Name 'diff --scope path 忽略 env 差异' -Expect 0 `
            -CliArgs @('diff', '--scope', 'path', $left, $right) `
            -Validate { param($r) $r.StdOut -match 'identical  true' }
        Invoke-Case @captureCase -Name 'diff 全开检出 env 差异退出 1' -Expect 1 `
            -CliArgs @('diff', $left, $right)

        $probeSnap = Join-Path $driftxTmp 'tools-version.json'
        Invoke-Case @captureCase -Name 'snapshot --scope tools --probe-version' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--scope', 'tools', '--probe-version', $probeSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                if (-not ($o.ok -eq $true -and $o.version -eq '0.7.0' -and (@($o.result.scope) -join ',') -eq 'tools')) {
                    return $false
                }
                $tools = @($o.result.snapshot.tools)
                $gitTool = $tools | Where-Object { $_.name -eq 'git' } | Select-Object -First 1
                $goTool = $tools | Where-Object { $_.name -eq 'go' } | Select-Object -First 1
                return [bool]($gitTool -and $gitTool.found -eq $true -and "$($gitTool.version)" -eq 'driftx-stub git 1.0.0' -and
                    $goTool -and $goTool.found -eq $true -and "$($goTool.version)" -eq 'driftx-stub go 1.0.0')
            }

        $toolsFile = Join-Path $driftxTmp 'extra.txt'
        $utf8NoBom = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText($toolsFile, "# smoke extra`r`n`r`ngit`r`n", $utf8NoBom)
        $toolsSnap = Join-Path $driftxTmp 'tools-file.json'
        Invoke-Case @captureCase -Name 'snapshot --scope tools --tools-file 含 git' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--scope', 'tools', '--tools-file', $toolsFile, $toolsSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                if (-not ($o.ok -eq $true -and $o.version -eq '0.7.0' -and (@($o.result.scope) -join ',') -eq 'tools')) {
                    return $false
                }
                $tools = @($o.result.snapshot.tools)
                $gitTool = $tools | Where-Object { $_.name -eq 'git' } | Select-Object -First 1
                return [bool]($gitTool -and $gitTool.found -eq $true -and $null -eq $gitTool.version -and $tools.Count -eq 10)
            }
        $varsFile = Join-Path $driftxTmp 'vars.txt'
        [System.IO.File]::WriteAllText($varsFile, "# synthetic variables`r`nDRIFTX_SMOKE_SYNTH`r`nDRIFTX_SMOKE_EMPTY`r`nDRIFTX_SMOKE_UNSET`r`nDRIFTX_SMOKE_SYNTH`r`n", $utf8NoBom)
        if ($null -ne $driftxEnv) { $driftxEnv['DRIFTX_SMOKE_EMPTY'] = '' }
        $varsSnap = Join-Path $driftxTmp 'vars.json'
        Invoke-Case @captureCase -Name 'snapshot --vars-file 追加合成变量' -Expect 0 `
            -CliArgs @('--json', 'snapshot', '--scope', 'env', '--vars-file', $varsFile, $varsSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $entries = @($o.result.snapshot.env)
                $o.ok -eq $true -and $o.version -eq '0.7.0' -and $entries.Count -eq 19 -and
                    $entries[16].name -eq 'DRIFTX_SMOKE_SYNTH' -and $entries[16].value -eq '1' -and
                    $entries[17].set -eq $true -and $entries[17].value -eq '' -and
                    $entries[18].set -eq $false -and $null -eq $entries[18].value
            }
        Invoke-Case @captureCase -Name 'check --vars-file 相同且不写盘' -Expect 0 `
            -CliArgs @('--json', 'check', '--scope', 'env', '--vars-file', $varsFile, $varsSnap) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.diff.identical -eq $true -and $o.result.diff.right -eq 'current'
            }
        Invoke-Case @captureCase -Name 'diff 忽略不存在的 vars-file' -Expect 0 `
            -CliArgs @('diff', '--vars-file', (Join-Path $driftxTmp 'missing-vars.txt'), $varsSnap, $varsSnap)
        $badVars = Join-Path $driftxTmp 'bad-vars.txt'
        [System.IO.File]::WriteAllText($badVars, 'PATH', $utf8NoBom)
        Invoke-Case @captureCase -Name 'env scope 关闭仍校验 vars-file' -Expect 3 `
            -CliArgs @('snapshot', '--scope', 'path', '--vars-file', $badVars, (Join-Path $driftxTmp 'unused-vars.json'))
        Invoke-Case @captureCase -Name 'vars-file 显式空路径退出 3' -Expect 3 `
            -CliArgs @('snapshot', '--vars-file=', (Join-Path $driftxTmp 'unused-empty-vars.json'))

        $missingTools = Join-Path $driftxTmp 'no-such-tools.txt'
        Invoke-Case @captureCase -Name 'snapshot --tools-file 缺文件退出 4' -Expect 4 `
            -CliArgs @('snapshot', '--scope', 'tools', '--tools-file', $missingTools, (Join-Path $driftxTmp 'unused.json'))

        if (Test-Path -LiteralPath $left) {
            $driftxLeftHash = (Get-FileHash -LiteralPath $left -Algorithm SHA256).Hash
        }
        Invoke-Case @captureCase -Name 'check 人类轨相同' -Expect 0 `
            -CliArgs @('check', $left) `
            -Validate { param($r) $r.StdOut -match 'baseline' -and $r.StdOut -match 'current    current' -and $r.StdOut -match 'identical  true' }
        Invoke-Case @captureCase -Name 'check JSON 相同' -Expect 0 `
            -CliArgs @('--json', 'check', $left) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'check' -and $o.version -eq '0.7.0' -and
                    $o.result.probe_version -eq $false -and $o.result.diff.right -eq 'current' -and
                    $o.result.diff.identical -eq $true -and $null -eq $o.error
            }
        Invoke-Case @captureCase -Name 'check quiet 相同' -Expect 0 `
            -CliArgs @('-q', 'check', $left) `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
        $differ = $null
        if ($null -ne $driftxEnv) {
            $differ = @{}
            foreach ($key in $driftxEnv.Keys) { $differ[$key] = $driftxEnv[$key] }
            $differ['HOME'] = Join-Path $driftxTmp 'home-other'
        }
        $differCase = @{ Exe = $Driftx; RequiresPath = $captureCase.RequiresPath; SkipReason = $captureCase.SkipReason }
        if ($null -ne $differ) { $differCase.Environment = $differ }
        Invoke-Case @differCase -Name 'check JSON 有差异' -Expect 1 `
            -CliArgs @('--json', 'check', $left) `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $hit = @($o.result.diff.env) | Where-Object { $_.name -eq 'HOME' } | Select-Object -First 1
                $o.ok -eq $false -and $o.command -eq 'check' -and $o.error.code -eq 'not_identical' -and
                    $null -ne $o.result -and $o.result.diff.right -eq 'current' -and $null -ne $hit
            }
        Invoke-Case @differCase -Name 'check quiet 有差异' -Expect 1 `
            -CliArgs @('-q', 'check', $left) `
            -Validate { param($r) $r.StdOut -match 'env HOME' }
        $bad = Join-Path $driftxTmp 'bad.json'
        [System.IO.File]::WriteAllText($bad, '{')
        Invoke-Case @captureCase -Name 'check 坏基线退出 3' -Expect 3 `
            -CliArgs @('check', '--tools-file', $missingTools, $bad)
        Invoke-Case @captureCase -Name 'check 缺基线退出 4' -Expect 4 `
            -CliArgs @('check', (Join-Path $driftxTmp 'missing-baseline.json'))
        Invoke-Case @captureCase -Name 'check 目录退出 3' -Expect 3 `
            -CliArgs @('check', $driftxTmp)
        Invoke-Case @captureCase -Name 'check 缺参退出 2' -Expect 2 `
            -CliArgs @('check')
        }
        finally {
            if ($null -ne $driftxEnv) { Pop-Location }
        }
        if ($driftxLeftHash -and (Test-Path -LiteralPath $left)) {
            $afterHash = (Get-FileHash -LiteralPath $left -Algorithm SHA256).Hash
            if ($afterHash -ne $driftxLeftHash) { throw 'driftx check 改写了基线' }
        }
        if (Test-Path -LiteralPath (Join-Path $driftxTmp 'current')) {
            throw 'driftx check 把 current 写成了文件'
        }
    }
    finally {
        if (Test-Path -LiteralPath $driftxTmp) {
            Remove-Item -LiteralPath $driftxTmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- hashx 用例

if ($needHashx) {
    Write-Section 'hashx'

    $hashxMain = Join-Path $Tree 'src\main.cpp'
    $hashxHex = 'deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196'

    Invoke-Case -Name '-V 输出版本' -Exe $Hashx -Expect 0 `
        -CliArgs @('-V') -UseArgumentList `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match '^hashx 0\.13\.0\r?\n$' }

    foreach ($shell in @('bash', 'zsh', 'pwsh')) {
        Invoke-Case -Name "completion $shell 静态工件" -Exe $Hashx -Expect 0 `
            -CliArgs @('completion', $shell) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'hashx' -and $r.StdOut -match 'blake3' -and [string]::IsNullOrEmpty($r.StdErr) }
    }
    Invoke-Case -Name 'man 静态 roff' -Exe $Hashx -Expect 0 `
        -CliArgs @('man') -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match '\.TH HASHX' -and $r.StdOut -match '0\.13\.0' -and $r.StdOut -match '\.SH 退出状态' -and [string]::IsNullOrEmpty($r.StdErr) }
    Invoke-Case -Name 'completion 未知 shell' -Exe $Hashx -Expect 2 `
        -CliArgs @('completion', 'fish') -RequiresPath $Hashx -SkipReason $HashxSkipReason
    Invoke-Case -Name 'man 不支持 JSON' -Exe $Hashx -Expect 2 `
        -CliArgs @('man', '--json') -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }
    Invoke-Case -Name 'progress 重定向静默且 JSON 摘要不变' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--progress', '--json', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).result.files[0].hash -eq $hashxHex -and [string]::IsNullOrEmpty($r.StdErr) }
    Invoke-Case -Name 'help 含日常摘要与清单任务示例' -Exe $Hashx -Expect 0 `
        -CliArgs @('--help') -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match 'hashx samples/fixtures/tree/src/main.cpp' -and $r.StdOut -match 'hashx manifest' -and $r.StdOut -match 'hashx verify' }

    Invoke-Case -Name 'hash --json --files0-from 缺值 command=hash' -Exe $Hashx -Expect 2 `
        -CliArgs @('hash', '--json', '--files0-from') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'hash' -and $null -eq $o.result -and $o.error.code -eq 'usage_error' -and
                [string]::IsNullOrEmpty($r.StdErr)
        }

    Invoke-Case -Name '--json 在子命令前且 --files0-from 缺值 command=hash' -Exe $Hashx -Expect 2 `
        -CliArgs @('--json', 'hash', '--files0-from') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'hash' -and $null -eq $o.result -and $o.error.code -eq 'usage_error'
        }

    Invoke-Case -Name '--json 缺失默认文件 command=hash' -Exe $Hashx -Expect 4 `
        -CliArgs @('--json', 'not-a-subcommand') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'hash' -and $o.result.files[0].path -eq 'not-a-subcommand' -and $o.error.code -eq 'not_found'
        }

    Invoke-Case -Name 'hash 夹具 main.cpp' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match $hashxHex }

    $hashxBlake3 = '6c84de2fc78eac3b43babff520ef5cd691037576e0169a0d14dfd93ad91acd62'
    Invoke-Case -Name 'hash --algorithm blake3 夹具小文件' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--algorithm', 'blake3', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match $hashxBlake3 }

    Invoke-Case -Name 'compare 同文件 equal' -Exe $Hashx -Expect 0 `
        -CliArgs @('compare', $hashxMain, $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'equal' }

    Invoke-Case -Name 'hash --json ok=true' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--json', $hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'hashx' -and $o.command -eq 'hash' -and
                $o.result.files[0].hash -eq $hashxHex -and $o.result.files[0].size -eq 25
        }

    $hashxReadme = Join-Path $Tree 'docs\README.md'
    Invoke-Case -Name 'compare --fast 不同 size 退出 1' -Exe $Hashx -Expect 1 `
        -CliArgs @('compare', '--fast', $hashxMain, $hashxReadme) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'not equal' }

    Invoke-Case -Name 'compare --fast --json hash 为 null' -Exe $Hashx -Expect 1 `
        -CliArgs @('compare', '--fast', '--json', $hashxMain, $hashxReadme) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result.left.hash -and $null -eq $o.result.right.hash -and
                $o.result.equal -eq $false -and $o.ok -eq $false
        }

    $hashxGnuTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-gnu-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxGnuTmp | Out-Null
    try {
        $gnuFile = Join-Path $hashxGnuTmp 'sums.txt'
        $gnuLine = '{0}  {1}' -f $hashxHex, $hashxMain
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText($gnuFile, ($gnuLine + "`n"), $utf8)
        Invoke-Case -Name 'verify GNU 两空格清单' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', $gnuFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }

        $gnuStar = Join-Path $hashxGnuTmp 'sums-star.txt'
        $gnuStarLine = '{0} *{1}' -f $hashxHex, $hashxMain
        [System.IO.File]::WriteAllText($gnuStar, ($gnuStarLine + "`n"), $utf8)
        Invoke-Case -Name 'verify GNU 星号清单' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', $gnuStar) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'OK' }
    }
    finally {
        foreach ($name in @('sums.txt', 'sums-star.txt')) { [IO.File]::Delete((Join-Path $hashxGnuTmp $name)) }
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxGnuTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxGnuTmp, $false)
        }
    }

    if ($Hashx -and (Test-Path -LiteralPath $Hashx)) {
        $hashxManLines = @(& $Hashx @('manifest', '--json', $Tree) 2>$script:StdErrFile)
        $hashxManCode = $LASTEXITCODE
        $script:Results.Add([pscustomobject]@{
            Name = 'manifest --json 管道生产者'
            Command = "hashx manifest --json $Tree"
            Expected = '0'
            Actual = "$hashxManCode"
            Status = $(if ($hashxManCode -eq 0) { 'PASS' } else { 'FAIL' })
            Summary = ''
            Note = $(if ($hashxManCode -eq 0) { '' } else { '生产者失败，不把消费者当成管道成功' })
            StdOut = ''
            StdErr = ''
        })
        if ($hashxManCode -eq 0) {
            Invoke-Case -Name 'verify - JSON stdin' -Exe $Hashx -Expect 0 `
                -CliArgs @('verify', '-') -StdIn $hashxManLines `
                -RequiresPath $Hashx -SkipReason $HashxSkipReason `
                -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }
        }
    }
    else {
        Invoke-Case -Name 'verify - JSON stdin' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', '-') `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason
    }

    $hashxGnuStdin = '{0}  {1}' -f $hashxHex, $hashxMain
    Invoke-Case -Name 'verify - GNU stdin' -Exe $Hashx -Expect 0 `
        -CliArgs @('verify', '-') -StdIn @($hashxGnuStdin) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }

    $hashxListTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-list-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxListTmp | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $listFile = Join-Path $hashxListTmp 'paths.txt'
        [System.IO.File]::WriteAllText($listFile, ($hashxMain + "`r`n" + $hashxReadme + "`n" + $hashxMain + "`n"), $utf8)
        Invoke-Case -Name 'hash --files-from 清单文件保序保重复' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--files-from', $listFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_ -ne '' })
                $lines.Count -eq 3 -and $lines[0] -eq ('{0}  {1}' -f $hashxHex, $hashxMain) -and
                    $lines[1].EndsWith('  ' + $hashxReadme) -and $lines[2] -eq $lines[0]
            }

        Invoke-Case -Name 'hash --files-from --json' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--json', '--files-from', $listFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'hash' -and @($o.result.files).Count -eq 3 -and
                    $o.result.files[0].path -eq $hashxMain -and $o.result.files[0].hash -eq $hashxHex
            }

        Invoke-Case -Name 'hash --files-from 清单不存在退出 4' -Exe $Hashx -Expect 4 `
            -CliArgs @('hash', '--json', '--files-from', (Join-Path $hashxListTmp 'missing.txt')) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'not_found'
            }

        Invoke-Case -Name 'hash --files-from 与位置路径混用退出 2' -Exe $Hashx -Expect 2 `
            -CliArgs @('hash', '--files-from', $listFile, $hashxMain) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        [IO.File]::Delete((Join-Path $hashxListTmp 'paths.txt'))
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxListTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxListTmp, $false)
        }
    }

    Invoke-Case -Name 'hash --files-from - stdin 清单' -Exe $Hashx -Expect 0 `
        -CliArgs @('hash', '--files-from', '-') -StdIn @($hashxMain) `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq ('{0}  {1}' -f $hashxHex, $hashxMain) }

    Invoke-Case -Name 'hash --files-from - 记录为 - 退出 3' -Exe $Hashx -Expect 3 `
        -CliArgs @('hash', '--json', '--files-from', '-') -StdIn @('-') `
        -RequiresPath $Hashx -SkipReason $HashxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $null -eq $o.result -and $o.error.code -eq 'invalid_input'
        }

    $hashxZeroTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-zero-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxZeroTmp | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $zeroFile = Join-Path $hashxZeroTmp 'paths0.bin'
        $zeroBody = $utf8.GetBytes($hashxMain + "`0" + $hashxReadme + "`0" + $hashxMain + "`0")
        [System.IO.File]::WriteAllBytes($zeroFile, $zeroBody)
        Invoke-Case -Name 'hash --files0-from 清单文件保序保重复' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--files0-from', $zeroFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $lines = @($r.StdOut -split "`r?`n" | Where-Object { $_ -ne '' })
                $lines.Count -eq 3 -and $lines[0] -eq ('{0}  {1}' -f $hashxHex, $hashxMain) -and
                    $lines[1].EndsWith('  ' + $hashxReadme) -and $lines[2] -eq $lines[0]
            }

        Invoke-Case -Name 'hash --files0-from --json' -Exe $Hashx -Expect 0 `
            -CliArgs @('hash', '--json', '--files0-from', $zeroFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'hash' -and @($o.result.files).Count -eq 3 -and
                    $o.result.files[0].path -eq $hashxMain -and $o.result.files[0].hash -eq $hashxHex -and
                    $o.result.files[2].path -eq $hashxMain
            }

        $truncated = $utf8.GetBytes($hashxMain)
        $badFile = Join-Path $hashxZeroTmp 'no-nul.bin'
        [System.IO.File]::WriteAllBytes($badFile, $truncated)
        Invoke-Case -Name 'hash --files0-from 缺少末尾 NUL 退出 3' -Exe $Hashx -Expect 3 `
            -CliArgs @('hash', '--json', '--files0-from', $badFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'invalid_input'
            }

        Invoke-Case -Name 'hash --files0-from 清单不存在退出 4' -Exe $Hashx -Expect 4 `
            -CliArgs @('hash', '--json', '--files0-from', (Join-Path $hashxZeroTmp 'missing.bin')) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $null -eq $o.result -and $o.error.code -eq 'not_found'
            }

        Invoke-Case -Name 'hash --files0-from 与位置路径混用退出 2' -Exe $Hashx -Expect 2 `
            -CliArgs @('hash', '--files0-from', $zeroFile, $hashxMain) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

        Invoke-Case -Name 'hash --files0-from 与 --files-from 混用退出 2' -Exe $Hashx -Expect 2 `
            -CliArgs @('hash', '--files-from', $zeroFile, '--files0-from', $zeroFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        foreach ($name in @('paths0.bin', 'no-nul.bin')) { [IO.File]::Delete((Join-Path $hashxZeroTmp $name)) }
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxZeroTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxZeroTmp, $false)
        }
    }

    if ($Hashx) {
        $binCases = @(
            @{ Name = 'hash --files0-from - 二进制 stdin'; Payload = $utf8.GetBytes($hashxMain + "`0"); Expect = 0 },
            @{ Name = 'hash --files0-from - 0x1A 后仍读取并拒绝坏末记录'; Payload = $utf8.GetBytes($hashxMain + "`0" + [char]0x1A); Expect = 3 }
        )
        foreach ($bin in $binCases) {
            $psi = [System.Diagnostics.ProcessStartInfo]::new()
            $psi.FileName = $Hashx
            $psi.UseShellExecute = $false
            $psi.CreateNoWindow = $true
            $psi.RedirectStandardInput = $true
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.ArgumentList.Add('hash')
            $psi.ArgumentList.Add('--json')
            $psi.ArgumentList.Add('--files0-from')
            $psi.ArgumentList.Add('-')
            $proc = [System.Diagnostics.Process]::Start($psi)
            $proc.StandardInput.BaseStream.Write($bin.Payload, 0, $bin.Payload.Length)
            $proc.StandardInput.Close()
            $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
            $stderrTask = $proc.StandardError.ReadToEndAsync()
            $finished = $proc.WaitForExit(10000)
            if (-not $finished) {
                try { $proc.Kill($true) } catch { }
                $proc.WaitForExit(2000)
            }
            [void][System.Threading.Tasks.Task]::WaitAll(@($stdoutTask, $stderrTask), 2000)
            $actual = if ($finished) { $proc.ExitCode } else { 124 }
            $stdout = $stdoutTask.Result
            $status = if ($actual -eq $bin.Expect) { 'PASS' } else { 'FAIL' }
            $note = ''
            if ($status -eq 'PASS') {
                try {
                    $o = $stdout | ConvertFrom-Json
                    if ($bin.Expect -eq 0) {
                        if (-not ($o.ok -eq $true -and $o.result.files[0].path -eq $hashxMain -and $o.result.files[0].hash -eq $hashxHex)) {
                            $status = 'FAIL'
                            $note = '退出码正确但 JSON 不是预期路径摘要'
                        }
                    }
                    elseif ($null -ne $o.result -or $o.error.code -ne 'invalid_input') {
                        $status = 'FAIL'
                        $note = '0x1A 之后应整份拒绝且 result 为 null'
                    }
                }
                catch {
                    $status = 'FAIL'
                    $note = "输出校验异常：$($_.Exception.Message)"
                }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $bin.Name
                Command = "$Hashx hash --json --files0-from - <binary>"
                Expected = [string]$bin.Expect
                Actual = [string]$actual
                Status = $status
                Summary = (($stdout -split "`r?`n" | Where-Object { $_ }) | Select-Object -First 1)
                Note = $note
                StdOut = $stdout
                StdErr = $stderrTask.Result
            })
            $proc.Dispose()
        }
    }

    $hashxStrictTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-strict-" + [guid]::NewGuid().ToString('N'))
    $hashxStrictTree = Join-Path $hashxStrictTmp 'tree'
    New-Item -ItemType Directory -Path $hashxStrictTree | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $keep = Join-Path $hashxStrictTree 'keep.txt'
        [System.IO.File]::WriteAllText($keep, "keep`n", $utf8)
        $manFile = Join-Path $hashxStrictTmp 'tree.hashes.json'
        if ($Hashx) {
            $manOut = & $Hashx @('manifest', '--json', $hashxStrictTree) 2>$null
            [System.IO.File]::WriteAllText($manFile, ((@($manOut) -join "`n") + "`n"), $utf8)
        }
        $extra = Join-Path $hashxStrictTree 'extra.bin'
        [System.IO.File]::WriteAllText($extra, "extra`n", $utf8)

        Invoke-Case -Name 'verify 缺省忽略多余文件' -Exe $Hashx -Expect 0 `
            -CliArgs @('verify', '--root', $hashxStrictTree, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'OK' -and $r.StdOut -notmatch 'FAILED' }

        Invoke-Case -Name 'verify --strict 多余文件退出 1' -Exe $Hashx -Expect 1 `
            -CliArgs @('verify', '--strict', '--root', $hashxStrictTree, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r) $r.StdOut -match 'FAILED' -and $r.StdOut -match 'extra.bin' }

        Invoke-Case -Name 'verify --strict --json status=extra' -Exe $Hashx -Expect 1 `
            -CliArgs @('verify', '--strict', '--json', '--root', $hashxStrictTree, $manFile) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $extraRow = @($o.result.files | Where-Object { $_.status -eq 'extra' })
                $o.ok -eq $false -and $o.error.code -eq 'verify_failed' -and
                    $o.result.extra -ge 1 -and $extraRow.Count -ge 1 -and
                    $extraRow[0].error.code -eq 'extra'
            }
    }
    finally {
        foreach ($name in @('keep.txt', 'extra.bin')) { [IO.File]::Delete((Join-Path $hashxStrictTree $name)) }
        [IO.File]::Delete((Join-Path $hashxStrictTmp 'tree.hashes.json'))
        foreach ($directory in @($hashxStrictTree, $hashxStrictTmp)) {
            if (-not [IO.Directory]::EnumerateFileSystemEntries($directory).GetEnumerator().MoveNext()) {
                [IO.Directory]::Delete($directory, $false)
            }
        }
    }

    $hashxFollowTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-follow-" + [guid]::NewGuid().ToString('N'))
    $hashxFollowTree = Join-Path $hashxFollowTmp 'tree'
    $hashxFollowReal = Join-Path $hashxFollowTree 'real'
    $hashxFollowLink = Join-Path $hashxFollowTree 'via-link'
    New-Item -ItemType Directory -Path $hashxFollowReal | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText((Join-Path $hashxFollowReal 'payload.txt'), "follow-payload`n", $utf8)
        $linkOk = $false
        try {
            if ($IsWindows) {
                [void](New-Item -ItemType Junction -Path $hashxFollowLink -Target $hashxFollowReal)
            } else {
                [void][IO.Directory]::CreateSymbolicLink($hashxFollowLink, 'real')
            }
            $linkOk = Test-Path -LiteralPath $hashxFollowLink
        } catch {
            $linkOk = $false
        }
        $followReq = $Hashx
        $followSkip = $HashxSkipReason
        if ($Hashx -and -not $linkOk) {
            $followReq = Join-Path $hashxFollowTmp '__no_junction__'
            $followSkip = '无法创建隔离 junction/symlink，manifest --follow 用例跳过'
        }

        Invoke-Case -Name 'manifest --follow 进入 junction' -Exe $Hashx -Expect 0 `
            -CliArgs @('manifest', '--follow', '--json', $hashxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.files | ForEach-Object { $_.path })
                $o.ok -eq $true -and ($paths -contains 'via-link/payload.txt') -and
                    ($paths -contains 'real/payload.txt')
            }

        Invoke-Case -Name 'manifest 缺省不进入 junction' -Exe $Hashx -Expect 1 `
            -CliArgs @('manifest', '--json', $hashxFollowTree) `
            -RequiresPath $followReq -SkipReason $followSkip `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.files | ForEach-Object { $_.path })
                $o.ok -eq $false -and ($paths -notcontains 'via-link/payload.txt')
            }
    }
    finally {
        $link = Get-Item -LiteralPath $hashxFollowLink -Force -ErrorAction SilentlyContinue
        if ($link) {
            if (-not ($link.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $link.ResolveLinkTarget($true).FullName -ne $hashxFollowReal) { throw 'hashx 夹具链接或目标发生变化，保留现场' }
            [IO.Directory]::Delete($hashxFollowLink, $false)
        }
        [IO.File]::Delete((Join-Path $hashxFollowReal 'payload.txt'))
        foreach ($directory in @($hashxFollowReal, $hashxFollowTree, $hashxFollowTmp)) {
            if (-not [IO.Directory]::EnumerateFileSystemEntries($directory).GetEnumerator().MoveNext()) {
                [IO.Directory]::Delete($directory, $false)
            }
        }
    }

    $hashxDupTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-dup-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $hashxDupTmp | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $dupA = Join-Path $hashxDupTmp 'a.txt'
        $dupB = Join-Path $hashxDupTmp 'b.txt'
        $dupUnique = Join-Path $hashxDupTmp 'unique.bin'
        [System.IO.File]::WriteAllText($dupA, "dup-payload`n", $utf8)
        [System.IO.File]::WriteAllText($dupB, "dup-payload`n", $utf8)
        [System.IO.File]::WriteAllText($dupUnique, "only-once`n", $utf8)

        Invoke-Case -Name 'duplicates 两份相同内容' -Exe $Hashx -Expect 0 `
            -CliArgs @('duplicates', $hashxDupTmp) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $r.StdOut -match 'a\.txt' -and $r.StdOut -match 'b\.txt' -and $r.StdOut -notmatch 'unique\.bin'
            }

        Invoke-Case -Name 'duplicates --quick --json 同组' -Exe $Hashx -Expect 0 `
            -CliArgs @('duplicates', '--quick', '--json', $hashxDupTmp) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $paths = @($o.result.groups[0].paths)
                $o.ok -eq $true -and $o.command -eq 'duplicates' -and $o.result.quick -eq $true -and
                    $o.result.groups.Count -eq 1 -and ($paths -contains 'a.txt') -and ($paths -contains 'b.txt')
            }
    }
    finally {
        foreach ($name in @('a.txt', 'b.txt', 'unique.bin')) { [IO.File]::Delete((Join-Path $hashxDupTmp $name)) }
        if (-not [IO.Directory]::EnumerateFileSystemEntries($hashxDupTmp).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($hashxDupTmp, $false)
        }
    }

    $hashxDiffTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("hashx-smoke-diff-" + [guid]::NewGuid().ToString('N'))
    $hashxDiffLeft = Join-Path $hashxDiffTmp 'left'
    $hashxDiffRight = Join-Path $hashxDiffTmp 'right'
    New-Item -ItemType Directory -Path $hashxDiffLeft | Out-Null
    New-Item -ItemType Directory -Path $hashxDiffRight | Out-Null
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText((Join-Path $hashxDiffLeft 'keep.txt'), "same`n", $utf8)
        [System.IO.File]::WriteAllText((Join-Path $hashxDiffRight 'keep.txt'), "same`n", $utf8)
        [System.IO.File]::WriteAllText((Join-Path $hashxDiffRight 'extra.txt'), "only-right`n", $utf8)

        Invoke-Case -Name 'diff 两棵树仅一文件不同' -Exe $Hashx -Expect 1 `
            -CliArgs @('diff', $hashxDiffLeft, $hashxDiffRight) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $r.StdOut -match 'added' -and $r.StdOut -match 'extra\.txt'
            }

        Invoke-Case -Name 'diff --json 仅 added extra.txt' -Exe $Hashx -Expect 1 `
            -CliArgs @('diff', '--json', $hashxDiffLeft, $hashxDiffRight) `
            -RequiresPath $Hashx -SkipReason $HashxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $added = @($o.result.added)
                $o.ok -eq $false -and $o.command -eq 'diff' -and $o.error.code -eq 'not_equal' -and
                    $added.Count -eq 1 -and ($added -contains 'extra.txt')
            }
    }
    finally {
        [IO.File]::Delete((Join-Path $hashxDiffLeft 'keep.txt'))
        foreach ($name in @('keep.txt', 'extra.txt')) { [IO.File]::Delete((Join-Path $hashxDiffRight $name)) }
        foreach ($directory in @($hashxDiffLeft, $hashxDiffRight, $hashxDiffTmp)) {
            if (-not [IO.Directory]::EnumerateFileSystemEntries($directory).GetEnumerator().MoveNext()) {
                [IO.Directory]::Delete($directory, $false)
            }
        }
    }
}

# ---------------------------------------------------------------- headx 用例

if ($needHeadx) {
    Write-Section 'headx'

    $headxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("headx-v014-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $headxTmp | Out-Null
    $headxReadme = Join-Path $Tree 'docs\README.md'
    $headxMain = Join-Path $Tree 'src\main.cpp'

    Invoke-Case -Name '-V 输出版本' -Exe $Headx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'headx 0\.14\.2' }

    Invoke-Case -Name '文本夹具 README.md' -Exe $Headx -Expect 0 `
        -CliArgs @($headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Kind:' -and $r.StdOut -match 'text' }

    Invoke-Case -Name '--json ok=true kind=text' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxMain) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'headx' -and $o.command -eq 'headx' -and
                $o.result.files[0].kind -eq 'text' -and $o.result.files[0].size -eq 25
        }

    $headxZipDir = Join-Path $headxTmp 'headx-v02-smoke'
    $headxZip = Join-Path $headxTmp 'headx-v02-smoke.zip'
    New-Item -ItemType Directory -Force -Path $headxZipDir | Out-Null
    Set-Content -LiteralPath (Join-Path $headxZipDir 'hello.txt') -Value 'hi' -NoNewline
    Compress-Archive -LiteralPath (Join-Path $headxZipDir 'hello.txt') -DestinationPath $headxZip
    Invoke-Case -Name '--entries 列出 zip 中央目录' -Exe $Headx -Expect 0 `
        -CliArgs @('--entries', '--json', $headxZip) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $names = @($o.result.files[0].zip.entries)
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'zip' -and $names -contains 'hello.txt'
        }

    # 最小 PNG：签名 + IHDR + IDAT(4) + IEND，CRC 填 0（--chunks 不校验）
    $headxPng = Join-Path $headxTmp 'headx-v03-smoke.png'
    $pngBytes = [byte[]]@(
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x04, 0x49, 0x44, 0x41, 0x54,
        0x01, 0x02, 0x03, 0x04, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44,
        0x00, 0x00, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxPng, $pngBytes)
    Invoke-Case -Name '--chunks 列出 png IHDR 之后的 chunk' -Exe $Headx -Expect 0 `
        -CliArgs @('--chunks', '--json', $headxPng) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $chunks = @($o.result.files[0].png.chunks)
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'png' -and
                $chunks.Count -eq 2 -and $chunks[0].type -eq 'IDAT' -and $chunks[0].length -eq 4 -and
                $chunks[1].type -eq 'IEND' -and $chunks[1].length -eq 0
        }

    # 产物自身只在 Windows 上是 PE；其它平台是 ELF / Mach-O，--pe 应拒绝
    if ($IsWindows) {
        Invoke-Case -Name '--pe 列出节表（产物自身）' -Exe $Headx -Expect 0 `
            -CliArgs @('--pe', '--json', $Headx) `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $secs = @($o.result.files[0].pe.sections)
                $o.ok -eq $true -and $o.result.files[0].kind -eq 'pe' -and $secs.Count -gt 0 -and
                    $null -ne $secs[0].name -and $null -ne $secs[0].virtual_size -and $null -ne $secs[0].raw_size
            }
    } else {
        Invoke-Case -Name '--pe 拒绝非 PE 产物自身' -Exe $Headx -Expect 3 `
            -CliArgs @('--pe', '--json', $Headx) `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.result.files[0].error.code -eq 'invalid_input'
            }
    }

    Invoke-Case -Name '--pe 用于非 PE 退出码 3' -Exe $Headx -Expect 3 `
        -CliArgs @('--pe', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason

    # 最小 thin Mach-O 64 LE：magic + arm64 cputype + filetype=execute
    $headxMacho = Join-Path $headxTmp 'headx-v05-smoke-macho.bin'
    $machoBytes = [byte[]]@(
        0xCF, 0xFA, 0xED, 0xFE,
        0x0C, 0x00, 0x00, 0x01,
        0x00, 0x00, 0x00, 0x00,
        0x02, 0x00, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxMacho, $machoBytes)
    Invoke-Case -Name '合成 Mach-O kind=macho' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxMacho) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'macho' -and
                $o.result.files[0].macho.fat -eq $false -and
                $o.result.files[0].macho.cpu -eq 'arm64' -and
                $o.result.files[0].macho.filetype -eq 'execute'
        }

    # thin 64 LE：ncmds=2、sizeofcmds=40；cmd 0x19/24 字节 + 高位 cmd 0x80000022/16 字节
    $headxLc64 = Join-Path $headxTmp 'headx-v010-smoke-lc64le.bin'
    $lc64Bytes = [byte[]](
        @(0xCF, 0xFA, 0xED, 0xFE, 0x0C, 0x00, 0x00, 0x01,
          0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00,
          0x02, 0x00, 0x00, 0x00, 0x28, 0x00, 0x00, 0x00,
          0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00) +
        @(0x19, 0x00, 0x00, 0x00, 0x18, 0x00, 0x00, 0x00) + (@(0) * 16) +
        @(0x22, 0x00, 0x00, 0x80, 0x10, 0x00, 0x00, 0x00) + (@(0) * 8)
    )
    [System.IO.File]::WriteAllBytes($headxLc64, $lc64Bytes)
    Invoke-Case -Name '--load-commands thin 64 LE' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            $lc = @($f.macho.load_commands)
            $o.ok -eq $true -and $f.kind -eq 'macho' -and $f.bytes_read -eq 72 -and $lc.Count -eq 2 -and
                $lc[0].cmd -eq 25 -and $lc[0].offset -eq 32 -and $lc[0].size -eq 24 -and
                $lc[1].cmd -eq 2147483682 -and $lc[1].offset -eq 56 -and $lc[1].size -eq 16
        }

    Invoke-Case -Name '不加 --load-commands 无 load_commands 键' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'macho' -and
                -not ($o.result.files[0].macho.PSObject.Properties.Name -contains 'load_commands')
        }

    Invoke-Case -Name '--load-commands 人类轨列出命令' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Load cmds:\s+2' -and $r.StdOut -match '2147483682 56 16' }

    Invoke-Case -Name '-q --load-commands 只输出 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--load-commands', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'macho' }

    # 截断：第二条命令声明 16 字节但文件只剩 8 字节，保留第一条
    $headxLcTrunc = Join-Path $headxTmp 'headx-v010-smoke-lc-trunc.bin'
    [System.IO.File]::WriteAllBytes($headxLcTrunc, $lc64Bytes[0..63])
    Invoke-Case -Name '--load-commands 截断保留已收集项' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLcTrunc) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $lc = @($o.result.files[0].macho.load_commands)
            $o.ok -eq $true -and $lc.Count -eq 1 -and $lc[0].offset -eq 32
        }

    # thin 32 BE：ncmds=1、sizeofcmds=12；cmd=1、cmdsize=12
    $headxLc32 = Join-Path $headxTmp 'headx-v010-smoke-lc32be.bin'
    $lc32Bytes = [byte[]]@(
        0xFE, 0xED, 0xFA, 0xCE, 0x00, 0x00, 0x00, 0x07,
        0x00, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0x02,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x0C,
        0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x0C,
        0x00, 0x00, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxLc32, $lc32Bytes)
    Invoke-Case -Name '--load-commands thin 32 BE' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLc32) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $lc = @($o.result.files[0].macho.load_commands)
            $o.ok -eq $true -and $o.result.files[0].macho.endian -eq 'be' -and $lc.Count -eq 1 -and
                $lc[0].cmd -eq 1 -and $lc[0].offset -eq 28 -and $lc[0].size -eq 12
        }

    $headxLcFat = Join-Path $headxTmp 'headx-v010-smoke-lc-fat.bin'
    [System.IO.File]::WriteAllBytes($headxLcFat, [byte[]]@(0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x02))
    Invoke-Case -Name '--load-commands fat 输出空数组' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLcFat) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $m = $o.result.files[0].macho
            $o.ok -eq $true -and $m.fat -eq $true -and
                ($m.PSObject.Properties.Name -contains 'load_commands') -and @($m.load_commands).Count -eq 0
        }

    Invoke-Case -Name '--load-commands 忽略非 Mach-O' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'text' -and $null -eq $o.result.files[0].macho
        }

    # 最小 WASM：\0asm + little-endian version=1（8 字节）
    $headxWasm = Join-Path $headxTmp 'headx-v06-smoke-wasm.bin'
    $wasmBytes = [byte[]]@(0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00)
    [System.IO.File]::WriteAllBytes($headxWasm, $wasmBytes)
    Invoke-Case -Name '合成 WASM kind=wasm' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxWasm) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'wasm' -and
                $o.result.files[0].wasm.version -eq 1 -and
                -not ($o.result.files[0].wasm.PSObject.Properties.Name -contains 'sections')
        }

    Invoke-Case -Name '--sections 空模块输出空数组' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxWasm) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'wasm' -and
                $o.result.files[0].wasm.version -eq 1 -and
                @($o.result.files[0].wasm.sections).Count -eq 0
        }

    # version=1：零长度段、自定义段、普通段。offset 指向 section id。
    $headxWasmSections = Join-Path $headxTmp 'headx-v09-smoke-wasm-sections.bin'
    $wasmSec = [byte[]]@(
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
        0x01, 0x00,
        0x00, 0x03, 0x01, 0x61, 0x00,
        0x02, 0x04, 0x01, 0x60, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxWasmSections, $wasmSec)
    Invoke-Case -Name '--sections 列出 wasm section' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxWasmSections) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'wasm' -and
                $secs.Count -eq 3 -and
                $secs[0].id -eq 1 -and $secs[0].offset -eq 8 -and $secs[0].size -eq 0 -and
                $secs[1].id -eq 0 -and $secs[1].offset -eq 10 -and $secs[1].size -eq 3 -and
                $secs[2].id -eq 2 -and $secs[2].offset -eq 15 -and $secs[2].size -eq 4
        }

    Invoke-Case -Name '--sections 忽略非 wasm' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'text' -and $null -eq $o.result.files[0].wasm
        }

    Invoke-Case -Name '--custom-names 缺少 --sections 读取前退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--custom-names', 'headx-missing-custom-names.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -match '必须与 --sections' }

    Invoke-Case -Name '--sections --custom-names 忽略非 wasm' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--custom-names', '--json', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'text' -and $null -eq $o.result.files[0].wasm
        }

    # 自定义节：空名、中文「节」、非法 UTF-8（name=null）以及随后的 type 节。
    $headxWasmNames = Join-Path $headxTmp 'headx-v011-smoke-wasm-names.bin'
    $wasmNameBytes = [byte[]]@(
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
        0x00, 0x01, 0x00,
        0x00, 0x04, 0x03, 0xE8, 0x8A, 0x82,
        0x00, 0x02, 0x01, 0xFF,
        0x01, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxWasmNames, $wasmNameBytes)
    Invoke-Case -Name '--custom-names 空名、中文与坏名后续节' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--custom-names', '--json', $headxWasmNames) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $o.ok -eq $true -and $secs.Count -eq 4 -and
                $secs[0].name -eq '' -and $secs[1].name -eq '节' -and
                $null -eq $secs[2].name -and
                $secs[3].id -eq 1 -and $secs[3].offset -eq 21 -and $secs[3].size -eq 0 -and
                -not ($secs[3].PSObject.Properties.Name -contains 'name')
        }

    Invoke-Case -Name '--sections 默认省略 name' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxWasmNames) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $secs.Count -eq 4 -and -not ($secs[1].PSObject.Properties.Name -contains 'name')
        }

    $headxWasmCtrl = Join-Path $headxTmp 'headx-v011-smoke-wasm-ctrl.bin'
    $wasmCtrl = [byte[]]@(
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
        0x00, 0x03, 0x02, 0x1B, 0x0A
    )
    [System.IO.File]::WriteAllBytes($headxWasmCtrl, $wasmCtrl)
    Invoke-Case -Name '--custom-names 人类轨转义控制字符' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--custom-names', $headxWasmCtrl) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $r.StdOut -match '\\x1b\\n' -and -not $r.StdOut.Contains([char]0x1B)
        }

    # 最小 VP8X WebP：RIFF + WEBP + VP8X canvas 10x20
    $headxWebp = Join-Path $headxTmp 'headx-v07-smoke-webp.bin'
    $webpBytes = [byte[]]@(
        0x52, 0x49, 0x46, 0x46, 0x16, 0x00, 0x00, 0x00,
        0x57, 0x45, 0x42, 0x50,
        0x56, 0x50, 0x38, 0x58, 0x0A, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x09, 0x00, 0x00, 0x13, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxWebp, $webpBytes)
    Invoke-Case -Name '合成 WebP kind=webp' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxWebp) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'webp' -and
                $o.result.files[0].webp.width -eq 10 -and
                $o.result.files[0].webp.height -eq 20
        }

    # BITMAPINFOHEADER：10x-20、24 bpp
    $headxBmp = Join-Path $headxTmp 'headx-v08-smoke-bmp.bin'
    $bmpBytes = [byte[]]@(
        0x42, 0x4D, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x28, 0x00, 0x00, 0x00,
        0x0A, 0x00, 0x00, 0x00,
        0xEC, 0xFF, 0xFF, 0xFF,
        0x01, 0x00, 0x18, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxBmp, $bmpBytes)
    Invoke-Case -Name '合成 BMP kind=bmp' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxBmp) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'bmp' -and
                $o.result.files[0].bmp.width -eq 10 -and
                $o.result.files[0].bmp.height -eq 20 -and
                $o.result.files[0].bmp.bits_per_pixel -eq 24
        }

    $headxBmpTruncated = Join-Path $headxTmp 'headx-v08-smoke-bmp-truncated.bin'
    [System.IO.File]::WriteAllBytes($headxBmpTruncated, $bmpBytes[0..24])
    Invoke-Case -Name '截断 BMP 不误判' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxBmpTruncated) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -ne 'bmp' -and $null -eq $o.result.files[0].bmp
        }

    $headxTiff = Join-Path $headxTmp 'headx-v08-smoke-bigtiff.bin'
    [System.IO.File]::WriteAllBytes($headxTiff, [byte[]]@(0x49, 0x49, 0x2B, 0x00))
    Invoke-Case -Name '合成 BigTIFF kind=tiff' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxTiff) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'tiff' -and
                $o.result.files[0].tiff.byte_order -eq 'little' -and
                $o.result.files[0].tiff.bigtiff -eq $true
        }

    Invoke-Case -Name '--hex 缺值在读取前退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -notmatch '不存在' }

    Invoke-Case -Name '--hex 0 越界退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', '0', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -notmatch '不存在' }

    Invoke-Case -Name '--hex 4097 越界退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', '4097', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }

    Invoke-Case -Name '--hex 重复退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', '16', '--hex', '32', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -notmatch '不存在' }

    $headxHex = Join-Path $headxTmp 'headx-v012-smoke-hex.bin'
    $hexBytes = New-Object byte[] 17
    $hexBytes[0] = 0xEF
    $hexBytes[1] = 0xBB
    $hexBytes[2] = 0xBF
    $hexBytes[3] = 0x00
    $hexBytes[4] = 0xFF
    for ($i = 5; $i -lt 17; $i++) { $hexBytes[$i] = 0x41 }
    [System.IO.File]::WriteAllBytes($headxHex, $hexBytes)
    Invoke-Case -Name '--hex BOM/NUL/高位字节' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '17', '--json', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].hex -eq 'efbbbf00ff414141414141414141414141' -and
                $o.result.files[0].bytes_read -eq 17
        }

    Invoke-Case -Name '--hex 人类轨每行 16 字节' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '17', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut -replace "`r", ''
            $text.Contains("Hex:`n  efbbbf00ff4141414141414141414141`n  41")
        }

    Invoke-Case -Name '-q --hex 仍只输出 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--hex', '17', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'text' -and $r.StdOut -notmatch 'Hex:' -and $r.StdOut -notmatch 'efbb' }

    $headxHexEmpty = Join-Path $headxTmp 'headx-v012-smoke-empty.bin'
    [System.IO.File]::WriteAllBytes($headxHexEmpty, [byte[]]@())
    Invoke-Case -Name '--hex 空文件为 empty' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '1', '--json', $headxHexEmpty) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'empty' -and $o.result.files[0].hex -eq '' -and
                $o.result.files[0].bytes_read -eq 0 -and $o.result.files[0].size -eq 0
        }

    Invoke-Case -Name '空普通文件 size=0' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxHexEmpty) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.14.2' -and
                $o.result.files[0].kind -eq 'empty' -and $o.result.files[0].size -eq 0 -and
                $null -ne $o.result.files[0].modified
        }

    Invoke-Case -Name '省略路径不把空 stdin 当空文件' -Exe $Headx -Expect 2 `
        -CliArgs @() -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -match '缺少路径' }

    Invoke-Case -Name '省略路径 --json 仍是用法错误' -Exe $Headx -Expect 2 `
        -CliArgs @('--json') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'usage_error' -and $null -eq $o.result
        }

    Invoke-Case -Name '空 stdin JSON size 未知' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', '-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].path -eq '-' -and
                $o.result.files[0].kind -eq 'empty' -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified -and
                $o.result.files[0].bytes_read -eq 0 -and
                -not ($o.result.files[0].PSObject.Properties.Name -contains 'hex')
        }

    Invoke-Case -Name '空 stdin --hex 仍为空前缀' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '4', '--json', '-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'empty' -and $o.result.files[0].hex -eq '' -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified -and
                $o.result.files[0].bytes_read -eq 0
        }

    Invoke-Case -Name '空 stdin 人类轨 Size 未知' -Exe $Headx -Expect 0 `
        -CliArgs @('-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut -replace "`r", ''
            $text -match 'Kind:\s+empty' -and $text -match 'Size:\s+-' -and $text -notmatch '0 B'
        }

    Invoke-Case -Name '空 stdin --hex 人类轨' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '8', '-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut -replace "`r", ''
            $text -match 'Size:\s+-' -and $text -match 'Hex:' -and $text -notmatch 'Hex:\s*\r?\n  ' -and
                $text -notmatch '0 B'
        }

    Invoke-Case -Name '非空 stdin size 仍未知' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', '-') -StdIn @('hello') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'text' -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified
        }

    Invoke-Case -Name '非空 stdin --hex 不改大小' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '8', '--json', '-') -StdIn @('hello') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hex = [string]$o.result.files[0].hex
            $o.result.files[0].kind -eq 'text' -and $hex.StartsWith('68656c6c6f') -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified
        }

    Invoke-Case -Name '默认 JSON 省略 hex' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not ($o.result.files[0].PSObject.Properties.Name -contains 'hex')
        }

    $headxHexLimit = Join-Path $headxTmp 'headx-v012-smoke-4096.bin'
    $limitBytes = New-Object byte[] 4097
    for ($i = 0; $i -lt 4096; $i++) { $limitBytes[$i] = 0x7F }
    $limitBytes[4096] = 0x80
    [System.IO.File]::WriteAllBytes($headxHexLimit, $limitBytes)
    Invoke-Case -Name '--hex 4096 不含下一字节' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '4096', '--json', $headxHexLimit) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hex = [string]$o.result.files[0].hex
            $plain = & $Headx --json $headxHexLimit | ConvertFrom-Json
            $hex.Length -eq 8192 -and $hex -eq ('7f' * 4096) -and $hex.EndsWith('7f') -and
                $o.result.files[0].bytes_read -eq 4097 -and
                $plain.result.files[0].bytes_read -eq 4097
        }

    Invoke-Case -Name '--sections --hex 不改变 section' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--hex', '8', '--json', $headxWasmSections) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $o.result.files[0].hex -eq '0061736d01000000' -and $secs.Count -eq 3 -and
                $secs[0].id -eq 1 -and $secs[0].offset -eq 8 -and $secs[0].size -eq 0 -and
                $o.result.files[0].bytes_read -eq (Get-Item -LiteralPath $headxWasmSections).Length
        }

    $headxFar = Join-Path $headxTmp 'headx-v012-smoke-far-pe.bin'
    $lfanew = 0x20000
    $far = New-Object byte[] ($lfanew + 94)
    $far[0] = 0x4D
    $far[1] = 0x5A
    $far[0x3C] = 0x00
    $far[0x3D] = 0x00
    $far[0x3E] = 0x02
    $far[0x3F] = 0x00
    $far[$lfanew] = 0x50
    $far[$lfanew + 1] = 0x45
    $far[$lfanew + 4] = 0x64
    $far[$lfanew + 5] = 0x86
    $far[$lfanew + 20] = 0x46
    $far[$lfanew + 24] = 0x0B
    $far[$lfanew + 25] = 0x02
    $far[$lfanew + 24 + 0x44] = 3
    [System.IO.File]::WriteAllBytes($headxFar, $far)
    Invoke-Case -Name '--hex 远偏移 PE 保留原始 e_lfanew' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '64', '--json', $headxFar) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hex = [string]$o.result.files[0].hex
            $plain = & $Headx --json $headxFar | ConvertFrom-Json
            $o.result.files[0].kind -eq 'pe' -and $hex.Length -eq 128 -and
                $hex.Substring(0, 4) -eq '4d5a' -and $hex.Substring(120, 8) -eq '00000200' -and
                $o.result.files[0].bytes_read -eq 65630 -and
                $plain.result.files[0].bytes_read -eq 65630 -and
                -not ($plain.result.files[0].PSObject.Properties.Name -contains 'hex')
        }

    $headxLink = Join-Path $headxTmp 'headx-v013-smoke-links.bin'
    $linkHex = 'cffaedfe0c000001000000000200000002000000380000000000000000000000' +
        '0c00000020000000180000000700000003020100000001006c69626100000000' +
        '1c000080180000000c000000407270617468000000000000'
    $linkBytes = New-Object byte[] ($linkHex.Length / 2)
    for ($i = 0; $i -lt $linkBytes.Length; $i++) {
        $linkBytes[$i] = [Convert]::ToByte($linkHex.Substring($i * 2, 2), 16)
    }
    [System.IO.File]::WriteAllBytes($headxLink, $linkBytes)
    Invoke-Case -Name '--macho-links 列出依赖与 rpath' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', '--json', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            $links = @($f.macho.links)
            $f.kind -eq 'macho' -and $links.Count -eq 2 -and
                $links[0].kind -eq 'load' -and $links[0].name -eq 'liba' -and
                $links[0].timestamp -eq 7 -and $links[0].current_version -eq 66051 -and
                $links[0].compatibility_version -eq 65536 -and
                $links[1].kind -eq 'rpath' -and $links[1].name -eq '@rpath' -and
                $null -eq $links[1].timestamp -and $null -eq $links[1].current_version
        }
    Invoke-Case -Name '--macho-links 人类轨与 quiet' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Links:' -and $r.StdOut -match 'liba' -and $r.StdOut -match '1\.2\.3' }
    Invoke-Case -Name '-q --macho-links 只输出 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--macho-links', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'macho' }
    Invoke-Case -Name '不开 --macho-links 则无 links' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not ($o.result.files[0].macho.PSObject.Properties.Name -contains 'links')
        }
    Invoke-Case -Name '--macho-links 与 --load-commands 同用' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', '--load-commands', '--json', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            @($f.macho.load_commands).Count -eq 2 -and @($f.macho.links).Count -eq 2 -and
                $f.macho.load_commands[0].cmd -eq 12 -and $f.macho.links[1].cmd -eq 2147483676
        }

    $headxLinkFat = Join-Path $headxTmp 'headx-v013-smoke-links-fat.bin'
    [System.IO.File]::WriteAllBytes($headxLinkFat, [byte[]](0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x01))
    Invoke-Case -Name '--macho-links fat 为空数组' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', '--json', $headxLinkFat) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            $f.kind -eq 'macho' -and $f.macho.fat -eq $true -and @($f.macho.links).Count -eq 0
        }
    Invoke-Case -Name '--macho-links 非 Mach-O 忽略' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Kind:' -and $r.StdOut -match 'text' -and $r.StdOut -notmatch 'Links:' }

    $headxPeLink = Join-Path $headxTmp 'headx-v014-pe-links.bin'
    $peLinkBytes = [byte[]]::new(0x2000)
    $peLinkBytes[0] = 0x4d; $peLinkBytes[1] = 0x5a
    $peLinkBytes[0x40] = 0x50; $peLinkBytes[0x41] = 0x45
    $peLinkBytes[0x44] = 0x4c; $peLinkBytes[0x45] = 1; $peLinkBytes[0x46] = 1
    $peLinkBytes[0x54] = 0xe0; $peLinkBytes[0x58] = 0x0b; $peLinkBytes[0x59] = 1
    $peFields = @{
        0x3c = 0x40; 0x74 = 0x400000; 0xb4 = 16; 0xb8 = 0x1100; 0xbc = 40
        0x120 = 0x1000; 0x124 = 96; 0x140 = 0x2000; 0x144 = 0x1000
        0x148 = 0x2000; 0x14c = 0x200; 0x200 = 1; 0x204 = 0x1200
        0x224 = 0x401200; 0x30c = 0x1240; 0x310 = 1; 0x314 = 3; 0x318 = 2
        0x320 = 0x1180; 0x380 = 0x1220; 0x384 = 0xffff
    }
    foreach ($entry in $peFields.GetEnumerator()) {
        [BitConverter]::GetBytes([uint32]$entry.Value).CopyTo($peLinkBytes, [int]$entry.Key)
    }
    [Text.Encoding]::UTF8.GetBytes("DELAY.dll`0").CopyTo($peLinkBytes, 0x400)
    [Text.Encoding]::UTF8.GetBytes("Alpha`0").CopyTo($peLinkBytes, 0x420)
    [Text.Encoding]::UTF8.GetBytes("sample.dll`0").CopyTo($peLinkBytes, 0x440)
    [IO.File]::WriteAllBytes($headxPeLink, $peLinkBytes)
    Invoke-Case -Name '--pe-links 合成 PE32 的 delay 与 exports' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', '--json', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $p = $o.result.files[0].pe
            @($p.delay_imports).Count -eq 2 -and $p.delay_imports[0] -eq 'DELAY.dll' -and
                $p.delay_imports[1] -eq 'DELAY.dll' -and $p.exports.name -eq 'sample.dll' -and
                $p.exports.ordinal_base -eq 1 -and $p.exports.function_count -eq 3 -and
                $p.exports.name_count -eq 2 -and @($p.exports.names).Count -eq 2 -and
                $p.exports.names[0] -eq 'Alpha' -and $null -eq $p.exports.names[1]
        }
    Invoke-Case -Name '--pe-links 人类轨完整列表' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $r.StdOut -match 'Delay imports: 2' -and $r.StdOut -match 'Exports:\s+"sample.dll" 1 3 2' -and
                $r.StdOut -match '"Alpha"' -and $r.StdOut -match '  null'
        }
    Invoke-Case -Name '-q --pe-links 仍只有 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--pe-links', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'pe' }
    Invoke-Case -Name '--pe-links 与 --pe 共存' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', '--pe', '--json', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.files[0].pe
            @($p.sections).Count -eq 1 -and $p.exports.name -eq 'sample.dll' -and
                $p.PSObject.Properties.Name -contains 'imports'
        }
    Invoke-Case -Name '不开 --pe-links 则不加字段' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $f = ($r.StdOut | ConvertFrom-Json).result.files[0]
            $p = $f.pe
            $f.kind -eq 'pe' -and $null -ne $p -and
                -not ($p.PSObject.Properties.Name -contains 'delay_imports') -and
                -not ($p.PSObject.Properties.Name -contains 'exports')
        }
    Invoke-Case -Name '--pe-links 非 PE 忽略' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Kind:\s+text' -and $r.StdOut -notmatch 'Delay imports:|Exports:' }
    if ($IsWindows -and (Test-Path -LiteralPath $Headx)) {
        Write-Host '探索（非断言门禁）：只读 kernel32.dll --pe-links --json'
        & $Headx --pe-links --json 'C:\Windows\System32\kernel32.dll'
        Write-Host "探索退出码：$LASTEXITCODE"
    }

    Invoke-Case -Name 'completion bash 含新选项' -Exe $Headx -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Contains('--macho-links') -and $r.StdOut.Contains('--pe-links') -and -not $r.StdOut.Contains("`r") }
    Invoke-Case -Name 'completion 拒绝 --json' -Exe $Headx -Expect 2 `
        -CliArgs @('completion', 'bash', '--json') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq '' }
    Invoke-Case -Name 'completion pwsh 含 --pe-links' -Exe $Headx -Expect 0 `
        -CliArgs @('completion', 'pwsh') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Contains('--pe-links') -and -not $r.StdOut.Contains("`r") }
    Invoke-Case -Name 'man 拒绝 --pe-links' -Exe $Headx -Expect 2 `
        -CliArgs @('man', '--pe-links') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq '' }
    Invoke-Case -Name 'man 含新选项' -Exe $Headx -Expect 0 `
        -CliArgs @('man') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Contains('macho\-links') -and $r.StdOut.Contains('pe\-links') -and -not $r.StdOut.Contains("`r") }

    Remove-Item -LiteralPath $headxTmp -Recurse -Force -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------- encx 用例

if ($needEncx) {
    Write-Section 'encx'

    $encxMain = Join-Path $Tree 'src\main.cpp'

    Invoke-Case -Name '-V 输出版本' -Exe $Encx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'encx 0\.12\.0' }

    Invoke-Case -Name 'inspect 夹具 main.cpp' -Exe $Encx -Expect 0 `
        -CliArgs @('inspect', $encxMain) `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Encoding:' -and $r.StdOut -match 'UTF-8' }

    Invoke-Case -Name 'newline --dry-run 夹具' -Exe $Encx -Expect 0 `
        -CliArgs @('newline', $encxMain, '--to', 'crlf', '--dry-run') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'would rewrite newlines' }

    Invoke-Case -Name 'find 夹具树无非 utf-8' -Exe $Encx -Expect 0 `
        -CliArgs @('find', $Tree) `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    $encxExDir = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-ex-" + [guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Path $encxExDir | Out-Null
        Set-Content -LiteralPath (Join-Path $encxExDir 'keep.txt') -Value "ok`n" -Encoding utf8NoBOM
        [System.IO.File]::WriteAllBytes((Join-Path $encxExDir 'noise.bin'), [byte[]](0x68, 0x69, 0x00))
        Invoke-Case -Name 'find --exclude 跳过 .bin' -Exe $Encx -Expect 0 `
            -CliArgs @('find', '--exclude', '*.bin', $encxExDir) `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        if (Test-Path -LiteralPath $encxExDir) {
            Remove-Item -LiteralPath $encxExDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $encxCtrlTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-ctrl-" + [guid]::NewGuid().ToString('N') + ".bin")
    try {
        [System.IO.File]::WriteAllBytes($encxCtrlTmp, [byte[]](0x68, 0x69, 0x00, 0x1B, 0x7A))
        Invoke-Case -Name 'inspect --control-characters NUL/ESC' -Exe $Encx -Expect 0 `
            -CliArgs @('inspect', '--json', '--control-characters', $encxCtrlTmp) `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $f = $o.result.files[0]
                $o.ok -eq $true -and $f.binary -eq $true -and
                    $f.has_control_characters -eq $true -and $f.control_character_count -ge 2
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxCtrlTmp) {
            Remove-Item -LiteralPath $encxCtrlTmp -Force -ErrorAction SilentlyContinue
        }
    }

    Invoke-Case -Name 'inspect stdin utf-8' -Exe $Encx -Expect 0 `
        -CliArgs @('inspect', '-') -StdIn @('hello') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'UTF-8' -and $r.StdOut -match 'File:' }

    $encxGbTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-gb18030-" + [guid]::NewGuid().ToString('N') + ".bin")
    try {
        [System.IO.File]::WriteAllBytes($encxGbTmp, [byte[]](0x81, 0x30, 0x81, 0x30))
        Invoke-Case -Name 'inspect 四字节 GB18030' -Exe $Encx -Expect 0 `
            -CliArgs @('inspect', '--json', $encxGbTmp) `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $f = $o.result.files[0]
                $o.ok -eq $true -and $o.version -eq '0.12.0' -and $f.encoding -eq 'gb18030'
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxGbTmp) {
            Remove-Item -LiteralPath $encxGbTmp -Force -ErrorAction SilentlyContinue
        }
    }

    $encxBakTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-bak-" + [guid]::NewGuid().ToString('N') + ".txt")
    $encxBakFile = $encxBakTmp + '.bak'
    try {
        $encxBakOrig = [byte[]](0x68, 0x69, 0x0A) # hi\n
        [System.IO.File]::WriteAllBytes($encxBakTmp, $encxBakOrig)
        Invoke-Case -Name 'convert --backup 核对 .bak' -Exe $Encx -Expect 0 `
            -CliArgs @('convert', $encxBakTmp, '--from', 'utf-8', '--to', 'utf-8-bom', '--backup') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                if (-not (Test-Path -LiteralPath $encxBakFile)) { return $false }
                $bak = [System.IO.File]::ReadAllBytes($encxBakFile)
                $after = [System.IO.File]::ReadAllBytes($encxBakTmp)
                if ($bak.Length -ne $encxBakOrig.Length) { return $false }
                for ($i = 0; $i -lt $encxBakOrig.Length; $i++) {
                    if ($bak[$i] -ne $encxBakOrig[$i]) { return $false }
                }
                $after.Length -eq 6 -and $after[0] -eq 0xEF -and $after[1] -eq 0xBB -and $after[2] -eq 0xBF
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxBakTmp) {
            Remove-Item -LiteralPath $encxBakTmp -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $encxBakFile) {
            Remove-Item -LiteralPath $encxBakFile -Force -ErrorAction SilentlyContinue
        }
    }

    $encxSjisTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-sjis-" + [guid]::NewGuid().ToString('N') + ".bin")
    try {
        [System.IO.File]::WriteAllBytes($encxSjisTmp, [byte[]](0x82, 0xA0))
        Invoke-Case -Name 'convert --from shift-jis 日文平假名' -Exe $Encx -Expect 0 `
            -CliArgs @('convert', $encxSjisTmp, '--from', 'shift-jis', '--to', 'utf-8', '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $f = $o.result.files[0]
                $after = [System.IO.File]::ReadAllBytes($encxSjisTmp)
                $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                    $f.encoding_from -eq 'shift-jis' -and $f.encoding_to -eq 'utf-8' -and
                    $after.Length -eq 3 -and $after[0] -eq 0xE3 -and $after[1] -eq 0x81 -and $after[2] -eq 0x82
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxSjisTmp) {
            Remove-Item -LiteralPath $encxSjisTmp -Force -ErrorAction SilentlyContinue
        }
    }

    foreach ($codec in @(
        @{ Name = 'cp932'; Alias = 'mS932'; Bytes = [byte[]](0x87, 0x40); Text = [string][char]0x2460 },
        @{ Name = 'windows-1252'; Alias = 'Cp1252'; Bytes = [byte[]](0x80, 0x91, 0x92, 0x93, 0x94); Text = -join ([char[]](0x20AC, 0x2018, 0x2019, 0x201C, 0x201D)) }
    )) {
        $encxCodecTmp = Join-Path ([System.IO.Path]::GetTempPath()) ('encx-smoke-codec-' + [guid]::NewGuid().ToString('N') + '.bin')
        $encxCodecBak = $encxCodecTmp + '.bak'
        try {
            [System.IO.File]::WriteAllBytes($encxCodecTmp, $codec.Bytes)
            Invoke-Case -Name ($codec.Name + ' 解码与别名 backup') -Exe $Encx -Expect 0 `
                -CliArgs @('convert', $encxCodecTmp, '--from', $codec.Alias, '--to', 'utf-8', '--backup', '--json') `
                -RequiresPath $Encx -SkipReason $EncxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $f = $o.result.files[0]
                    $o.ok -eq $true -and $o.version -eq '0.12.0' -and
                        $f.encoding_from -eq $codec.Name -and $f.encoding_to -eq 'utf-8' -and
                        [System.IO.File]::ReadAllText($encxCodecTmp) -ceq $codec.Text -and
                        [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxCodecBak)) -eq [Convert]::ToHexString($codec.Bytes)
                }
            Invoke-Case -Name ($codec.Name + ' 反向编码') -Exe $Encx -Expect 0 `
                -CliArgs @('convert', $encxCodecTmp, '--from', 'utf-8', '--to', $codec.Alias, '--json') `
                -RequiresPath $Encx -SkipReason $EncxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.result.files[0].encoding_to -eq $codec.Name -and
                        [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxCodecTmp)) -eq [Convert]::ToHexString($codec.Bytes)
                }
        }
        finally {
            foreach ($file in @($encxCodecTmp, $encxCodecBak)) {
                if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
            }
        }
    }

    $encxUndefinedTmp = Join-Path ([System.IO.Path]::GetTempPath()) ('encx-smoke-undefined-' + [guid]::NewGuid().ToString('N') + '.bin')
    $encxUndefinedBak = $encxUndefinedTmp + '.bak'
    try {
        [System.IO.File]::WriteAllBytes($encxUndefinedTmp, [byte[]](0x41, 0x81))
        [System.IO.File]::WriteAllBytes($encxUndefinedBak, [byte[]](0x4B))
        Invoke-Case -Name 'windows-1252 未分配字节保留原件和 bak' -Exe $Encx -Expect 3 `
            -CliArgs @('convert', $encxUndefinedTmp, '--from', 'cp1252', '--to', 'utf-8', '--backup', '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.result.files[0].error.code -eq 'decode_error' -and
                    [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxUndefinedTmp)) -eq '4181' -and
                    [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxUndefinedBak)) -eq '4B'
            }
    }
    finally {
        foreach ($file in @($encxUndefinedTmp, $encxUndefinedBak)) {
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
        }
    }

    Invoke-Case -Name 'completion bash' -Exe $Encx -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match '_encx_complete' -and $r.StdOut -match 'newline' }

    Invoke-Case -Name 'completion zsh' -Exe $Encx -Expect 0 `
        -CliArgs @('completion', 'zsh') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'compdef _encx encx' }

    Invoke-Case -Name 'completion pwsh' -Exe $Encx -Expect 0 `
        -CliArgs @('completion', 'pwsh') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Register-ArgumentCompleter' }

    Invoke-Case -Name 'completion 缺 shell' -Exe $Encx -Expect 2 `
        -CliArgs @('completion') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }

    Invoke-Case -Name 'man roff' -Exe $Encx -Expect 0 `
        -CliArgs @('man') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match '\.TH' -and $r.StdOut -match 'encx 0\.12\.0' }

    Invoke-Case -Name 'man 多余参数' -Exe $Encx -Expect 2 `
        -CliArgs @('man', 'extra') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }
}

# ---------------------------------------------------------------- proctree 用例

if ($needProctree) {
    Write-Section 'proctree'

    Invoke-Case -Name '-V 输出版本' -Exe $Proctree -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut -match 'proctree 0\.6\.0' }

    Invoke-Case -Name '无参数退出 0' -Exe $Proctree -Expect 0 `
        -CliArgs @() `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json envelope' -Exe $Proctree -Expect 0 `
        -CliArgs @('--json') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'proctree' -and $o.command -eq 'proctree' -and
                $o.result.platform -eq $(if ($IsWindows) { 'windows' } else { 'linux' }) -and $o.result.process_count -ge 1
        }

    Invoke-Case -Name '--name proctree --ancestors 退出 0' -Exe $Proctree -Expect 0 `
        -CliArgs @('--name', 'proctree', '--ancestors') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json --name proctree --ancestors' -Exe $Proctree -Expect 0 `
        -CliArgs @('--json', '--name', 'proctree', '--ancestors') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.query.ancestors -eq $true -and
                $o.result.query.kind -eq 'name' -and $o.result.process_count -ge 1
        }

    Invoke-Case -Name '--pid 自身 --show path 退出 0' -Exe $Proctree -Expect 0 `
        -CliArgs @('--pid', "$PID", '--show', 'path') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--pid 自身 --format dot 含 digraph' -Exe $Proctree -Expect 0 `
        -CliArgs @('--pid', "$PID", '--format', 'dot') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $r.StdOut -match 'digraph' -and $r.StdOut -match [regex]::Escape("$PID")
        }

    Invoke-Case -Name '--watch --once 能结束' -Exe $Proctree -Expect 0 `
        -CliArgs @('--watch', '--once') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json --watch --once JSONL' -Exe $Proctree -Expect 0 `
        -CliArgs @('--json', '--watch', '--once') `
        -RequiresPath $Proctree -SkipReason $ProctreeSkipReason `
        -Validate { param($r)
            $line = $r.StdOut.Trim()
            if ($line.StartsWith('[')) { return $false }
            $o = $line | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'proctree' -and $o.result.query.watch -eq $true
        }
}

# ---------------------------------------------------------------- watchfile 用例

if ($needWatchfile) {
    Write-Section 'watchfile'

    $watchfileReadme = Join-Path $Tree 'docs\README.md'

    Invoke-Case -Name '-V 输出版本' -Exe $Watchfile -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason `
        -Validate { param($r) $r.StdOut -match 'watchfile 0\.8\.1' }

    Invoke-Case -Name '缺失路径退出 4' -Exe $Watchfile -Expect 4 `
        -CliArgs @('no-such-watchfile-path') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    Invoke-Case -Name '--once --timeout 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    Invoke-Case -Name '--poll 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--poll', '100ms', '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    Invoke-Case -Name '--recursive 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--recursive', '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    $recName = '--recursive 已有子树 I/O'
    $recCmd = 'watchfile <tmp> --recursive --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $recName; Command = $recCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-' + [guid]::NewGuid().ToString('N'))
        $nested = Join-Path $tmp 'nested'
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $nested -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--recursive', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            Set-Content -LiteralPath (Join-Path $nested 'probe.txt') -Value 'hi' -Encoding utf8NoBOM
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $pathText = [string]$o.result.path
                    if ($o.ok -eq $true -and $pathText -match 'nested' -and $pathText -match 'probe\.txt') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 JSON path 未含 nested/probe.txt' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $recName; Command = $recCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $exName = '--exclude *.tmp 丢掉噪声后看到 keep.txt'
    $exCmd = 'watchfile <tmp> --exclude *.tmp --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $exName; Command = $exCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-ex-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--exclude', '*.tmp', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            Set-Content -LiteralPath (Join-Path $tmp 'noise.tmp') -Value 'tmp' -Encoding utf8NoBOM
            Start-Sleep -Milliseconds 500
            if ($p.HasExited) {
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $exName; Command = $exCmd; Expected = '0'
                    Actual = [string]$actual; Status = 'FAIL'
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = '写 noise.tmp 后进程已退出，排除未生效'; StdOut = $stdout; StdErr = $stderr
                })
            }
            else {
                Set-Content -LiteralPath (Join-Path $tmp 'keep.txt') -Value 'keep' -Encoding utf8NoBOM
                $exited = $p.WaitForExit(8000)
                if (-not $exited) {
                    try { $p.Kill() } catch { }
                    $p.WaitForExit(2000)
                }
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $status = 'FAIL'
                $note = ''
                if ($actual -eq 0) {
                    try {
                        $o = $stdout | ConvertFrom-Json
                        $pathText = [string]$o.result.path
                        if ($o.ok -eq $true -and $pathText -match 'keep\.txt' -and $pathText -notmatch '\.tmp') {
                            $status = 'PASS'
                        }
                        else { $note = '退出码 0 但 JSON path 不是 keep.txt' }
                    }
                    catch { $note = "输出校验异常：$($_.Exception.Message)" }
                }
                $script:Results.Add([pscustomobject]@{
                    Name = $exName; Command = $exCmd; Expected = '0'
                    Actual = [string]$actual; Status = $status
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = $note; StdOut = $stdout; StdErr = $stderr
                })
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    Invoke-Case -Name '--ext 空闲退出 124' -Exe $Watchfile -Expect 124 `
        -CliArgs @($watchfileReadme, '--ext', 'txt', '--once', '--timeout', '200ms') `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    $extName = '--ext txt 丢掉 noise.log 后看到 keep.txt'
    $extCmd = 'watchfile <tmp> --ext txt --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $extName; Command = $extCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-ext-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--ext', 'txt', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            Set-Content -LiteralPath (Join-Path $tmp 'noise.log') -Value 'log' -Encoding utf8NoBOM
            Start-Sleep -Milliseconds 500
            if ($p.HasExited) {
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $extName; Command = $extCmd; Expected = '0'
                    Actual = [string]$actual; Status = 'FAIL'
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = '写 noise.log 后进程已退出，后缀过滤未生效'; StdOut = $stdout; StdErr = $stderr
                })
            }
            else {
                Set-Content -LiteralPath (Join-Path $tmp 'keep.txt') -Value 'keep' -Encoding utf8NoBOM
                $exited = $p.WaitForExit(8000)
                if (-not $exited) {
                    try { $p.Kill() } catch { }
                    $p.WaitForExit(2000)
                }
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $status = 'FAIL'
                $note = ''
                if ($actual -eq 0) {
                    try {
                        $o = $stdout | ConvertFrom-Json
                        $pathText = [string]$o.result.path
                        if ($o.ok -eq $true -and $pathText -match 'keep\.txt' -and $pathText -notmatch 'noise\.log') {
                            $status = 'PASS'
                        }
                        else { $note = '退出码 0 但 JSON path 不是 keep.txt' }
                    }
                    catch { $note = "输出校验异常：$($_.Exception.Message)" }
                }
                $script:Results.Add([pscustomobject]@{
                    Name = $extName; Command = $extCmd; Expected = '0'
                    Actual = [string]$actual; Status = $status
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = $note; StdOut = $stdout; StdErr = $stderr
                })
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $extDirName = '--ext 无后缀目录创建移入改名后仍看到 keep.txt'
    $extDirCmd = 'watchfile <tmp> --recursive --ext txt --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $extDirName; Command = $extDirCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-extdir-' + [guid]::NewGuid().ToString('N'))
        $outside = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-extdir-out-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        New-Item -ItemType Directory -Path $outside -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--recursive', '--ext', 'txt', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            New-Item -ItemType Directory -Path (Join-Path $tmp 'stage') -Force | Out-Null
            Start-Sleep -Milliseconds 400
            New-Item -ItemType Directory -Path (Join-Path $outside 'incoming') -Force | Out-Null
            Move-Item -LiteralPath (Join-Path $outside 'incoming') -Destination (Join-Path $tmp 'stage\incoming')
            Start-Sleep -Milliseconds 400
            Rename-Item -LiteralPath (Join-Path $tmp 'stage\incoming') -NewName 'final'
            Start-Sleep -Milliseconds 400
            Set-Content -LiteralPath (Join-Path $tmp 'stage\final\noise.log') -Value 'log' -Encoding utf8NoBOM
            Start-Sleep -Milliseconds 500
            if ($p.HasExited) {
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $script:Results.Add([pscustomobject]@{
                    Name = $extDirName; Command = $extDirCmd; Expected = '0'
                    Actual = [string]$actual; Status = 'FAIL'
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = '无后缀目录操作或 noise.log 让进程提前退出'; StdOut = $stdout; StdErr = $stderr
                })
            }
            else {
                Set-Content -LiteralPath (Join-Path $tmp 'stage\final\keep.txt') -Value 'keep' -Encoding utf8NoBOM
                $exited = $p.WaitForExit(8000)
                if (-not $exited) {
                    try { $p.Kill() } catch { }
                    $p.WaitForExit(2000)
                }
                $actual = $p.ExitCode
                $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
                $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
                $status = 'FAIL'
                $note = ''
                if ($actual -eq 0) {
                    try {
                        $o = $stdout | ConvertFrom-Json
                        $pathText = [string]$o.result.path
                        if ($o.ok -eq $true -and $pathText -match 'final' -and $pathText -match 'keep\.txt' -and $pathText -notmatch 'noise\.log') {
                            $status = 'PASS'
                        }
                        else { $note = '退出码 0 但 JSON path 未含 final/keep.txt' }
                    }
                    catch { $note = "输出校验异常：$($_.Exception.Message)" }
                }
                $script:Results.Add([pscustomobject]@{
                    Name = $extDirName; Command = $extDirCmd; Expected = '0'
                    Actual = [string]$actual; Status = $status
                    Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                    Note = $note; StdOut = $stdout; StdErr = $stderr
                })
            }
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $outside -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $watchfileIdleThen = if ($IsWindows) {
        @('cmd.exe', '/c', 'exit', '0')
    }
    else {
        @('sh', '-c', 'exit 0')
    }
    Invoke-Case -Name '--initial --then 启动即跑后空闲 124' -Exe $Watchfile -Expect 124 `
        -CliArgs (@($watchfileReadme, '--once', '--timeout', '200ms', '--initial', '--then', '--') + $watchfileIdleThen) `
        -RequiresPath $Watchfile -SkipReason $WatchfileSkipReason

    $hashName = '--hash --once 写入后带 hex 可结束'
    $hashCmd = 'watchfile <tmp> --hash --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $hashName; Command = $hashCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-hash-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--hash', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            [System.IO.File]::WriteAllBytes((Join-Path $tmp 'probe.txt'), [byte[]](0x61, 0x62, 0x63))
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $h = [string]$o.result.hash
                    if ($o.ok -eq $true -and $h -match '^[0-9a-f]{64}$') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 result.hash 不是 64 位小写 hex' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $hashName; Command = $hashCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $diffName = '--diff --once 改一行后 diff 含该行可结束'
    $diffCmd = 'watchfile <tmp> --diff --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $diffName; Command = $diffCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-diff-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $keep = Join-Path $tmp 'keep.txt'
            [System.IO.File]::WriteAllText($keep, "line1`nold`nline3`n")
            Start-Sleep -Milliseconds 400
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--diff', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 500
            [System.IO.File]::WriteAllText($keep, "line1`nCHANGED_LINE`nline3`n")
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $d = [string]$o.result.diff
                    if ($o.ok -eq $true -and $d -match 'CHANGED_LINE') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 result.diff 未含 CHANGED_LINE' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $diffName; Command = $diffCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $pollName = '--poll 写入后看到事件'
    $pollCmd = 'watchfile <tmp> --poll 100ms --once --timeout 8s --debounce 0 --json'
    if (-not $Watchfile -or -not (Test-Path -LiteralPath $Watchfile)) {
        $script:Results.Add([pscustomobject]@{
            Name = $pollName; Command = $pollCmd; Expected = '0'
            Actual = '-'; Status = 'SKIP'; Summary = ''
            Note = $WatchfileSkipReason; StdOut = ''; StdErr = ''
        })
    }
    else {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('watchfile-smoke-poll-' + [guid]::NewGuid().ToString('N'))
        $outFile = Join-Path $tmp 'stdout.txt'
        $errFile = Join-Path $tmp 'stderr.txt'
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        try {
            $p = Start-Process -FilePath $Watchfile -ArgumentList @(
                $tmp, '--poll', '100ms', '--once', '--timeout', '8s', '--debounce', '0', '--json'
            ) -WorkingDirectory $tmp -RedirectStandardOutput $outFile -RedirectStandardError $errFile -NoNewWindow -PassThru
            Start-Sleep -Milliseconds 400
            Set-Content -LiteralPath (Join-Path $tmp 'probe.txt') -Value 'hi' -Encoding utf8NoBOM
            $exited = $p.WaitForExit(8000)
            if (-not $exited) {
                try { $p.Kill() } catch { }
                $p.WaitForExit(2000)
            }
            $actual = $p.ExitCode
            $stdout = if (Test-Path -LiteralPath $outFile) { [System.IO.File]::ReadAllText($outFile) } else { '' }
            $stderr = if (Test-Path -LiteralPath $errFile) { [System.IO.File]::ReadAllText($errFile) } else { '' }
            $status = 'FAIL'
            $note = ''
            if ($actual -eq 0) {
                try {
                    $o = $stdout | ConvertFrom-Json
                    $pathText = [string]$o.result.path
                    if ($o.ok -eq $true -and $o.result.backend -eq 'poll' -and $pathText -match 'probe\.txt' -and $pathText -notmatch '\\') {
                        $status = 'PASS'
                    }
                    else { $note = '退出码 0 但 JSON 不是 poll 的 probe.txt' }
                }
                catch { $note = "输出校验异常：$($_.Exception.Message)" }
            }
            $script:Results.Add([pscustomobject]@{
                Name = $pollName; Command = $pollCmd; Expected = '0'
                Actual = [string]$actual; Status = $status
                Summary = if ($stdout) { ($stdout -split "`r?`n" | Select-Object -First 1) } else { '(无输出)' }
                Note = $note; StdOut = $stdout; StdErr = $stderr
            })
        }
        finally {
            if ($p -and -not $p.HasExited) {
                try { $p.Kill() } catch { }
            }
            Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------- pidofx 用例

if ($needPidofx) {
    Write-Section 'pidofx'

    Invoke-Case -Name '-V 输出版本' -Exe $Pidofx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r) $r.StdOut -match 'pidofx 0\.6\.3' }

    Invoke-Case -Name '按名自发现退出 0' -Exe $Pidofx -Expect 0 `
        -CliArgs @('pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r) $r.StdOut.Trim().Length -gt 0 }

    Invoke-Case -Name '--json envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'pidofx' -and $o.command -eq 'pidofx' -and
                $o.result.platform -eq $(if ($IsWindows) { 'windows' } else { 'linux' }) -and $o.result.match_count -ge 1 -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'command_line') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'ppid') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'exe_path') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'started_at') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'rss_bytes')
        }

    Invoke-Case -Name '零匹配退出 1' -Exe $Pidofx -Expect 1 `
        -CliArgs @('no-such-pidofx-name-xyz') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason

    Invoke-Case -Name '--json --command-line envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--command-line', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                $null -ne $o.result.processes[0].command_line
        }

    Invoke-Case -Name '--json --parent envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--parent', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                $null -ne $o.result.processes[0].ppid
        }

    Invoke-Case -Name '--json --paths envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--paths', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                ($o.result.processes[0].PSObject.Properties.Name -contains 'exe_path') -and
                @($o.result.processes | Where-Object {
                    $_.exe_path -is [string] -and $_.exe_path -match '(?i)pidofx'
                }).Count -ge 1
        }

    Invoke-Case -Name '--json --started envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--started', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                ($o.result.processes[0].PSObject.Properties.Name -contains 'started_at') -and
                @($o.result.processes | Where-Object {
                    $v = $_.started_at
                    if ($null -eq $v) { return $false }
                    # ConvertFrom-Json 会把 RFC3339 收成 DateTime，须同时认字符串与日期。
                    if ($v -is [datetime]) { return $true }
                    $v -is [string] -and $v -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$'
                }).Count -ge 1
        }

    Invoke-Case -Name '--json --memory envelope' -Exe $Pidofx -Expect 0 `
        -CliArgs @('--json', '--memory', 'pidofx') `
        -RequiresPath $Pidofx -SkipReason $PidofxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.match_count -ge 1 -and
                ($o.result.processes[0].PSObject.Properties.Name -contains 'rss_bytes') -and
                -not ($o.result.processes[0].PSObject.Properties.Name -contains 'started_at') -and
                @($o.result.processes | Where-Object {
                    $null -ne $_.rss_bytes -and [uint64]$_.rss_bytes -gt 0
                }).Count -ge 1
        }
}

# ---------------------------------------------------------------- ownx 用例

if ($needOwnx) {
    Write-Section 'ownx'

    Invoke-Case -Name '-V 输出版本' -Exe $Ownx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $r.StdOut -match 'ownx 0\.10\.2' }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $idleListener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $idleListener.Start()
        $idlePort = $idleListener.LocalEndpoint.Port
        $idleListener.Stop()

        Invoke-Case -Name '无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @("$idlePort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name '--json envelope 无人听' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', "$idlePort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.tool -eq 'ownx' -and $o.command -eq 'ownx' -and
                    $o.error.code -eq 'no_listener'
            }

        Invoke-Case -Name 'port 别名无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('port', "$idlePort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }
    else {
        Invoke-Case -Name '无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name '--json envelope 无人听' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name 'port 别名无人听退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('port', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxListener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $ownxListener.Start()
        try {
            $ownxPort = $ownxListener.LocalEndpoint.Port
            Invoke-Case -Name '本机监听退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', "$ownxPort") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.tool -eq 'ownx' -and
                        $o.result.port -eq $ownxPort -and $o.result.listener_count -ge 1
                }

            Invoke-Case -Name 'port 别名 JSON 本机监听退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'port', "$ownxPort") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.tool -eq 'ownx' -and $o.command -eq 'ownx' -and
                        $o.result.port -eq $ownxPort -and $o.result.listener_count -ge 1 -and
                        ($null -eq $o.result.PSObject.Properties['holders'])
                }

            Invoke-Case -Name 'pid 查自身本机监听退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'pid', "$PID") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.tool -eq 'ownx' -and $o.command -eq 'pid' -and
                        $o.result.pid -eq $PID -and $o.result.listener_count -ge 1 -and
                        (@($o.result.listeners) | Where-Object { $_.port -eq $ownxPort -and $_.proto -eq 'tcp' }).Count -ge 1
                }
        }
        finally {
            $ownxListener.Stop()
        }
    }
    else {
        Invoke-Case -Name '本机监听退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
        Invoke-Case -Name 'port 别名 JSON 本机监听退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'port', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
        Invoke-Case -Name 'pid 查自身本机监听退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'pid', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'file 不存在退出 4' -Exe $Ownx -Expect 4 `
        -CliArgs @('file', '__ownx_no_such_file__') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxFree = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-smoke-free-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        [System.IO.File]::WriteAllText($ownxFree, 'ownx')
        try {
            Invoke-Case -Name 'file 无人占用退出 1' -Exe $Ownx -Expect 1 `
                -CliArgs @('--json', 'file', $ownxFree) `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'file' -and $o.error.code -eq 'no_holder'
                }
        }
        finally {
            Remove-Item -LiteralPath $ownxFree -ErrorAction SilentlyContinue
        }

        $ownxHeld = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-smoke-hold-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        [System.IO.File]::WriteAllText($ownxHeld, 'ownx')
        $ownxFs = $null
        try {
            $ownxFs = [System.IO.File]::Open($ownxHeld, 'Open', 'ReadWrite', 'ReadWrite')
            Invoke-Case -Name 'file 占用退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'file', $ownxHeld) `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.command -eq 'file' -and $o.result.holder_count -ge 1
                }
        }
        finally {
            if ($ownxFs) { $ownxFs.Dispose() }
            Remove-Item -LiteralPath $ownxHeld -ErrorAction SilentlyContinue
        }
    }
    else {
        Invoke-Case -Name 'file 无人占用退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', 'file', '__ownx_no_such_file__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
        Invoke-Case -Name 'file 占用退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'file', '__ownx_no_such_file__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'dll 无人加载退出 1' -Exe $Ownx -Expect 1 `
        -CliArgs @('--json', 'dll', '__ownx_no_such_dll__.dll') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'dll' -and $o.error.code -eq 'no_holder'
        }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxDllName = [System.IO.Path]::GetFileName($Ownx)
        Invoke-Case -Name 'dll 自身模块退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'dll', $ownxDllName) `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.command -eq 'dll' -and $o.result.holder_count -ge 1
            }
    }
    else {
        Invoke-Case -Name 'dll 自身模块退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'dll', 'ownx.exe') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    if ($IsWindows) {
        Invoke-Case -Name 'service 不存在退出 4' -Exe $Ownx -Expect 4 `
            -CliArgs @('service', '__ownx_no_such_service__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason

        Invoke-Case -Name 'service JSON 不存在' -Exe $Ownx -Expect 4 `
            -CliArgs @('--json', 'service', '__ownx_no_such_service__') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'not_found'
            }

        $ownxSvc = $null
        if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
            foreach ($n in @('EventLog', 'RpcSs')) {
                $svc = Get-Service -Name $n -ErrorAction SilentlyContinue
                if ($svc -and $svc.Status -eq 'Running') {
                    $ownxSvc = $n
                    break
                }
            }
        }
        if ($ownxSvc) {
            Invoke-Case -Name 'service 本机常见服务退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'service', $ownxSvc) `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.command -eq 'service' -and
                        $o.result.service -eq $ownxSvc -and $o.result.pid -ne 0 -and
                        ($null -eq $o.result.PSObject.Properties['holders']) -and
                        ($null -eq $o.result.PSObject.Properties['listeners'])
                }
        }
        else {
            Invoke-Case -Name 'service 本机常见服务退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'service', 'EventLog') `
                -RequiresPath '__ownx_no_running_service__' `
                -SkipReason '本机 EventLog/RpcSs 未运行或不存在，service 成功路径 skip'
        }
    }
    else {
        $ownxSystemd = Test-Path -LiteralPath '/run/systemd/system'
        if (-not $ownxSystemd) {
            Invoke-Case -Name 'service 未检测到 systemd 退出 3' -Exe $Ownx -Expect 3 `
                -CliArgs @('service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r) $r.StdErr -match '未检测到 systemd' }

            Invoke-Case -Name 'service JSON 未检测到 systemd' -Exe $Ownx -Expect 3 `
                -CliArgs @('--json', 'service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'unsupported_platform' -and
                        $o.error.message -match '未检测到 systemd'
                }

            Invoke-Case -Name 'service 本机常见服务退出 0' -Exe $Ownx -Expect 3 `
                -CliArgs @('--json', 'service', 'EventLog') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'unsupported_platform'
                }
        }
        else {
            Invoke-Case -Name 'service 不存在退出 4' -Exe $Ownx -Expect 4 `
                -CliArgs @('service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason

            Invoke-Case -Name 'service JSON 不存在' -Exe $Ownx -Expect 4 `
                -CliArgs @('--json', 'service', '__ownx_no_such_service__') `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $false -and $o.command -eq 'service' -and $o.error.code -eq 'not_found'
                }

            $ownxUnit = $null
            if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
                $ownxListed = & systemctl list-units --type=service --state=running --no-legend --plain
                if ($LASTEXITCODE -eq 0) {
                    foreach ($ownxLine in @($ownxListed)) {
                        if ($ownxLine -match '^\s*(\S+)') {
                            $ownxUnit = $Matches[1]
                            break
                        }
                    }
                }
            }
            if (-not $Ownx -or -not (Test-Path -LiteralPath $Ownx)) {
                Invoke-Case -Name 'service 运行中单元退出 0' -Exe $Ownx -Expect 0 `
                    -CliArgs @('--json', 'service', 'systemd-journald') `
                    -RequiresPath $Ownx -SkipReason $OwnxSkipReason
            }
            elseif (-not $ownxUnit) {
                throw 'systemd 已启动，但 systemctl list-units 没有 running service'
            }
            else {
                Invoke-Case -Name 'service 运行中单元退出 0' -Exe $Ownx -Expect 0 `
                    -CliArgs @('--json', 'service', $ownxUnit) `
                    -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                    -Validate { param($r)
                        $o = $r.StdOut | ConvertFrom-Json
                        $svcPid = [uint32]$o.result.pid
                        $commPath = "/proc/$svcPid/comm"
                        $commOk = $false
                        if (Test-Path -LiteralPath $commPath) {
                            $comm = (Get-Content -LiteralPath $commPath -Raw).Trim()
                            $commOk = $o.result.name -eq $comm
                        }
                        $o.ok -eq $true -and $o.command -eq 'service' -and $o.result.service -eq $ownxUnit -and
                            $svcPid -ne 0 -and $commOk -and
                            ($null -eq $o.result.PSObject.Properties['holders']) -and
                            ($null -eq $o.result.PSObject.Properties['listeners'])
                    }
            }
        }
    }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxUdp = New-Object System.Net.Sockets.UdpClient(0)
        try {
            $ownxUdpPort = ([System.Net.IPEndPoint]$ownxUdp.Client.LocalEndPoint).Port
        }
        finally {
            $ownxUdp.Close()
        }
        Invoke-Case -Name 'udp 未占用高位端口退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', 'udp', "$ownxUdpPort") `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.command -eq 'udp' -and $o.error.code -eq 'no_holder'
            }
    }
    else {
        Invoke-Case -Name 'udp 未占用高位端口退出 1' -Exe $Ownx -Expect 1 `
            -CliArgs @('--json', 'udp', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'socket 非法 PID 退出 3' -Exe $Ownx -Expect 3 `
        -CliArgs @('socket', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason

    Invoke-Case -Name 'socket JSON 非法 PID command=socket' -Exe $Ownx -Expect 3 `
        -CliArgs @('--json', 'socket', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'socket' -and $o.error.code -eq 'invalid_input' -and $null -eq $o.result
        }

    Invoke-Case -Name 'socket JSON 后置仍是 socket' -Exe $Ownx -Expect 3 `
        -CliArgs @('socket', '--json', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -eq 'socket' -and $o.error.code -eq 'invalid_input'
        }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxSockListener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $ownxSockUdp = New-Object System.Net.Sockets.UdpClient(0)
        $ownxSockListener.Start()
        try {
            $ownxSockPort = $ownxSockListener.LocalEndpoint.Port
            $ownxSockUdpPort = ([System.Net.IPEndPoint]$ownxSockUdp.Client.LocalEndPoint).Port
            Invoke-Case -Name 'socket 查自身 LISTEN 与 UDP 退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'socket', "$PID") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.command -eq 'socket' -and $o.result.pid -eq $PID -and
                        $o.result.socket_count -ge 1 -and
                        (@($o.result.sockets) | Where-Object {
                            $_.proto -eq 'tcp' -and $_.state -eq 'LISTEN' -and $_.local.port -eq $ownxSockPort -and
                                $null -eq $_.remote
                        }).Count -ge 1 -and
                        (@($o.result.sockets) | Where-Object {
                            $_.proto -eq 'udp' -and $_.local.port -eq $ownxSockUdpPort -and
                                $null -eq $_.remote -and $null -eq $_.state
                        }).Count -ge 1
                }
        }
        finally {
            $ownxSockUdp.Close()
            $ownxSockListener.Stop()
        }
    }

    Invoke-Case -Name 'files 非法 PID 退出 3' -Exe $Ownx -Expect 3 `
        -CliArgs @('files', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason

    Invoke-Case -Name 'files JSON 非法 PID command=files' -Exe $Ownx -Expect 3 `
        -CliArgs @('--json', 'files', '0') `
        -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.command -eq 'files' -and $o.error.code -eq 'invalid_input' -and $null -eq $o.result
        }

    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxFilesPath = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-smoke-files-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        $ownxFilesName = [System.IO.Path]::GetFileName($ownxFilesPath)
        $ownxFilesStream = $null
        try {
            $ownxFilesStream = [System.IO.File]::Open($ownxFilesPath, 'Create', 'ReadWrite', 'ReadWrite')
            Invoke-Case -Name 'files 持有临时文件退出 0' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'files', "$PID") `
                -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $hit = @($o.result.files) | Where-Object {
                        $_.kind -eq 'file' -and ([string]$_.path).EndsWith($ownxFilesName)
                    }
                    $o.ok -eq $true -and $o.command -eq 'files' -and $o.result.pid -eq $PID -and @($hit).Count -ge 1
                }
        }
        finally {
            if ($ownxFilesStream) { $ownxFilesStream.Dispose() }
            Remove-Item -LiteralPath $ownxFilesPath -ErrorAction SilentlyContinue
        }
    }
    else {
        Invoke-Case -Name 'files 持有临时文件退出 0' -Exe $Ownx -Expect 0 `
            -CliArgs @('--json', 'files', '1') `
            -RequiresPath $Ownx -SkipReason $OwnxSkipReason
    }

    Invoke-Case -Name 'maps 缺参 command=maps' -Exe $Ownx -Expect 2 `
        -CliArgs @('--json', 'maps') -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $s = $r.StdOut; $o = $s | ConvertFrom-Json; $o.command -eq 'maps' -and $o.error.code -eq 'usage_error' -and $null -eq $o.result }
    Invoke-Case -Name 'maps JSON 后置非法 PID' -Exe $Ownx -Expect 3 `
        -CliArgs @('maps', '0', '--json') -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $s = $r.StdOut; $o = $s | ConvertFrom-Json; $o.command -eq 'maps' -and $o.error.code -eq 'invalid_input' }
    Invoke-Case -Name 'maps help 说明区间与两条示例' -Exe $Ownx -Expect 0 `
        -CliArgs @('maps', '--help') -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
        -Validate { param($r) $s = $r.StdOut; $s.Contains('RSS') -and $s.Contains('ownx maps $PID') -and $s.Contains('ownx --json maps $$') }
    if ($Ownx -and (Test-Path -LiteralPath $Ownx)) {
        $ownxMapsPath = Join-Path ([System.IO.Path]::GetTempPath()) ("ownx-中文 maps-{0}.tmp" -f [guid]::NewGuid().ToString('N'))
        $ownxMapsName = [System.IO.Path]::GetFileName($ownxMapsPath)
        $ownxMapsView = $null
        try {
            $ownxMapsFile = [System.IO.File]::Open($ownxMapsPath, 'Create', 'ReadWrite', 'ReadWrite')
            $ownxMapsFile.SetLength(8192)
            try {
                $ownxMapsObject = [System.IO.MemoryMappedFiles.MemoryMappedFile]::CreateFromFile($ownxMapsFile, [NullString]::Value, 8192,
                    [System.IO.MemoryMappedFiles.MemoryMappedFileAccess]::ReadWrite,
                    [System.IO.HandleInheritability]::None, $true)
                try { $ownxMapsView = $ownxMapsObject.CreateViewAccessor() }
                finally { $ownxMapsObject.Dispose() }
            }
            finally { $ownxMapsFile.Dispose() }
            Invoke-Case -Name 'maps 原文件句柄关闭仍可见' -Exe $Ownx -Expect 0 `
                -CliArgs @('--json', 'maps', "$PID") -RequiresPath $Ownx -SkipReason $OwnxSkipReason `
                -Validate {
                    param($r)
                    $s = $r.StdOut
                    $o = $s | ConvertFrom-Json
                    $hit = @($o.result.maps | Where-Object { ([string]$_.path).EndsWith($ownxMapsName) -and $_.mapped_bytes -ge 8192 -and $_.start_address -match '^0x[0-9a-f]+$' })
                    $o.ok -eq $true -and $o.command -eq 'maps' -and $o.result.pid -eq $PID -and $hit.Count -ge 1
                }
        }
        finally {
            if ($ownxMapsView) { $ownxMapsView.Dispose() }
            Remove-Item -LiteralPath $ownxMapsPath -ErrorAction SilentlyContinue
        }
    }

}

# ---------------------------------------------------------------- 汇总

Write-ResultTable

$passed = @($script:Results | Where-Object { $_.Status -eq 'PASS' }).Count
$failed = @($script:Results | Where-Object { $_.Status -eq 'FAIL' }).Count
$skipped = @($script:Results | Where-Object { $_.Status -eq 'SKIP' }).Count

Write-Host ''
if ($script:UseColor) {
    Write-Host '汇总：' -NoNewline
    Write-Host " 通过 $passed" -ForegroundColor Green -NoNewline
    Write-Host ' /' -NoNewline
    Write-Host " 失败 $failed" -ForegroundColor ($failed -gt 0 ? 'Red' : 'DarkGray') -NoNewline
    Write-Host ' /' -NoNewline
    Write-Host " 跳过 $skipped" -ForegroundColor ($skipped -gt 0 ? 'Yellow' : 'DarkGray') -NoNewline
    Write-Host " （共 $($script:Results.Count) 条）"
}
else {
    Write-Host "汇总： 通过 $passed / 失败 $failed / 跳过 $skipped （共 $($script:Results.Count) 条）"
}

if ($Json) {
    $report = [ordered]@{
        generated_at = (Get-Date).ToString('o')
        tool         = $Tool
        pathx        = $Pathx
        whichx       = $Whichx
        timex        = $Timex
        jsoncheck    = $Jsoncheck
        gitrecent    = $Gitrecent
        linex        = $Linex
        diffline     = $Diffline
        newerx       = $Newerx
        envx         = $Envx
        kvx          = $Kvx
        gitwhy       = $Gitwhy
        runx         = $Runx
        sizex        = $Sizex
        retryx       = $Retryx
        waitx        = $Waitx
        portcheck    = $Portcheck
        dnsx         = $Dnsx
        emptyx       = $Emptyx
        exitx        = $Exitx
        recentx      = $Recentx
        urlx         = $Urlx
        logx         = $Logx
        driftx       = $Driftx
        hashx        = $Hashx
        headx        = $Headx
        encx         = $Encx
        proctree     = $Proctree
        watchfile    = $Watchfile
        pidofx       = $Pidofx
        ownx         = $Ownx
        fixtures     = $Fixtures
        summary      = [ordered]@{ total = $script:Results.Count; passed = $passed; failed = $failed; skipped = $skipped }
        cases        = @($script:Results | ForEach-Object {
            [ordered]@{
                name = $_.Name; command = $_.Command; expected = $_.Expected; actual = $_.Actual
                status = $_.Status; summary = $_.Summary; note = $_.Note
                stdout = $_.StdOut; stderr = $_.StdErr
            }
        })
    }
    # 变量名避开 $Json（与 -Json 开关同名，PowerShell 变量名大小写不敏感，赋值会因类型不匹配报错）
    $reportJson = $report | ConvertTo-Json -Depth 6
    [System.IO.File]::WriteAllText($ReportPath, $reportJson + "`n", [System.Text.UTF8Encoding]::new($false))
    Write-Note "结果已写入：$ReportPath"
}

Remove-Item -LiteralPath $script:StdErrFile -Force -ErrorAction SilentlyContinue
exit ($failed -gt 0 ? 1 : 0)
