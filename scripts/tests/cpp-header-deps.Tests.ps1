[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RunDirectory,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$run = [IO.Path]::GetFullPath($RunDirectory)
if (Test-Path -LiteralPath $run) { throw "回归目录必须全新且独占：$run" }
New-Item -ItemType Directory -Path $run | Out-Null
$src = Join-Path $run '源码 中文 空格'
$build = Join-Path $run 'build 空格'
New-Item -ItemType Directory -Path $src | Out-Null
$oldLanguage = $env:VSLANG
$commands = [Collections.Generic.List[object]]::new()
$ansi = [Text.Encoding]::UTF8
if ($IsWindows) {
    Add-Type 'using System.Runtime.InteropServices; public static class XutilsDepsCodePage { [DllImport("kernel32.dll")] public static extern uint GetACP(); }'
    $ansi = [Text.Encoding]::GetEncoding([int][XutilsDepsCodePage]::GetACP())
    if (-not (Get-Command cl -ErrorAction SilentlyContinue)) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
        $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($LASTEXITCODE -ne 0 -or -not $vs) { throw '找不到 MSVC 开发环境' }
        & (Join-Path $vs 'Common7/Tools/Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
    }
}

function Invoke-Checked([string]$Name, [string]$Exe, [string[]]$Arguments, [int]$ExpectedExitCode = 0) {
    & $Exe @Arguments > "$run/$Name.stdout.raw" 2> "$run/$Name.stderr.raw"
    $code = $LASTEXITCODE
    $commands.Add(@{name=$Name;cwd=(Get-Location).Path;exe=$Exe;arguments=$Arguments;exitCode=$code})
    $commands | ConvertTo-Json -Depth 10 | Set-Content "$run/commands.json" -Encoding utf8
    $bytes = [IO.File]::ReadAllBytes("$run/$Name.stdout.raw")
    try { $text = [Text.UTF8Encoding]::new($false, $true).GetString($bytes) }
    catch [Text.DecoderFallbackException] { $text = $ansi.GetString($bytes) }
    $text | Set-Content "$run/$Name.stdout.txt" -Encoding utf8
    if ($code -ne $ExpectedExitCode) { throw "$Name 退出 $code，预期 $ExpectedExitCode，见 $run" }
    return $text
}
function Assert-True([bool]$Value, [string]$Message) {
    if (-not $Value) { throw $Message }
}
function Get-Artifact([string]$Path) {
    @{path=$Path;sha256=(Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash;mtime=(Get-Item -LiteralPath $Path).LastWriteTimeUtc.Ticks}
}

$module = (Join-Path $repo 'xutils-cpp/cmake/MsvcIncludes.cmake').Replace('\', '/')
Set-Content -LiteralPath "$src/CMakeLists.txt" -Encoding utf8 -Value @"
cmake_minimum_required(VERSION 3.25)
include("$module")
project(header_deps LANGUAGES CXX)
xutils_configure_msvc_includes()
add_executable(probe main.cpp)
if(MSVC)
  target_compile_options(probe PRIVATE /utf-8)
endif()
"@
Set-Content -LiteralPath "$src/main.cpp" -Encoding utf8 -Value @'
#include "头 文件.hpp"
#include <cstdio>
int main() { std::printf("%d\n", VALUE); }
'@
$header = Join-Path $src '头 文件.hpp'
Set-Content -LiteralPath $header -Encoding utf8 -Value '#define VALUE 11'
Push-Location $src
try {
    Invoke-Checked configure cmake @('-S',$src,'-B',$build,'-G','Ninja',"-DCMAKE_BUILD_TYPE=$Configuration") | Out-Null
    $compilerFile = Get-ChildItem "$build/CMakeFiles/*/CMakeCXXCompiler.cmake" | Select-Object -First 1
    $msvc = (Get-Content -LiteralPath $compilerFile.FullName -Raw) -match 'set\(CMAKE_CXX_COMPILER_ID "MSVC"\)'
    if ($msvc) {
        $compilerText = Get-Content -LiteralPath $compilerFile.FullName -Raw
        $compilerText = $compilerText -replace 'set\(CMAKE_CXX_CL_SHOWINCLUDES_PREFIX "[^"]*"\)', 'set(CMAKE_CXX_CL_SHOWINCLUDES_PREFIX "broken cached prefix: ")'
        Set-Content -LiteralPath $compilerFile.FullName -Value $compilerText -Encoding utf8
        Invoke-Checked repair-cache cmake @('-S',$src,'-B',$build) | Out-Null
        Assert-True (-not (Get-Content "$build/CMakeFiles/rules.ninja" -Raw).Contains('broken cached prefix:')) '未修复旧缓存的 Ninja 前缀'
        $env:VSLANG = '2052'
        Invoke-Checked compiler cl @('/nologo','/utf-8','/showIncludes','/c','main.cpp','/Foactual.obj') | Out-Null
    }
    Invoke-Checked initial cmake @('--build',$build,'--verbose') | Out-Null
    $suffix = if ($msvc) { '.obj' } else { '.o' }
    $object = Join-Path $build "CMakeFiles/probe.dir/main.cpp$suffix"
    $exe = Join-Path $build $(if ($IsWindows) { 'probe.exe' } else { 'probe' })
    $initialObject = Get-Artifact $object
    $initialExe = Get-Artifact $exe
    Assert-True ((Invoke-Checked initial-value $exe @()).Trim() -eq '11') '初次产物不是 11'
    $deps = Invoke-Checked deps ninja @('-C',$build,'-t','deps',"CMakeFiles/probe.dir/main.cpp$suffix")
    $found = $false
    foreach ($line in ($deps -split '\r?\n')) {
        if ($line -match '^    (.+)$') {
            $path = [IO.Path]::GetFullPath($Matches[1], $build)
            if ($path -eq [IO.Path]::GetFullPath($header)) { $found = $true }
        }
    }
    Assert-True $found "具体中文/空格头文件未进入 Ninja 依赖图：$header"
    Set-Content -LiteralPath $header -Encoding utf8 -Value '#define VALUE 22'
    $incremental = Invoke-Checked incremental cmake @('--build',$build,'--verbose')
    $changedObject = Get-Artifact $object
    $changedExe = Get-Artifact $exe
    Assert-True ($incremental.Contains('main.cpp')) '只改头文件未重编 main.cpp'
    Assert-True ($initialObject.sha256 -ne $changedObject.sha256) '头改动未改变对象哈希'
    Assert-True ($initialExe.sha256 -ne $changedExe.sha256) '头改动未改变产物哈希'
    Assert-True ((Invoke-Checked incremental-value $exe @()).Trim() -eq '22') '头改动后产物不是 22'
    $noop = Invoke-Checked noop cmake @('--build',$build,'--verbose')
    Assert-True ($noop.Contains('ninja: no work to do.')) '无改动构建仍有工作'
    $noopObject = Get-Artifact $object
    $noopExe = Get-Artifact $exe
    Assert-True ($noopObject.mtime -eq $changedObject.mtime -and $noopObject.sha256 -eq $changedObject.sha256) '无改动构建重编了对象'
    Assert-True ($noopExe.mtime -eq $changedExe.mtime -and $noopExe.sha256 -eq $changedExe.sha256) '无改动构建重写了产物'
    Invoke-Checked reconfigure cmake @('-S',$src,'-B',$build) | Out-Null
    Assert-True ((Invoke-Checked reconfigure-noop cmake @('--build',$build,'--verbose')).Contains('ninja: no work to do.')) '重复配置后发生不必要重编'
    $mainText = Get-Content -LiteralPath "$src/main.cpp" -Raw
    Add-Content -LiteralPath "$src/main.cpp" -Value '#error xutils-deps-expected-failure' -Encoding utf8
    $failure = Invoke-Checked compiler-failure cmake @('--build',$build,'--verbose') 1
    Assert-True ($failure.Contains('xutils-deps-expected-failure') -or (Get-Content "$run/compiler-failure.stderr.raw" -Raw).Contains('xutils-deps-expected-failure')) '编译失败诊断被启动器吞掉'
    Set-Content -LiteralPath "$src/main.cpp" -Value $mainText -Encoding utf8
    Invoke-Checked recover cmake @('--build',$build) | Out-Null
    Assert-True ((Invoke-Checked recovered-value $exe @()).Trim() -eq '22') '编译失败恢复后产物不是 22'
    @{platform=$(if($IsWindows){'win-x64'}else{'linux-x64'});configuration=$Configuration;compilerFailureExitCode=1;header=$header;exactHeaderDependency=$found;initialObject=$initialObject;changedObject=$changedObject;initialExe=$initialExe;changedExe=$changedExe;noopObject=$noopObject;noopExe=$noopExe;msvc=$msvc;status='passed'} |
        ConvertTo-Json -Depth 10 | Set-Content "$run/result.json" -Encoding utf8
    Write-Output "PASS：具体头依赖、11→22 增量重编、无改动及重复配置不重编；证据 $run"
} finally {
    Pop-Location
    $env:VSLANG = $oldLanguage
}
