# 临时 -NoProfile 会话中的 pwsh 路径补全回归。
# 只解析拼回后的命令，不执行文件名里的文本，也不改 profile。
param(
    [Parameter(Mandatory = $true)][string] $Encx,
    [Parameter(Mandatory = $true)][string] $Dir
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

function Get-ProfileStamp {
    $path = [string]$PROFILE
    if ([string]::IsNullOrEmpty($path) -or -not (Test-Path -LiteralPath $path)) {
        return "absent|$path"
    }
    $item = Get-Item -LiteralPath $path
    return "present|$path|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)"
}

function New-Probe {
    param([Parameter(Mandatory = $true)][string[]] $Parts)
    $full = $Dir
    foreach ($part in $Parts) {
        $full = [System.IO.Path]::Combine($full, $part)
    }
    $parent = [System.IO.Path]::GetDirectoryName($full)
    if (-not [string]::IsNullOrEmpty($parent)) {
        [void][System.IO.Directory]::CreateDirectory($parent)
    }
    [System.IO.File]::WriteAllBytes($full, [byte[]](0x61))
}

$failures = [System.Collections.Generic.List[string]]::new()
$pass = 0

function Add-Failure {
    param([Parameter(Mandatory = $true)][string] $Message)
    $script:failures.Add($Message) | Out-Null
}

function Assert-OneLiteral {
    param(
        [Parameter(Mandatory = $true)][string] $Line,
        [Parameter(Mandatory = $true)][string] $Expected
    )
    $result = TabExpansion2 -inputScript $Line -cursorColumn $Line.Length
    if ($null -eq $result -or $result.ReplacementIndex -lt 0) {
        Add-Failure "FAIL no-replacement line=[$Line]"
        return
    }
    $hit = $null
    foreach ($match in @($result.CompletionMatches)) {
        if ($null -eq $match) { continue }
        if ([string]$match.ListItemText -eq $Expected) {
            $hit = $match
            break
        }
    }
    if ($null -eq $hit) {
        $shown = (@($result.CompletionMatches) | ForEach-Object { [string]$_.ListItemText }) -join ' || '
        Add-Failure "FAIL missing display [$Expected] line=[$Line] have=[$shown]"
        return
    }
    $insert = [string]$hit.CompletionText
    $display = [string]$hit.ListItemText
    $tip = [string]$hit.ToolTip
    if ($display -ne $Expected -or $tip -ne $Expected) {
        Add-Failure "FAIL display line=[$Line] list=[$display] tip=[$tip] expected=[$Expected]"
        return
    }
    if ($insert -eq $display) {
        Add-Failure "FAIL insert not separated line=[$Line] text=[$insert]"
        return
    }
    if (-not $insert.StartsWith("'") -or -not $insert.EndsWith("'")) {
        Add-Failure "FAIL insert not single-quoted line=[$Line] text=[$insert]"
        return
    }
    $spliced = $Line.Remove($result.ReplacementIndex, $result.ReplacementLength).Insert($result.ReplacementIndex, $insert)
    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($spliced, [ref]$tokens, [ref]$parseErrors)
    $blocks = @($ast.BeginBlock, $ast.ProcessBlock, $ast.EndBlock)
    $stmtCount = 0
    foreach ($block in $blocks) {
        if ($null -ne $block) { $stmtCount += @($block.Statements).Count }
    }
    if ($parseErrors.Count -ne 0 -or $stmtCount -ne 1) {
        Add-Failure "FAIL ast stmts=$stmtCount errors=$($parseErrors.Count) line=[$Line] spliced=[$spliced]"
        return
    }
    $stmt = $ast.EndBlock.Statements[0]
    $pipe = $stmt -as [System.Management.Automation.Language.PipelineAst]
    if ($null -eq $pipe -or @($pipe.PipelineElements).Count -ne 1) {
        $kind = if ($null -eq $stmt) { 'null' } else { $stmt.GetType().Name }
        $pipes = if ($null -eq $pipe) { 0 } else { @($pipe.PipelineElements).Count }
        Add-Failure "FAIL not-one-command type=$kind pipes=$pipes spliced=[$spliced]"
        return
    }
    $cmd = $pipe.PipelineElements[0] -as [System.Management.Automation.Language.CommandAst]
    if ($null -eq $cmd) {
        Add-Failure "FAIL not-command spliced=[$spliced]"
        return
    }
    $elems = @($cmd.CommandElements)
    if ($elems.Count -ne 3) {
        Add-Failure "FAIL elements=$($elems.Count) spliced=[$spliced]"
        return
    }
    $commandName = $elems[0] -as [System.Management.Automation.Language.StringConstantExpressionAst]
    $subcommand = $elems[1] -as [System.Management.Automation.Language.StringConstantExpressionAst]
    $arg = $elems[2] -as [System.Management.Automation.Language.StringConstantExpressionAst]
    if ($null -eq $commandName -or $commandName.Value -ne 'encx' -or $null -eq $subcommand -or $null -eq $arg) {
        Add-Failure "FAIL shape spliced=[$spliced]"
        return
    }
    $subName = $subcommand.Value
    if ($subName -ne 'inspect' -and $subName -ne 'find') {
        Add-Failure "FAIL subcommand=$subName spliced=[$spliced]"
        return
    }
    if ($arg.StringConstantType -ne [System.Management.Automation.Language.StringConstantType]::SingleQuoted) {
        Add-Failure "FAIL kind=$($arg.StringConstantType) value=[$($arg.Value)] spliced=[$spliced]"
        return
    }
    if ($arg.Value -ne $Expected) {
        Add-Failure "FAIL value=[$($arg.Value)] expected=[$Expected] spliced=[$spliced]"
        return
    }
    $script:pass++
}

$profileBefore = Get-ProfileStamp
try {
    Set-Location -LiteralPath $Dir
    $utf8 = [System.Text.UTF8Encoding]::new($false)
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $Encx
    $psi.WorkingDirectory = $Dir
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $utf8
    $psi.StandardErrorEncoding = $utf8
    [void]$psi.ArgumentList.Add('completion')
    [void]$psi.ArgumentList.Add('pwsh')
    $proc = [System.Diagnostics.Process]::Start($psi)
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $proc.WaitForExit()
    $raw = $outTask.Result
    $err = $errTask.Result
    if ($proc.ExitCode -ne 0 -or [string]::IsNullOrEmpty($raw)) {
        Add-Failure "FAIL completion-script exit=$($proc.ExitCode) stderr=[$err]"
    }
    elseif ($raw.Contains("`r") -or $raw.Contains([char]0xFEFF)) {
        Add-Failure 'FAIL completion pwsh is not LF without BOM'
    }
    elseif (-not $raw.Contains('Quote-EncxLiteral') -or -not $raw.Contains('PathPrefix-Encx') -or $raw.Contains("[\s']")) {
        Add-Failure 'FAIL completion pwsh quoting contract missing'
    }
    else {
        $compPath = [System.IO.Path]::Combine($Dir, '_completion.ps1')
        [System.IO.File]::WriteAllText($compPath, $raw, $utf8)
        . $compPath

        $semi = 'probe;Get-Date'
        $space = 'space name.txt'
        $uni = -join @('uni-', [char]0x6587, [char]0x4EF6, '.txt')
        $quoted = "it's.txt"
        $dollar = 'cost$5.txt'
        $tick = 'tick`here.txt'
        $amp = 'amp&and.txt'
        $paren = 'fn(1).txt'
        $bracket = 'arr[0].txt'
        $plain = 'plain.txt'

        New-Probe @($semi)
        New-Probe @($space)
        New-Probe @($uni)
        New-Probe @($quoted)
        New-Probe @($dollar)
        New-Probe @($tick)
        New-Probe @($amp)
        New-Probe @($paren)
        New-Probe @($bracket)
        New-Probe @($plain)
        New-Probe @('subdir', $semi)
        New-Probe @('sub dir', $semi)

        Assert-OneLiteral 'encx inspect pro' $semi
        Assert-OneLiteral 'encx inspect ''pro' $semi
        Assert-OneLiteral 'encx inspect "pro' $semi
        Assert-OneLiteral 'encx find pro' $semi
        Assert-OneLiteral 'encx inspect spa' $space
        Assert-OneLiteral 'encx inspect uni' $uni
        Assert-OneLiteral 'encx inspect it' $quoted
        Assert-OneLiteral 'encx inspect ''it' $quoted
        Assert-OneLiteral 'encx inspect cost' $dollar
        Assert-OneLiteral 'encx inspect tick' $tick
        Assert-OneLiteral 'encx inspect amp' $amp
        Assert-OneLiteral 'encx inspect fn' $paren
        Assert-OneLiteral 'encx inspect arr' $bracket
        Assert-OneLiteral 'encx inspect plain' $plain
        Assert-OneLiteral 'encx inspect subdir/pro' "subdir/$semi"
        Assert-OneLiteral 'encx inspect subdir\pro' "subdir\$semi"
        Assert-OneLiteral 'encx inspect ''subdir/pro' "subdir/$semi"
        Assert-OneLiteral 'encx inspect ''subdir\pro' "subdir\$semi"
        Assert-OneLiteral 'encx inspect "subdir/pro' "subdir/$semi"
        Assert-OneLiteral 'encx inspect ''sub dir/pro' "sub dir/$semi"

        if ($pass -ne 20) {
            Add-Failure "FAIL pass-count=$pass expected=20"
        }
    }
}
catch {
    Add-Failure ("FAIL exception " + $_.Exception.Message)
}

$profileAfter = Get-ProfileStamp
if ($profileAfter -ne $profileBefore) {
    Add-Failure "FAIL profile changed before=[$profileBefore] after=[$profileAfter]"
}

if ($failures.Count -gt 0) {
    foreach ($item in $failures) { Write-Output $item }
    exit 1
}
Write-Output "OK $pass"
exit 0
