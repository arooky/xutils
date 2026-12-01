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

# 上述函数由入口 dot-source 后直接使用，不另建模块作用域。
