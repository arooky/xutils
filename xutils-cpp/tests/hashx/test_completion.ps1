param([Parameter(Mandatory)][string] $Executable, [string] $CompletionScript)
$ErrorActionPreference = 'Stop'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('hashx-completion-' + [guid]::NewGuid().ToString('N'))
$originalPath = $env:PATH
$originalHome = $HOME
$createdFiles = [Collections.Generic.List[string]]::new()
$createdDirectories = [Collections.Generic.List[string]]::new()
New-Item -ItemType Directory -Path $temporary | Out-Null
function New-FixtureFile([string] $Name) {
    $path = Join-Path $temporary $Name
    [IO.File]::WriteAllText($path, 'synthetic')
    $createdFiles.Add($path)
}
function Get-Completion([string] $Line, [int] $Cursor = $Line.Length) {
    $result = [Management.Automation.CommandCompletion]::CompleteInput($Line, $Cursor, $null)
    @($result.CompletionMatches | Where-Object { $_.ListItemText -ne '(no matches)' })
}
function Assert-Completion([string] $Line, [string] $Want, [int] $Cursor = $Line.Length) {
    $actual = @(Get-Completion $Line $Cursor)
    if ($Want -cnotin @($actual.CompletionText)) { throw "Completion failed: $Line -> $($actual.CompletionText -join ', ')" }
    Write-Host "PASS $Line -> $Want"
}
function Assert-NoCompletion([string] $Line) {
    $actual = @(Get-Completion $Line)
    if ($actual.Count) { throw "Unexpected completion: $Line -> $($actual.CompletionText -join ', ')" }
    Write-Host "PASS no matches: $Line"
}
function Assert-Literal([string] $Text, [string] $Want) {
    $tokens = $null; $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseInput('hashx ' + $Text, [ref]$tokens, [ref]$errors)
    $command = $ast.Find({ param($node) $node -is [Management.Automation.Language.CommandAst] }, $true)
    if ($errors.Count -or $command.CommandElements.Count -ne 2 -or
        $command.CommandElements[1] -isnot [Management.Automation.Language.StringConstantExpressionAst] -or
        $command.CommandElements[1].Value -cne $Want) { throw "Unsafe/nonliteral insertion: $Text" }
}
try {
    $file = Join-Path $temporary 'completion.ps1'
    if ($CompletionScript) {
        [IO.File]::Copy($CompletionScript, $file)
    } else {
        $info = [Diagnostics.ProcessStartInfo]::new($Executable)
        $info.UseShellExecute = $false
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
        $info.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
        $info.ArgumentList.Add('completion')
        $info.ArgumentList.Add('pwsh')
        $process = [Diagnostics.Process]::Start($info)
        try {
            $text = $process.StandardOutput.ReadToEnd()
            $diagnostic = $process.StandardError.ReadToEnd()
            $process.WaitForExit()
            if ($process.ExitCode -ne 0 -or $diagnostic) { throw 'Unable to generate completion' }
            [IO.File]::WriteAllText($file, $text, [Text.UTF8Encoding]::new($false))
        } finally { $process.Dispose() }
    }
    $createdFiles.Add($file)
    $tokens = $null; $errors = $null
    [Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors.Count) { throw ($errors | Out-String) }
    . $file
    $env:PATH = (Split-Path -Parent $Executable) + [IO.Path]::PathSeparator + $env:PATH
    Push-Location $temporary
    try {
        $names = @('space $money ''quote.txt', 'single''quote.txt', 'tick`name.txt', '中文文件.txt',
            '--path.txt', '--algorithm', 'sh-file.txt', 'bad-enum.txt', 'normal.txt', 'completion-file.txt',
            'equal=name.txt', '[literal].txt', '$(HASHX_UNSAFE).txt')
        if (-not $IsWindows) { $names += "line`nbreak.txt" }
        foreach ($name in $names) { New-FixtureFile $name }
        foreach ($name in @('space dir', 'literal[dir]')) {
            $path = Join-Path $temporary $name
            [IO.Directory]::CreateDirectory($path) | Out-Null
            $createdDirectories.Add($path)
        }
        New-FixtureFile 'space dir/nested file.txt'
        New-FixtureFile 'literal[dir]/nested.txt'
        foreach ($option in @('-a', '--algorithm')) {
            Assert-Completion "hashx hash $option sh" 'sha256'
            Assert-Completion "hashx hash $option " 'sha256'
            Assert-Completion "hashx hash $option SH" 'sha256'
            Assert-NoCompletion "hashx hash $option bad"
            Assert-NoCompletion "hashx hash $option --p"
            foreach ($value in @('completion', 'man', 'hash', '--')) {
                Assert-Completion "hashx hash $option $value --f" '--files-from'
            }
        }
        Assert-Completion 'hashx hash --algorithm=sh' '--algorithm=sha256'
        Assert-Completion 'hashx hash --algorithm=' '--algorithm=sha256'
        Assert-Completion 'hashx hash -ash' '-asha256'
        Assert-NoCompletion 'hashx hash --algorithm=bad'
        Assert-NoCompletion 'hashx hash -abad'
        foreach ($spec in @(@('verify', '--root'), @('hash', '--files-from'), @('hash', '--files0-from'))) {
            $cmd, $option = $spec
            Assert-Completion "hashx $cmd $option sh" "'sh-file.txt'"
            Assert-Completion "hashx $cmd $option " "'sh-file.txt'"
            Assert-Completion "hashx $cmd $option=sh" "'$option=sh-file.txt'"
            Assert-Completion "hashx $cmd $option=" "'$option=sh-file.txt'"
            Assert-Completion "hashx $cmd $option --p" "'--path.txt'"
            foreach ($value in @('completion', 'man', 'hash', '--')) {
                Assert-Completion "hashx $cmd $option $value n" "'normal.txt'"
                Assert-Completion "hashx $cmd $option=$value n" "'normal.txt'"
            }
            $quoted = "'$option=space `$money ''quote.txt'"
            Assert-Completion "hashx $cmd $option=sp" $quoted
            Assert-Literal $quoted "$option=space `$money 'quote.txt"
        }
        Assert-NoCompletion 'hashx manifest --exclude '
        Assert-NoCompletion 'hashx manifest --exclude=sp'
        Assert-Completion 'hashx verify --strict --exclude completion n' "'normal.txt'"
        Assert-Completion 'hashx --files-from completion hash n' "'normal.txt'"
        Assert-Completion 'hashx no' "'normal.txt'"
        Assert-Completion 'hashx normal.txt no' "'normal.txt'"
        Assert-Completion 'hashx -- no' "'normal.txt'"
        Assert-Completion 'hashx --files-from no' "'normal.txt'"
        Assert-Completion 'hashx --files' '--files-from'
        Assert-Completion 'hashx completion p' 'pwsh'
        Assert-Completion 'hashx -q completion -- p' 'pwsh'
        Assert-Completion 'hashx completion --h' '--help'
        Assert-Completion 'hashx man --h' '--help'
        foreach ($line in @('hashx completion bad', 'hashx completion bash ', 'hashx completion -- bash ',
                'hashx completion --progress', 'hashx completion --algorithm sh', 'hashx man ', 'hashx man -- ', 'hashx man --algorithm sh')) {
            Assert-NoCompletion $line
        }
        Assert-Completion 'hashx manifest --f' '--follow'
        Assert-Completion 'hashx manifest --d' '--directories'
        Assert-Completion 'hashx diff --m' '--manifests'
        Assert-Completion 'hashx diff --manifests --r' '--renames'
        Assert-Completion 'hashx compare --f' '--fast'
        Assert-Completion 'hashx duplicates --q' '--quick'
        Assert-Completion 'hashx diff --e' '--exclude'
        Assert-Completion 'hashx hash -- --p' "'--path.txt'"
        Assert-Completion 'hashx hash -- --algorithm n' "'normal.txt'"
        Assert-Completion 'hashx hash completion n' "'normal.txt'"
        Assert-Completion 'hashx hash man n' "'normal.txt'"
        Assert-Completion 'hashx verify --root -- --s' '--strict'
        $prefixes = @('sp', 'si', 'ti', '中', 'eq', '[', "'`$(")
        $expected = @('space $money ''quote.txt', 'single''quote.txt', 'tick`name.txt', '中文文件.txt',
            'equal=name.txt', '[literal].txt', '$(HASHX_UNSAFE).txt')
        for ($i = 0; $i -lt $prefixes.Count; ++$i) {
            $quoted = "'" + $expected[$i].Replace("'", "''") + "'"
            Assert-Completion ('hashx hash ' + $prefixes[$i]) $quoted
            Assert-Literal $quoted $expected[$i]
        }
        Assert-Completion "hashx hash 'spa" "'space `$money ''quote.txt'"
        Assert-Completion 'hashx hash "spa' "'space `$money ''quote.txt'"
        Assert-Completion 'hashx hash literal[dir]/ne' "'literal[dir]/nested.txt'"
        Assert-Completion "hashx hash '--files-from=literal[dir]/ne'" "'--files-from=literal[dir]/nested.txt'"
        Assert-Completion "hashx hash '--files0-from=literal[dir]/ne'" "'--files0-from=literal[dir]/nested.txt'"
        Assert-Completion "hashx verify '--root=literal[dir]/ne'" "'--root=literal[dir]/nested.txt'"
        Assert-Completion "hashx hash 'space dir/ne" "'space dir/nested file.txt'"
        if (-not $IsWindows) {
            Assert-Completion 'hashx hash li' "'line`nbreak.txt'"
            Assert-Literal "'line`nbreak.txt'" "line`nbreak.txt"
        }
        Set-Variable -Name HOME -Value $temporary -Force
        $homePath = $temporary + '/space $money ''quote.txt'
        Assert-Completion 'hashx hash ~/sp' ("'" + $homePath.Replace("'", "''") + "'")
        Assert-Completion 'hashx hash --files-from=~/sp' ("'--files-from=" + $homePath.Replace("'", "''") + "'")
        Assert-Completion 'hashx hash --algorithm sha512 normal.txt' 'sha256' 'hashx hash --algorithm sh'.Length
        Assert-Completion 'hashx verify --root sh completion --' "'sh-file.txt'" 'hashx verify --root sh'.Length
        Assert-Completion 'hashx completion pwsh normal.txt' 'pwsh' 'hashx completion p'.Length
        Assert-Completion 'hashx hash --algorithm=sha512 completion --' '--algorithm=sha256' 'hashx hash --algorithm=sh'.Length
        Assert-Completion 'hashx hash --files-from=sh-file.txt completion --' "'--files-from=sh-file.txt'" 'hashx hash --files-from=sh'.Length
        Assert-Completion 'hashx ha --algorithm sha256' 'hash' 'hashx ha'.Length
        if (Test-Path -LiteralPath (Join-Path $temporary 'HASHX_UNSAFE')) { throw 'Completion executed user content' }
        Write-Host 'PASS cursor context and literal insertion safety'
    } finally { Pop-Location }
} finally {
    $env:PATH = $originalPath
    Set-Variable -Name HOME -Value $originalHome -Force
    foreach ($path in $createdFiles) { if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) } }
    for ($i = $createdDirectories.Count - 1; $i -ge 0; --$i) {
        if (-not [IO.Directory]::EnumerateFileSystemEntries($createdDirectories[$i]).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($createdDirectories[$i], $false)
        }
    }
    if (-not [IO.Directory]::EnumerateFileSystemEntries($temporary).GetEnumerator().MoveNext()) { [IO.Directory]::Delete($temporary, $false) }
}
