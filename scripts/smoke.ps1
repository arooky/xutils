#Requires -Version 7
<#
.SYNOPSIS
    xutils CLI 工具的端到端 smoke 测试（第三层测试：黑盒进程级抽查）。

.DESCRIPTION
    工具与技术栈由 smoke/tools.ps1 登记。
    .NET 优先 bin\Debug\net10.0，其次 bin\Release\net10.0；
    Go 优先 xutils-go/dist，缺失时 go build，工具链不可用时相应用例 SKIP；
    C++ 优先 xutils-cpp/build/apps/<name>，缺失且 -Build 时 cmake preset，工具链不可用时 SKIP。
    在 samples/fixtures 夹具上跑一组典型用例，逐条对比实际退出码与期望退出码，
    必要时附加 stdout 内容校验（如 --json 可被 ConvertFrom-Json 解析且 ok=true）。
    结果以对齐表格输出，末尾汇总 通过 / 失败 / 跳过 计数；有失败时脚本退出码为 1。

.PARAMETER Tool
    只跑登记中的指定工具，默认 all；名称忽略大小写并支持参数补全。

.PARAMETER Build
    先执行所选技术栈构建再定位：.NET Debug、Go build 或 C++ cmake preset。

.PARAMETER Generate
    夹具缺失时（或强制）先运行 samples/generate.ps1 重建夹具。

.PARAMETER FixturesRoot
    夹具根目录，默认 samples/fixtures；并行会话可各自指向仓库外的独立目录（配合 -Generate 生成）。

.PARAMETER Json
    把完整结果表另存为 JSON。未指定 ReportPath 时会覆盖 scripts/smoke-report.json。

.PARAMETER ReportPath
    与 -Json 同用，在已有目录中创建本次专用报告，不覆盖旧文件。

.EXAMPLE
    pwsh scripts/smoke.ps1

.EXAMPLE
    pwsh scripts/smoke.ps1 -Build -Generate -Tool pathx -Json

.EXAMPLE
    pwsh scripts/smoke.ps1 -Generate -FixturesRoot $env:TEMP/xutils-fixtures-run1
#>
[CmdletBinding()]
param(
    # 登记仅提供名称，不定位产物；PowerShell 的 -in 仍按原 ValidateSet 忽略大小写。
    [ArgumentCompleter({
        param($commandName, $parameterName, $wordToComplete)
        @('all') + @(& (Join-Path $PSScriptRoot 'smoke/tools.ps1') | ForEach-Object { $_.Name }) |
            Where-Object { $_ -like "$wordToComplete*" } | Sort-Object
    })]
    [ValidateScript({ $_ -in @('all') + @(& (Join-Path $PSScriptRoot 'smoke/tools.ps1') | ForEach-Object { $_.Name }) }, ErrorMessage = 'Tool 必须为 smoke/tools.ps1 中的工具名称或 all。')]
    [string] $Tool = 'all',
    [switch] $Build,
    [switch] $Generate,
    [string] $FixturesRoot,
    [switch] $Json,
    # CI 显式指定本次 Release/AOT 实物，禁止自动回退到旧 Debug 或重新构建。
    [string] $BinariesRoot,
    [ValidateNotNullOrEmpty()][string] $ReportPath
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
$newReport = $PSBoundParameters.ContainsKey('ReportPath')
if ($newReport) {
    if (-not $Json) { throw '-ReportPath 需要 -Json' }
    $ReportPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportPath)
    if ((Test-Path -LiteralPath $ReportPath) -or -not [IO.Directory]::Exists([IO.Path]::GetDirectoryName($ReportPath))) {
        throw '-ReportPath 需要已有目录中的新文件'
    }
} else {
    $ReportPath = Join-Path $PSScriptRoot 'smoke-report.json'
}
if ($BinariesRoot) {
    if ($Build) { throw '-BinariesRoot 不能与 -Build 同时使用' }
    $BinariesRoot = [System.IO.Path]::GetFullPath($BinariesRoot)
}

# 必须在入口作用域 dot-source；不要改为 & 调用或包进函数，否则会改变
# $script:Results、局部夹具变量、Validate 闭包与工具段辅助函数的可见范围。
$SmokeRoot = Join-Path $PSScriptRoot 'smoke'
$SmokeTools = @(& (Join-Path $SmokeRoot 'tools.ps1'))
. (Join-Path $SmokeRoot 'runtime.ps1')
# dot-source 中 exit 只结束被加载文件；未到尾部时将原退出码传回公开入口。
$SmokePreparationCompleted = $false
. (Join-Path $SmokeRoot 'prepare.ps1')
if (-not $SmokePreparationCompleted) { exit $LASTEXITCODE }
. (Join-Path $SmokeRoot 'fixtures.ps1')
foreach ($registration in ($SmokeTools | Sort-Object CaseOrder)) {
    $SmokeCaseCompleted = $false
    . (Join-Path $SmokeRoot "cases/$($registration.Name).ps1")
    if (-not $SmokeCaseCompleted) { exit $LASTEXITCODE }
}
. (Join-Path $SmokeRoot 'report.ps1')
exit $LASTEXITCODE
