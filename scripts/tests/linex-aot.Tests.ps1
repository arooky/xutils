param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$RunDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$exe = [IO.Path]::GetFullPath($Executable)
$run = [IO.Path]::GetFullPath($RunDirectory)
if (-not [IO.File]::Exists($exe)) { throw '必须指定实际构建的 linex 可执行文件' }
if (Test-Path -LiteralPath $run) { throw '运行目录必须不存在，避免覆盖原始证据' }
$sha = & git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw '无法读取提交' }
[void][IO.Directory]::CreateDirectory($run)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$records = [Collections.Generic.List[object]]::new()
$fixture = Join-Path $run 'fixtures'
[void][IO.Directory]::CreateDirectory($fixture)
function Require([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Put([string]$Name, [byte[]]$Bytes) {
    $path = Join-Path $fixture $Name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllBytes($path, $Bytes)
    return $path
}
function Invoke-Case {
    param([string]$Name, [string[]]$Argv, [int]$Exit = 0, [scriptblock]$Check,
          [byte[]]$InputBytes = @(), [switch]$KeepStdinOpen, [switch]$RawOutput,
          [string]$Cwd = $repo, [string]$Program = $exe, [int]$Seconds = 20)
    $prefix = Join-Path $run $Name
    $start = [Diagnostics.ProcessStartInfo]::new($Program)
    $start.WorkingDirectory = $Cwd
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['NO_COLOR'] = '1'
    foreach ($arg in $Argv) { [void]$start.ArgumentList.Add($arg) }
    $begin = [DateTimeOffset]::Now
    $process = [Diagnostics.Process]::Start($start)
    $out = [IO.MemoryStream]::new(); $err = [IO.MemoryStream]::new()
    $row = [ordered]@{ name=$Name; sha=[string]$sha; platform=($IsWindows ? 'win-x64' : 'linux-x64'); user=[Environment]::UserName; shell="pwsh $($PSVersionTable.PSVersion)"; cwd=$Cwd; executable=$Program; argv=$Argv; executableSha256=(Get-FileHash -LiteralPath $Program -Algorithm SHA256).Hash; expectedExit=$Exit; inputBase64=[Convert]::ToBase64String($InputBytes); keepStdinOpen=[bool]$KeepStdinOpen; started=$begin.ToString('o'); passed=$false }
    try {
        $outTask = $process.StandardOutput.BaseStream.CopyToAsync($out)
        $errTask = $process.StandardError.BaseStream.CopyToAsync($err)
        if ($InputBytes.Length) { $process.StandardInput.BaseStream.Write($InputBytes) }
        if (-not $KeepStdinOpen) { $process.StandardInput.Close() }
        $timedOut = -not $process.WaitForExit($Seconds * 1000)
        if ($timedOut) { $process.Kill($true); $process.WaitForExit() }
        $actual = $process.ExitCode
        [Threading.Tasks.Task]::WaitAll(@($outTask,$errTask))
        $output = $out.ToArray(); $errorBytes = $err.ToArray()
        [IO.File]::WriteAllBytes("$prefix.stdout", $output)
        [IO.File]::WriteAllBytes("$prefix.stderr", $errorBytes)
        $row.exitCode=$actual; $row.timedOut=$timedOut
        $row.elapsedMs=([DateTimeOffset]::Now-$begin).TotalMilliseconds
        $row.stdoutSha256=(Get-FileHash "$prefix.stdout" -Algorithm SHA256).Hash
        $row.stderrSha256=(Get-FileHash "$prefix.stderr" -Algorithm SHA256).Hash
        Require (-not $timedOut) "$Name 超时"
        Require ($actual -eq $Exit) "$Name 退出码 $actual，预期 $Exit"
        Require (-not ($output.Length -ge 3 -and $output[0] -eq 239 -and $output[1] -eq 187 -and $output[2] -eq 191)) "$Name stdout 有 BOM"
        $row.outputMode = $RawOutput ? 'raw-preparation-log' : 'strict-utf8'
        $r = @{ Out=($RawOutput ? '' : $utf8.GetString($output).ReplaceLineEndings("`n")); Err=($RawOutput ? '' : $utf8.GetString($errorBytes).ReplaceLineEndings("`n")); Bytes=$output }
        if ($Check) { & $Check $r }
        $row.passed=$true
        return $r
    }
    catch { $row.failure=$_.Exception.Message; throw }
    finally {
        $process.Dispose(); $out.Dispose(); $err.Dispose()
        $records.Add($row)
        $row | ConvertTo-Json -Depth 12 | Set-Content "$prefix.json" -Encoding utf8
        @{ sha=[string]$sha; binary=$exe; binarySha256=$hash; completed=$false; cases=$records.ToArray() } | ConvertTo-Json -Depth 16 | Set-Content (Join-Path $run 'summary.json') -Encoding utf8
    }
}
function Json-Result($r) {
    Require ($r.Err -eq '') 'JSON 轨 stderr 非空'
    $json = $r.Out | ConvertFrom-Json -AsHashtable
    Require ($json.tool -eq 'linex' -and $json.version -eq '0.7.1' -and $json.command -eq 'linex') 'envelope 身份错误'
    return $json
}
function Count-Is($r, [long]$Files, [long]$Lines, [long]$Empty, [long]$Nonempty, [long]$Longest) {
    $j = Json-Result $r
    Require ($j.ok -and $null -eq $j.error) '成功 envelope 错误'
    $v = $j.result
    Require ($v.files -eq $Files -and $v.lines -eq $Lines -and $v.empty -eq $Empty -and $v.nonempty -eq $Nonempty -and $v.longest -eq $Longest) '行计数不符'
    Require ($v.lines -eq $v.empty + $v.nonempty) '行计数不变量错误'
}
function Error-Is($r, [string]$Code) {
    $j = Json-Result $r
    Require (-not $j.ok -and $null -eq $j.result -and $j.error.code -eq $Code) "错误分类不是 $Code"
}
$empty = Put 'a-empty.txt' @()
$blank = Put 'b-blank.txt' ([byte[]]@(10))
$bom = Put 'bom.txt' ([byte[]]@(239,187,191))
$mixedBytes = [byte[]](@(239,187,191) + $utf8.GetBytes("A`r`n`rB`n  `n你$([char]::ConvertFromUtf32(0x1F600))e$([char]0x0301)`n"))
$mixed = Put ('中文-' + [char]::ConvertFromUtf32(0x1F680) + '.txt') $mixedBytes
$boundary = Put 'boundary.txt' ($utf8.GetBytes(((@(40,41,80,81,120,121) | ForEach-Object { 'x' * $_ }) -join "`n") + "`n"))
$bad = Put 'invalid.txt' ([byte[]]@(255))
$nul = Put 'nul.txt' ([byte[]]@(65,0,10))
$validTree = Join-Path $fixture 'tree'
$a = Put 'tree/a.TXT' ($utf8.GetBytes("a`n"))
$b = Put 'tree/deep/b.md' ($utf8.GetBytes("b`n"))
$c = Put 'tree/c.cs' ($utf8.GetBytes("c`n"))
$partialTree = Join-Path $fixture 'partial'
$good = Put 'partial/good.txt' ($utf8.GetBytes("ok`n"))
$partialBad = Put 'partial/bad.txt' ([byte[]]@(255))
$partialNul = Put 'partial/nul.txt' ([byte[]]@(0))
$null = Invoke-Case version @('--version') -Check { param($r) Require ($r.Out -eq "linex 0.7.1`n" -and $r.Err -eq '') '版本输出错误' }
$help = Invoke-Case help @('--help') -Check { param($r) Require ($r.Out.Contains('示例') -and $r.Out.Contains('--text-metrics') -and $r.Err -eq '') '帮助缺失' }
$null = Invoke-Case empty @('--json',$empty) -Check { param($r) Count-Is $r 1 0 0 0 0; Require ((Json-Result $r).result.longest_path -eq $empty) '空文件最长路径错误' }
$null = Invoke-Case tie @('--json',$blank,$empty) -Check { param($r) Count-Is $r 2 1 1 0 0; Require ((Json-Result $r).result.longest_path -eq $empty) '零长度 Ordinal 并列错误' }
$null = Invoke-Case bom @('--json','--text-metrics',$bom) -Check { param($r) Count-Is $r 1 0 0 0 0; $m=(Json-Result $r).result.metrics; Require ($m.bytes -eq 3 -and $m.scalars -eq 0 -and $m.words -eq 0) '仅 BOM 量度错误' }
$null = Invoke-Case mixed @('--json','--text-metrics',$mixed) -Check { param($r) Count-Is $r 1 5 2 3 4; $m=(Json-Result $r).result.metrics; Require ($m.bytes -eq 23 -and $m.scalars -eq 14 -and $m.words -eq 3) '混合换行/Unicode/BOM 量度错误'; Require ((Json-Result $r).result.items[0].path -eq $mixed) 'Unicode 路径损坏' }
$null = Invoke-Case quiet @('-q','-v','--text-metrics',$mixed) -Check { param($r) Require ($r.Out -eq "5 2 3 4 23 14 3`n" -and $r.Err -eq '') 'quiet 优先或七列错误' }
$null = Invoke-Case human @('-v','--no-color','--text-metrics',$mixed) -Check { param($r) Require ($r.Out.Contains($mixed) -and $r.Out -match 'bytes\s+23' -and $r.Out -match 'scalars\s+14' -and $r.Out -match 'words\s+3' -and -not $r.Out.Contains([char]27)) '人类轨量度/路径/无色错误' }
$null = Invoke-Case plain-shape @('--json',$mixed) -Check { param($r) Count-Is $r 1 5 2 3 4; $v=(Json-Result $r).result; Require (-not $v.ContainsKey('metrics') -and -not $v.items[0].ContainsKey('metrics') -and -not $v.ContainsKey('histogram') -and -not $v.ContainsKey('hits')) '未启用字段泄漏' }
$null = Invoke-Case stdin @('--json','--text-metrics','-','-') -InputBytes $mixedBytes -Check { param($r) Count-Is $r 1 5 2 3 4; $v=(Json-Result $r).result; Require ($v.items[0].path -eq '-' -and $v.metrics.bytes -eq 23 -and $v.metrics.scalars -eq 14 -and $v.metrics.words -eq 3) '原始 stdin 或去重错误' }
$null = Invoke-Case invalid-file @('--json',$bad) -Exit 3 -Check { param($r) Error-Is $r 'invalid_encoding' }
$null = Invoke-Case invalid-stdin @('--json','-') -InputBytes ([byte[]]@(255)) -Exit 3 -Check { param($r) Error-Is $r 'invalid_encoding' }
$null = Invoke-Case explicit-nul @('--json',$nul) -Check { param($r) Count-Is $r 1 1 0 1 2 }
$null = Invoke-Case default-directory @('--json') -Cwd $validTree -Check { param($r) Count-Is $r 3 3 0 3 1 }
$null = Invoke-Case overlap @('--json',$validTree,$a,$validTree) -Check { param($r) Count-Is $r 3 3 0 3 1; $paths=(Json-Result $r).result.items.path; $sorted=@($paths); [Array]::Sort($sorted,[StringComparer]::Ordinal); Require (($paths -join '|') -eq ($sorted -join '|')) '路径未按 Ordinal 排序' }
$null = Invoke-Case extensions @('--json','-e','txt','--extensions','.MD,TXT',$validTree,$c) -Check { param($r) Count-Is $r 3 3 0 3 1 }
$null = Invoke-Case extensions-stdin @('--json','-e','md','-') -InputBytes ([byte[]]@(65,10)) -Check { param($r) Count-Is $r 1 1 0 1 1 }
$null = Invoke-Case no-files @('--json','--extensions','none',$validTree) -Check { param($r) Count-Is $r 0 0 0 0 0; Require ($null -eq (Json-Result $r).result.longest_path) '空集合最长路径必须为 null' }
$null = Invoke-Case partial @('--json','--text-metrics',$partialTree) -Exit 1 -Check { param($r) $j=Json-Result $r; Require (-not $j.ok -and $j.error.code -eq 'partial_failure' -and $j.result.files -eq 1 -and $j.result.lines -eq 1 -and $j.result.metrics.bytes -eq 3 -and $j.result.errors.Count -eq 2) '部分失败丢失成功结果或错误' }
$null = Invoke-Case histogram @('--json','--histogram',$boundary) -Check { param($r) Count-Is $r 1 6 0 6 121; $h=(Json-Result $r).result.histogram; Require ($h.'0-40' -eq 1 -and $h.'41-80' -eq 2 -and $h.'81-120' -eq 2 -and $h.'121+' -eq 1) '四桶边界错误' }
$null = Invoke-Case histogram-quiet @('--histogram','-q',$boundary) -Check { param($r) Require ($r.Out -eq "1 2 2 1`n") '四桶安静输出错误' }
$null = Invoke-Case longer @('--json','--longer-than','80',$boundary) -Check { param($r) $v=(Json-Result $r).result; Require ($v.hits.Count -eq 3 -and ($v.hits.line -join ',') -eq '4,5,6' -and (@($v.hits | ForEach-Object { $_['length'] }) -join ',') -eq '81,120,121') '严格阈值/行号错误' }
$null = Invoke-Case longer-none @('--longer-than','200',$boundary) -Check { param($r) Require ($r.Out -eq '' -and $r.Err -eq '') '零命中必须成功且无输出' }
$null = Invoke-Case longer-quiet @('-q','--longer-than','120',$boundary) -Check { param($r) Require ($r.Out -eq "${boundary}:6`n") '超长行 quiet 错误' }
$null = Invoke-Case missing @('--json',(Join-Path $fixture 'missing')) -Exit 4 -Check { param($r) Error-Is $r 'not_found' }
$null = Invoke-Case empty-path @('--json','') -Exit 3 -Check { param($r) Error-Is $r 'invalid_path' }
$null = Invoke-Case negative @('--json','--longer-than=-1',$mixed) -Exit 3 -Check { param($r) Error-Is $r 'invalid_longer_than' }
$null = Invoke-Case invalid-extension @('--json','-e','.',$mixed) -Exit 3 -Check { param($r) Error-Is $r 'invalid_extensions' }
foreach ($flag in @('--unknown','--longer-than','--no-histogram','--dry-run')) {
    $null = Invoke-Case ('parse-' + $flag.TrimStart('-')) @($flag) -Exit 2 -KeepStdinOpen -Check { param($r) Require ($r.Out -eq '' -and $r.Err -ne '') '解析错误必须 stderr' }
}
foreach ($pair in @(@('--text-metrics','--histogram'),@('--text-metrics','--longer-than','0'),@('--histogram','--longer-than','0'))) {
    $null = Invoke-Case ('exclusive-' + $records.Count) (@('--json') + $pair + @('-')) -Exit 2 -KeepStdinOpen -Check { param($r) Error-Is $r 'usage' }
}
$samples = Join-Path $run 'samples'
$pwsh = (Get-Command pwsh -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$null = Invoke-Case generate @('-NoProfile','-File',(Join-Path $repo 'samples/generate.ps1'),'-OutputRoot',$samples) -Program $pwsh -Seconds 60 -RawOutput
$main = Join-Path $samples 'tree/src/main.cpp'
foreach ($example in @('linex notes.txt','linex --json a.txt b.txt','linex --extensions cs,md src/','linex --longer-than 80 notes.txt','linex --histogram notes.txt','linex --text-metrics -','linex --files0-from paths.bin --json','linex --completion bash > linex-completion.bash','linex --man > linex.1')) { Require ($help.Out.Contains($example)) "当前帮助示例未找到：$example" }
# 当前九条帮助示例同时由 task_acceptance.py 逐条执行。下面保留早期的八条专项检查。
$null = Put 'paths.bin' ($utf8.GetBytes("tree/a.TXT`0tree/deep/b.md`0./tree/a.TXT`0"))
$null = Invoke-Case example-list @('--files0-from','paths.bin','--json') -Cwd $fixture -Check {
    param($r)
    Count-Is $r 2 2 0 2 1
}
$block = Put 'blocks.txt' ($utf8.GetBytes(('a' * 65535) + "`r`n" + ('b' * 65533) + [char]::ConvertFromUtf32(0x1F642) + "`r中"))
$null = Invoke-Case stream-blocks @('--json','--text-metrics',$block) -Check {
    param($r)
    Count-Is $r 1 3 0 3 65535
    $m = (Json-Result $r).result.metrics
    Require ($m.bytes -eq 131078 -and $m.scalars -eq 131073 -and $m.words -eq 3) '跨块统计结果错误'
}
$null = Invoke-Case example-1 @($main) -Check { param($r) Require ($r.Out -match 'lines\s+1' -and $r.Out -match 'longest\s+24') '示例1错误' }
$null = Invoke-Case example-2 @('--extensions','md','--json',(Join-Path $samples 'tree')) -Check { param($r) Require ((Json-Result $r).result.files -eq 3) '示例2错误' }
$null = Invoke-Case example-3 @('--longer-than','10',$main) -Check { param($r) Require ($r.Out -eq "${main}:1 24`n") '示例3错误' }
$null = Invoke-Case example-4 @('--histogram',$main) -Check { param($r) Require ($r.Out -match '0-40\s+1' -and $r.Out -match '121\+\s+0') '示例4错误' }
$null = Invoke-Case example-5 @('--text-metrics',$main) -Check { param($r) Require ($r.Out -match 'bytes\s+25' -and $r.Out -match 'scalars\s+25' -and $r.Out -match 'words\s+6') '示例5错误' }
$null = Invoke-Case example-6 @('-q','--text-metrics',$main) -Check { param($r) Require ($r.Out -eq "1 0 1 24 25 25 6`n") '示例6错误' }
foreach ($shell in @('bash','zsh','pwsh')) {
    $artifact = Invoke-Case ('completion-' + $shell) @('completion',$shell) -KeepStdinOpen -Check { param($r) Require ($r.Err -eq '' -and -not $r.Out.Contains("`r") -and $r.Out.EndsWith("`n")) '工件不是无 BOM LF 文本' }
    $again = Invoke-Case ('completion-repeat-' + $shell) @('-q','-v','--no-color','completion',$shell) -Check { param($r) Require ($r.Err -eq '') '工件 stderr 非空' }
    Require ([Convert]::ToBase64String($artifact.Bytes) -eq [Convert]::ToBase64String($again.Bytes)) '工件非确定性'
    Copy-Item (Join-Path $run ('completion-' + $shell + '.stdout')) (Join-Path $fixture ('completion-' + $shell + '.ps1'))
}
$man = Invoke-Case example-8 @('man') -KeepStdinOpen -Check { param($r) Require ($r.Err -eq '' -and $r.Out.StartsWith('.TH') -and -not $r.Out.Contains("`r")) 'man 工件错误' }
$again = Invoke-Case man-repeat @('-q','man')
Require ([Convert]::ToBase64String($man.Bytes) -eq [Convert]::ToBase64String($again.Bytes)) 'man 非确定性'
$null = Invoke-Case example-7 @('completion','bash') -Check { param($r) Require ($r.Out.Contains('_linex_complete')) '示例7错误' }
foreach ($command in @(@('man'),@('completion','pwsh'))) {
    foreach ($flag in @('--json','--text-metrics','--histogram','--extensions=txt','--longer-than=0','--files0-from=-')) {
        $null = Invoke-Case ('artifact-reject-' + $records.Count) (@($flag) + $command) -Exit 2 -KeepStdinOpen -Check { param($r) Require ($r.Out -eq '' -and $r.Err.Contains('不接受')) '工件拒绝轨错误' }
    }
    $null = Invoke-Case ('artifact-version-' + $records.Count) ($command + @('--version')) -KeepStdinOpen -Check { param($r) Require ($r.Out -eq "linex 0.7.1`n") '工件版本短路错误' }
    $null = Invoke-Case ('artifact-help-' + $records.Count) ($command + @('--help')) -KeepStdinOpen -Check { param($r) Require ($r.Out.Contains('示例') -and $r.Err -eq '') '工件帮助短路错误' }
}
$literal = Put 'man' ($utf8.GetBytes("a`n"))
$null = Put 'completion' ($utf8.GetBytes("b`n"))
$null = Invoke-Case literal-command @('--json','--','man','completion') -Cwd $fixture -Check { param($r) Count-Is $r 2 2 0 2 1 }
$consumerSource = [IO.File]::ReadAllText((Join-Path $repo 'xutils-dotnet/tests/Linex.Tests/CompletionShellTests.cs'))
foreach ($name in @('plain.txt','a b.txt',"quo'te.txt",('smart' + [char]0x2018 + 'left' + [char]0x2019 + 'right.txt'),'dol$lar.txt','tick`x.txt','semi;.txt','par(en).txt',('中文-' + [char]::ConvertFromUtf32(0x1F680) + '.txt'))) { $null = Put $name ($utf8.GetBytes("x`n")) }
foreach ($shell in @('pwsh','bash','zsh')) {
    # 只排除用户执行别名目录；Program Files/WindowsApps 中也可以是真实安装的 shell。
    $aliasRoot = $IsWindows ? (Join-Path $env:LOCALAPPDATA 'Microsoft/WindowsApps') : $null
    $tool = Get-Command $shell -All -CommandType Application -ErrorAction SilentlyContinue | Where-Object { -not $aliasRoot -or -not $_.Source.StartsWith($aliasRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
    if (-not $tool) { $records.Add(@{name="consume-$shell"; status='skipped'; reason='未找到本机 shell'}); continue }
    $driverName = (Get-Culture).TextInfo.ToTitleCase($shell) + 'Driver'
    $match = [regex]::Match($consumerSource, 'private const string ' + $driverName + ' = """\r?\n([\s\S]*?)\r?\n        """;')
    Require $match.Success "未找到已测试的 $shell 消费驱动"
    $driver = ($match.Groups[1].Value -split '\r?\n' | ForEach-Object { $_ -replace '^        ','' }) -join "`n"
    $driverPath = Put ("consume-$shell." + ($shell -eq 'pwsh' ? 'ps1' : 'sh')) ($utf8.GetBytes($driver + "`n"))
    [string[]]$prefix = switch ($shell) { pwsh { @('-NoProfile','-NonInteractive','-File') }; bash { @('--noprofile','--norc') }; zsh { @('-f') } }
    $r = Invoke-Case ("consume-$shell") ($prefix + @($driverPath,"completion-$shell.ps1")) -Program $tool.Source -Cwd $fixture -Seconds 60
    $rootLines = [regex]::Match($r.Out,'CASE root\n([\s\S]*?)END').Groups[1].Value -split "`n"
    $values = @($rootLines | Where-Object { $_.StartsWith('ITEM ') } | ForEach-Object { $parts=$_.Split(' '); if ($parts.Count -gt 2 -and $parts[2]) { $utf8.GetString([Convert]::FromBase64String($parts[2])).TrimStart('.','/','\') } })
    foreach ($expected in @('a b.txt',"quo'te.txt",('smart' + [char]0x2018 + 'left' + [char]0x2019 + 'right.txt'),'dol$lar.txt','tick`x.txt','semi;.txt','par(en).txt')) { Require ($values -contains $expected) "$shell 字面路径消费失败：$expected" }
    foreach ($blocked in @('longer','ext','extensions','shelldone','man')) {
        if ($shell -eq 'pwsh') {
            # 相同真实注册callback必须零候选；CompleteInput的宿主文件回退不冒称为工具建议。
            $section=[regex]::Match($r.Out,'CASE callback-'+$blocked+'\n([\s\S]*?)END').Groups[1].Value
            Require ($r.Out.Contains('CASE callback-'+$blocked+"`n") -and $section -notmatch 'ITEM ') "$shell callback值位不应产生候选"
        } else {
            $section=[regex]::Match($r.Out,'CASE '+$blocked+'\n([\s\S]*?)END').Groups[1].Value
            Require (-not $section.Contains([Convert]::ToBase64String($utf8.GetBytes('plain.txt')))) "$shell 值位错误补路径"
        }
    }
}
if (-not $IsWindows) {
    $id = & id -u
    if ($LASTEXITCODE -ne 0 -or [int]$id -eq 0) { throw 'Linux 必须普通用户实跑' }
    $special = Join-Path $fixture 'special'
    [void][IO.Directory]::CreateDirectory($special)
    $fifo = Join-Path $special 'fifo'
    $null = Invoke-Case mkfifo @($fifo) -Program (Get-Command mkfifo -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $link = Join-Path $special 'link'
    $null = Invoke-Case symlink @('-s',$validTree,$link) -Program (Get-Command ln -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $null = Put 'a.TXT' ($utf8.GetBytes("1`n2`n3`n"))
    $null = Invoke-Case symlink-parent @('-s',(Join-Path $validTree 'deep'),(Join-Path $fixture 'alias')) -Program (Get-Command ln -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $null = Invoke-Case actual-parent @('--json','alias/../a.TXT','a.TXT','tree/a.TXT') -Cwd $fixture -Check {
        param($r)
        Count-Is $r 2 4 0 4 1
        Require ((Json-Result $r).result.items.path -contains 'alias/../a.TXT') '链接后上级目录的显示路径错误'
    }
    $socket = Join-Path $special 'socket'
    $null = Invoke-Case socket-create @('-c','import socket,sys; s=socket.socket(socket.AF_UNIX); s.bind(sys.argv[1]); s.close()',$socket) -Program (Get-Command python3 -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    foreach ($path in @($fifo,$socket,'/dev/null',$link,($link + '/'))) { $null = Invoke-Case ('nonregular-' + $records.Count) @('--json',$path) -Exit 3 -KeepStdinOpen -Check { param($r) Error-Is $r 'not_a_file' } }
    $null = Invoke-Case directory-special @('--json',$special) -Check { param($r) Count-Is $r 0 0 0 0 0; Require ((Json-Result $r).result.errors.Count -eq 0) '目录非普通项没有静默跳过' }
    $denied = Put 'denied.txt' ($utf8.GetBytes("a`n"))
    $null = Invoke-Case chmod-deny @('000',$denied) -Program (Get-Command chmod -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    try { $null = Invoke-Case permission @('--json',$denied) -Exit 5 -Check { param($r) Error-Is $r 'permission_denied' } }
    finally { $null = Invoke-Case chmod-restore @('600',$denied) -Program (Get-Command chmod -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source }
    $groff = (Get-Command groff -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $null = Invoke-Case roff @('-Tutf8','-man',(Join-Path $run 'example-8.stdout')) -Program $groff -Check { param($r) Require ($r.Out.Contains('linex') -and $r.Out.Contains('0.7.1')) 'roff 实际消费错误' }
}
$skips = @($records | Where-Object { $_.Contains('status') -and $_.status -eq 'skipped' })
@{ sha=[string]$sha; binary=$exe; binarySha256=$hash; completed=$true; passed=@($records | Where-Object { $_.Contains('passed') -and $_.passed }).Count; skipped=$skips; cases=$records.ToArray() } | ConvertTo-Json -Depth 16 | Set-Content (Join-Path $run 'summary.json') -Encoding utf8
Write-Output "linex 指定产物黑盒完成；$($records.Count) 项；条件跳过 $($skips.Count)；SHA=$sha；产物SHA256=$hash"
