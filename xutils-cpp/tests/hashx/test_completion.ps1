param([Parameter(Mandatory)][string] $Executable)
$ErrorActionPreference = 'Stop'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('hashx-completion-' + [guid]::NewGuid().ToString('N'))
$originalPath = $env:PATH
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.ArgumentList.Add('completion')
    $info.ArgumentList.Add('pwsh')
    $process = [Diagnostics.Process]::Start($info)
    $text = $process.StandardOutput.ReadToEnd()
    $diagnostic = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0 -or $diagnostic) { throw 'Unable to generate completion' }
    $process.Dispose()
    $file = Join-Path $temporary 'completion.ps1'
    [IO.File]::WriteAllText($file, $text, [Text.UTF8Encoding]::new($false))
    $tokens = $null; $errors = $null
    [Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors.Count) { throw ($errors | Out-String) }
    . $file
    $env:PATH = (Split-Path -Parent $Executable) + [IO.Path]::PathSeparator + $env:PATH
    Push-Location $temporary
    try {
        $name = 'space $money ''quote.txt'
        [IO.File]::WriteAllText((Join-Path $temporary $name), 'synthetic')
        $cases = @(
            @{ Line = 'hashx completion p'; Want = 'pwsh' },
            @{ Line = 'hashx hash --algorithm sh'; Want = 'sha256' },
            @{ Line = 'hashx hash --algorithm=sh'; Want = '--algorithm=sha256' },
            @{ Line = 'hashx hash -ash'; Want = '-asha256' },
            @{ Line = 'hashx manifest --f'; Want = '--follow' },
            @{ Line = 'hashx hash '; Want = "'space `$money ''quote.txt'" },
            @{ Line = 'hashx hash sp'; Want = "'space `$money ''quote.txt'" },
            @{ Line = 'hashx hash --algorithm s normal.txt'; Cursor = 24; Want = 'sha256' }
        )
        foreach ($case in $cases) {
            $cursor = if ($case.ContainsKey('Cursor')) { $case.Cursor } else { $case.Line.Length }
            $result = [Management.Automation.CommandCompletion]::CompleteInput($case.Line, $cursor, $null)
            $actual = @($result.CompletionMatches.CompletionText)
            if ($case.Want -notin $actual) { throw "Completion failed: $($case.Line) -> $($actual -join ', ')" }
            Write-Host "PASS $($case.Line)"
        }
    } finally { Pop-Location }
} finally {
    $env:PATH = $originalPath
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
