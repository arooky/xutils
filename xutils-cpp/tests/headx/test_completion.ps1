param(
    [Parameter(Mandatory)][string] $Executable,
    [string] $CompletionScript
)
$ErrorActionPreference = 'Stop'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('headx-completion-' + [guid]::NewGuid().ToString('N'))
$originalPath = $env:PATH
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    if ($CompletionScript) {
        # 仅供实现阶段从模板做轻量复现；CTest 不传此参数，使用实际产物。
        $text = Get-Content -LiteralPath $CompletionScript -Raw
    } else {
        $info = [Diagnostics.ProcessStartInfo]::new($Executable)
        $info.UseShellExecute = $false
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        # 补全脚本按 UTF-8 输出。继承 CP936 可能把注释后的换行误读成双字节字符。
        $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false, $true)
        $info.StandardErrorEncoding = [Text.UTF8Encoding]::new($false, $true)
        $info.ArgumentList.Add('completion')
        $info.ArgumentList.Add('pwsh')
        $process = [Diagnostics.Process]::Start($info)
        $text = $process.StandardOutput.ReadToEnd()
        $diagnostic = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0 -or $diagnostic) { throw '生成补全脚本失败' }
        $process.Dispose()
    }
    $script = Join-Path $temporary 'completion.ps1'
    [IO.File]::WriteAllText($script, $text, [Text.UTF8Encoding]::new($false))
    $tokens = $null; $errors = $null
    [Management.Automation.Language.Parser]::ParseFile($script, [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors.Count) { throw ($errors | Out-String) }
    . $script
    $env:PATH = (Split-Path -Parent $Executable) + [IO.Path]::PathSeparator + $env:PATH
    Push-Location $temporary
    try {
        $special = 'space $money ''quote.txt'
        foreach ($name in @($special, '--path.txt', '--hex', 'normal.txt', 'completion-file.txt')) {
            [IO.File]::WriteAllText((Join-Path $temporary $name), '自建补全夹具')
        }
        $cases = @(
            @{ Line = 'headx --hex '; Want = '16'; Reject = @('completion','man') },
            @{ Line = 'headx --hex 3'; Want = '32' },
            @{ Line = 'headx --entries --diag'; Want = '--diagnose' },
            @{ Line = 'headx --files0-f'; Want = '--files0-from' },
            @{ Line = 'headx --files0-from norm'; File = 'normal.txt'; Reject = @('completion','man','16') },
            @{ Line = 'headx --hex=3'; Want = '--hex=32' },
            @{ Line = 'headx --hex='; Want = '--hex=16' },
            @{ Line = 'headx --hex 16 '; File = 'normal.txt'; Reject = @('completion','man') },
            @{ Line = 'headx -- --p'; File = '--path.txt'; Reject = @('--pe','--pe-links') },
            @{ Line = 'headx -- --hex '; File = 'normal.txt'; Reject = @('16','completion','man') },
            @{ Line = 'headx completion p'; Want = 'pwsh' },
            @{ Line = 'headx -q completion -- p'; Want = 'pwsh' },
            @{ Line = 'headx completion pwsh '; Reject = @('bash','zsh','pwsh') },
            @{ Line = 'headx normal.txt c'; File = 'completion-file.txt'; Reject = @('completion') },
            @{ Line = 'headx --json c'; File = 'completion-file.txt'; Reject = @('completion') },
            @{ Line = 'headx sp'; File = $special },
            @{ Line = "headx 'spa"; File = $special },
            @{ Line = 'headx --hex 3 normal.txt'; Cursor = 'headx --hex 3'.Length; Want = '32' },
            @{ Line = 'headx --p normal.txt'; Cursor = 'headx --p'.Length; Want = '--pe-links' },
            @{ Line = 'headx sp --hex 16'; Cursor = 'headx sp'.Length; File = $special },
            @{ Line = 'headx c normal.txt'; Cursor = 'headx c'.Length; Want = 'completion' }
        )
        foreach ($case in $cases) {
            $cursor = if ($case.ContainsKey('Cursor')) { $case.Cursor } else { $case.Line.Length }
            $actual = @([Management.Automation.CommandCompletion]::CompleteInput($case.Line, $cursor, $null).CompletionMatches)
            $texts = @($actual.CompletionText)
            if ($case.Want -and $case.Want -notin $texts) { throw "缺少候选：$($case.Line) -> $($texts -join ', ')" }
            foreach ($reject in $case.Reject) {
                if ($reject -in $texts) { throw "误荐候选 $reject：$($case.Line)" }
            }
            if ($case.File) {
                $found = $false
                foreach ($candidate in $actual) {
                    $parseErrors = $null; $parseTokens = $null
                    $ast = [Management.Automation.Language.Parser]::ParseInput("headx $($candidate.CompletionText)", [ref]$parseTokens, [ref]$parseErrors)
                    $command = $ast.Find({ param($node) $node -is [Management.Automation.Language.CommandAst] }, $true)
                    if ($parseErrors.Count -or $command.CommandElements.Count -ne 2) { continue }
                    $argument = $command.CommandElements[1]
                    if ($argument -isnot [Management.Automation.Language.StringConstantExpressionAst]) { continue }
                    # 插入结果必须仍为一个字面路径，不能把 $ 或引号解释成表达式。
                    $expected = [IO.Path]::GetFullPath((Join-Path $temporary $case.File))
                    $got = [IO.Path]::GetFullPath((Join-Path $temporary $argument.Value))
                    if ($got -eq $expected) { $found = $true; break }
                }
                if (-not $found) { throw "没有可安全插入的路径：$($case.Line) -> $($texts -join ', ')" }
            }
            Write-Host "PASS $($case.Line) @ $cursor"
        }
    } finally { Pop-Location }
} finally {
    $env:PATH = $originalPath
    $resolved = [IO.Path]::GetFullPath($temporary)
    if ($resolved -ne (Join-Path ([IO.Path]::GetTempPath()) (Split-Path $temporary -Leaf))) { throw '临时目录归属异常' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
