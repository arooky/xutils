# 仅临时会话注册补全，用真实 TabExpansion2 消费编码枚举。
param([Parameter(Mandatory)][string]$Encx, [Parameter(Mandatory)][string]$Dir)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $Dir
$scriptFile = Join-Path $Dir 'encx-completion.ps1'
$bytes = & $Encx completion pwsh
if ($LASTEXITCODE -ne 0) { throw '生成补全失败' }
[IO.File]::WriteAllText($scriptFile, ($bytes -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
. $scriptFile
$checked = 0
foreach ($option in @('convert --from', 'convert --to')) {
    foreach ($name in @('cp932', 'ms932', 'windows-1252', 'cp1252')) {
        $line = "encx $option $name"
        $actual = @(TabExpansion2 $line $line.Length).CompletionMatches.CompletionText
        if ($actual -notcontains $name) { throw "缺候选 $line : $actual" }
        $checked++
    }
}
foreach ($option in @('newline --from', 'find --not', 'inspect --expect-encoding')) {
    $line = "encx $option "
    $actual = @(TabExpansion2 $line $line.Length).CompletionMatches.CompletionText
    if ($actual -contains 'cp932' -or $actual -contains 'windows-1252') { throw "白名单扩大 $line" }
    if ($actual -notcontains 'utf-8') { throw "既有编码枚举缺失 $line" }
    $checked++
}
"编码补全通过 $checked"
