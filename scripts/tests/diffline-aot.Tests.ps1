param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$RunDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$exe = [IO.Path]::GetFullPath($Executable)
$run = [IO.Path]::GetFullPath($RunDirectory)
if (-not [IO.File]::Exists($exe) -or (Test-Path -LiteralPath $run)) { throw '必须指定实际产物及不存在的证据目录' }
$sha = & git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw '无法读取提交' }
[void][IO.Directory]::CreateDirectory($run)
$fixture = Join-Path $run 'fixtures'
[void][IO.Directory]::CreateDirectory($fixture)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash
$records = [Collections.Generic.List[object]]::new()
function Require([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Put([string]$Name, [byte[]]$Bytes) {
    $path = Join-Path $fixture $Name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllBytes($path, $Bytes)
    return $path
}
function Invoke-Case {
    param([string]$Name, [string[]]$Argv, [int]$Exit = 0, [scriptblock]$Check,
          [byte[]]$InputBytes = @(), [switch]$KeepStdinOpen,
          [string]$Cwd = $repo, [string]$Program = $exe, [int]$Seconds = 5,
          [switch]$Preparation)
    $prefix = Join-Path $run $Name
    $start = [Diagnostics.ProcessStartInfo]::new($Program)
    $start.WorkingDirectory = $Cwd
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.Environment['NO_COLOR'] = '1'
    foreach ($arg in $Argv) { [void]$start.ArgumentList.Add($arg) }
    $row = [ordered]@{name=$Name;sha=[string]$sha;platform=($IsWindows ? 'win-x64' : 'linux-x64');user=[Environment]::UserName;shell="pwsh $($PSVersionTable.PSVersion)";cwd=$Cwd;executable=$Program;executableSha256=(Get-FileHash $Program -Algorithm SHA256).Hash;argv=$Argv;expectedExit=$Exit;inputBase64=[Convert]::ToBase64String($InputBytes);keepStdinOpen=[bool]$KeepStdinOpen;preparation=[bool]$Preparation;passed=$false}
    $process = $null
    $out = [IO.MemoryStream]::new(); $err = [IO.MemoryStream]::new()
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $process = [Diagnostics.Process]::Start($start)
        $outTask = $process.StandardOutput.BaseStream.CopyToAsync($out)
        $errTask = $process.StandardError.BaseStream.CopyToAsync($err)
        if ($InputBytes.Length) { $process.StandardInput.BaseStream.Write($InputBytes) }
        if (-not $KeepStdinOpen) { $process.StandardInput.Close() }
        $timedOut = -not $process.WaitForExit($Seconds * 1000)
        $watch.Stop()
        if ($timedOut) { $process.Kill($true); $process.WaitForExit() }
        [Threading.Tasks.Task]::WaitAll(@($outTask,$errTask))
        $output = $out.ToArray(); $errorBytes = $err.ToArray()
        [IO.File]::WriteAllBytes("$prefix.stdout", $output)
        [IO.File]::WriteAllBytes("$prefix.stderr", $errorBytes)
        $row.exitCode=$process.ExitCode; $row.timedOut=$timedOut; $row.elapsedMs=$watch.Elapsed.TotalMilliseconds
        $row.stdoutSha256=(Get-FileHash "$prefix.stdout" -Algorithm SHA256).Hash
        $row.stderrSha256=(Get-FileHash "$prefix.stderr" -Algorithm SHA256).Hash
        Require (-not $timedOut) "$Name 超时"
        Require ($process.ExitCode -eq $Exit) "$Name 退出码 $($process.ExitCode)，预期 $Exit"
        if (-not $Preparation) {
            foreach ($bytes in @($output,$errorBytes)) { Require (-not ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191)) "$Name 输出含BOM" }
        }
        $r = @{Out=($Preparation ? '' : $utf8.GetString($output).ReplaceLineEndings("`n"));Err=($Preparation ? '' : $utf8.GetString($errorBytes).ReplaceLineEndings("`n"));Bytes=$output}
        if ($Check) { & $Check $r }
        $row.passed=$true
        return $r
    }
    catch { $row.failure=$_.Exception.Message; throw }
    finally {
        if ($process) { if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }; $process.Dispose() }
        $out.Dispose(); $err.Dispose()
        $records.Add($row)
        $row | ConvertTo-Json -Depth 12 | Set-Content "$prefix.json" -Encoding utf8
        @{sha=[string]$sha;binary=$exe;binarySha256=$hash;completed=$false;cases=$records.ToArray()} | ConvertTo-Json -Depth 16 | Set-Content (Join-Path $run 'summary.json') -Encoding utf8
    }
}
function Keys-Is($Object, [string[]]$Keys) { Require ((@($Object.Keys | Sort-Object) -join ',') -eq (@($Keys | Sort-Object) -join ',')) 'JSON字段集合错误' }
function Json-Result($r) {
    Require ($r.Err -eq '') 'JSON stderr非空'
    Require (-not $r.Out.Contains([char]27)) 'JSON含ANSI'
    $j = $r.Out | ConvertFrom-Json -AsHashtable
    Keys-Is $j @('tool','version','command','ok','result','error')
    Require ($j.tool -eq 'diffline' -and $j.version -eq '0.6.8' -and $j.command -eq 'diffline') 'envelope身份错误'
    if ($null -ne $j.result) {
        Keys-Is $j.result @('left','right','identical','added','deleted','changed','first_line','hunks')
        foreach ($h in $j.result.hunks) { Keys-Is $h @('kind','left_start','left_count','right_start','right_count') }
    }
    if ($null -ne $j.error) { Keys-Is $j.error @('code','message') }
    return $j
}
function Report-Is($r, [string]$Left, [string]$Right, [int]$Added=0, [int]$Deleted=0, [int]$Changed=0, $First=$null) {
    $j = Json-Result $r; $v = $j.result
    $same = $Added + $Deleted + $Changed -eq 0
    Require ($null -ne $v -and $v.left -eq $Left -and $v.right -eq $Right -and $v.identical -eq $same -and $j.ok -eq $same) '原始路径/报告/ok错误'
    Require ($v.added -eq $Added -and $v.deleted -eq $Deleted -and $v.changed -eq $Changed -and $v.first_line -eq $First) '块计数/原始行号错误'
    Require ($v.hunks.Count -eq $Added+$Deleted+$Changed) '块数与列表不一致'
    if ($same) { Require ($null -eq $j.error) '相同error非空' }
    else { Require ($j.error.code -eq 'different' -and $j.error.message -eq 'files differ') '不同缺少different或报告' }
}
function Hunk-Is($Hunk, [string]$Kind, [int]$LeftStart, [int]$LeftCount, [int]$RightStart, [int]$RightCount) {
    Require ($Hunk.kind -eq $Kind -and $Hunk.left_start -eq $LeftStart -and $Hunk.left_count -eq $LeftCount -and $Hunk.right_start -eq $RightStart -and $Hunk.right_count -eq $RightCount) 'hunk坐标/种类错误'
}
function Error-Is($r, [string]$Code, [string]$Needle='') {
    $j = Json-Result $r
    Require (-not $j.ok -and $null -eq $j.result -and $j.error.code -eq $Code -and $j.error.message.Contains($Needle)) "错误分类不是 $Code"
}
$empty = Put 'empty.txt' @()
$one = Put 'one.txt' ($utf8.GetBytes("a`n"))
$many = Put 'many.txt' ($utf8.GetBytes("a`nb`nc`n"))
$bad = Put 'invalid.txt' ([byte[]]@(255))
$missing = Join-Path $fixture 'missing.txt'
$mixedBytes = $utf8.GetBytes("你$([char]::ConvertFromUtf32(0x1F680))`r`n`rB`n末尾")
$mixed = Put ('中文-'+[char]::ConvertFromUtf32(0x1F680)+'.txt') $mixedBytes
$lf = Put 'lf.txt' ($utf8.GetBytes("你$([char]::ConvertFromUtf32(0x1F680))`n`nB`n末尾`n"))
$null = Invoke-Case version @('-V') -KeepStdinOpen -Check { param($r) Require ($r.Out -eq "diffline 0.6.8`n" -and $r.Err -eq '') '版本错误' }
$help = Invoke-Case help @('--help') -KeepStdinOpen -Check { param($r) Require ($r.Out.Contains('示例') -and $r.Out.Contains('--collapse-space') -and $r.Err -eq '') '帮助不完整' }
$null = Invoke-Case unicode-newlines @('--json',$mixed,$lf) -Check { param($r) Report-Is $r $mixed $lf }
$null = Invoke-Case empty-both @('--json',$empty,$empty) -Check { param($r) Report-Is $r $empty $empty }
$null = Invoke-Case empty-add @('--json',$empty,$many) -Exit 1 -Check { param($r) Report-Is $r $empty $many 1 0 0 1; Hunk-Is (Json-Result $r).result.hunks[0] add 1 0 1 3 }
$null = Invoke-Case empty-delete @('--json',$many,$empty) -Exit 1 -Check { param($r) Report-Is $r $many $empty 0 1 0 1; Hunk-Is (Json-Result $r).result.hunks[0] delete 1 3 1 0 }
foreach ($side in @('left','right')) {
    $argv = $side -eq 'left' ? @('--json','-',$lf) : @('--json',$lf,'-')
    $left = $side -eq 'left' ? '-' : $lf; $right = $side -eq 'left' ? $lf : '-'
    $null = Invoke-Case ("stdin-mixed-$side") $argv -InputBytes $mixedBytes -Check { param($r) Report-Is $r $left $right }
    $null = Invoke-Case ("stdin-bom-$side") $argv -InputBytes ([byte[]](@(239,187,191)+$mixedBytes)) -Check { param($r) Report-Is $r $left $right }
    $null = Invoke-Case ("stdin-empty-$side") ($side -eq 'left' ? @('--json','-',$empty) : @('--json',$empty,'-')) -Check { param($r) Report-Is $r ($side -eq 'left' ? '-' : $empty) ($side -eq 'left' ? $empty : '-') }
    foreach ($invalid in @([byte[]]@(255),[byte[]]@(228,184),[byte[]]@(237,160,128),[byte[]]@(239,187,191,228))) {
        $null = Invoke-Case ("stdin-invalid-$side-"+$records.Count) $argv -InputBytes $invalid -Exit 3 -Check { param($r) Error-Is $r invalid_encoding "'-'" }
    }
}
$bom = Put 'bom.txt' ([byte[]](@(239,187,191)+$mixedBytes))
$null = Invoke-Case file-bom @('--json',$bom,$lf) -Check { param($r) Report-Is $r $bom $lf }
$bomOnly = Put 'bom-only.txt' ([byte[]]@(239,187,191))
$null = Invoke-Case bom-only @('--json',$bomOnly,$empty) -Check { param($r) Report-Is $r $bomOnly $empty }
$blank = Put 'blank.txt' ([byte[]]@(13,10))
$null = Invoke-Case blank-not-empty @('--json',$empty,$blank) -Exit 1 -Check { param($r) Report-Is $r $empty $blank 1 0 0 1; Hunk-Is (Json-Result $r).result.hunks[0] add 1 0 1 1 }
$null = Invoke-Case bad-left-priority @('--json',$bad,$missing) -Exit 3 -Check { param($r) Error-Is $r invalid_encoding $bad }
$null = Invoke-Case missing-left-priority @('--json',$missing,$bad) -Exit 4 -Check { param($r) Error-Is $r not_found $missing }
foreach ($item in @(@{path=$bad;exit=3;code='invalid_encoding'},@{path=$missing;exit=4;code='not_found'},@{path=$fixture;exit=3;code='not_a_file'})) {
    foreach ($side in @('left','right')) {
        $null = Invoke-Case ("peer-held-$side-"+$records.Count) ($side -eq 'left' ? @('--json','-',$item.path) : @('--json',$item.path,'-')) -Exit $item.exit -KeepStdinOpen -Check { param($r) Error-Is $r $item.code $item.path }
    }
}
$null = Invoke-Case both-stdin @('--json','-','-') -Exit 2 -KeepStdinOpen -Check { param($r) Error-Is $r usage "at most one input may be '-'" }
$null = Put '-' ($utf8.GetBytes("a`n"))
$null = Invoke-Case literal-dash @('--json','./-',$one) -Cwd $fixture -KeepStdinOpen -Check { param($r) Report-Is $r './-' $one }
$pad = Put 'pad.txt' ($utf8.GetBytes("$([char]0x00A0) Foo`t`tBAR $([char]0x00A0)`n"))
$bare = Put 'bare.txt' ($utf8.GetBytes("foo bar`n"))
foreach ($flags in @(@(),@('--ignore-space'),@('--ignore-case'),@('--collapse-space'))) {
    $null = Invoke-Case ('preprocess-negative-'+$records.Count) (@('--json')+$flags+@($pad,$bare)) -Exit 1 -Check { param($r) Report-Is $r $pad $bare 0 0 1 1 }
}
foreach ($pair in @(@{name='trim';flag='--ignore-space';text="$([char]0x00A0) a $([char]0x00A0)`n";plain="a`n"},@{name='case';flag='--ignore-case';text="FOO`n";plain="foo`n"},@{name='collapse';flag='--collapse-space';text="foo`t`t  bar`n";plain="foo bar`n"})) {
    $leftFile = Put ($pair.name+'-left.txt') ($utf8.GetBytes($pair.text))
    $rightFile = Put ($pair.name+'-right.txt') ($utf8.GetBytes($pair.plain))
    $null = Invoke-Case ($pair.name+'-default') @('--json',$leftFile,$rightFile) -Exit 1 -Check { param($r) Report-Is $r $leftFile $rightFile 0 0 1 1 }
    $null = Invoke-Case ($pair.name+'-enabled') @('--json',$pair.flag,$leftFile,$rightFile) -Check { param($r) Report-Is $r $leftFile $rightFile }
}
$all = @('--ignore-space','--collapse-space','--ignore-case')
$null = Invoke-Case preprocess-all (@('--json')+$all+@($pad,$bare)) -Check { param($r) Report-Is $r $pad $bare }
foreach ($side in @('left','right')) {
    $null = Invoke-Case ("stdin-preprocess-$side") (@('--json')+$all+($side -eq 'left' ? @('-',$bare) : @($bare,'-'))) -InputBytes ([IO.File]::ReadAllBytes($pad)) -Check { param($r) Report-Is $r ($side -eq 'left' ? '-' : $bare) ($side -eq 'left' ? $bare : '-') }
}
$nbsp = Put 'nbsp.txt' ($utf8.GetBytes("foo$([char]0x00A0)$([char]0x00A0)bar`n"))
$null = Invoke-Case collapse-not-unicode @('--json','--collapse-space',$nbsp,$bare) -Exit 1 -Check { param($r) Report-Is $r $nbsp $bare 0 0 1 1 }
$trimLeft = Put 'trim-left.txt' ($utf8.GetBytes(" `n A  `nold`n"))
$trimRight = Put 'trim-right.txt' ($utf8.GetBytes("`na`nnew`n"))
$null = Invoke-Case original-line-number (@('--json')+$all+@($trimLeft,$trimRight)) -Exit 1 -Check { param($r) Report-Is $r $trimLeft $trimRight 0 0 1 3; Hunk-Is (Json-Result $r).result.hunks[0] change 3 1 3 1 }
$old = Put 'old.txt' ($utf8.GetBytes("a`nb`nc`nd`n"))
$new = Put 'new.txt' ($utf8.GetBytes("a`nX`nY`nd`n"))
$null = Invoke-Case consecutive-change @('--json',$old,$new) -Exit 1 -Check { param($r) Report-Is $r $old $new 0 0 1 2; Hunk-Is (Json-Result $r).result.hunks[0] change 2 2 2 2 }
$insert = Put 'insert.txt' ($utf8.GetBytes("X`nY`na`nb`nc`n"))
$null = Invoke-Case consecutive-add @('--json',$many,$insert) -Exit 1 -Check { param($r) Report-Is $r $many $insert 1 0 0 1; Hunk-Is (Json-Result $r).result.hunks[0] add 1 0 1 2 }
$null = Invoke-Case consecutive-delete @('--json',$insert,$many) -Exit 1 -Check { param($r) Report-Is $r $insert $many 0 1 0 1; Hunk-Is (Json-Result $r).result.hunks[0] delete 1 2 1 0 }
$separated = Put 'separated.txt' ($utf8.GetBytes("a`nX`nc`nY`n"))
$null = Invoke-Case separated-changes @('--json',$old,$separated) -Exit 1 -Check { param($r) Report-Is $r $old $separated 0 0 2 2; Hunk-Is (Json-Result $r).result.hunks[1] change 4 1 4 1 }
$null = Invoke-Case quiet-verbose @('-q','-v',$old,$new) -Exit 1 -Check { param($r) Require ($r.Out -eq "0 0 1 2`n" -and $r.Err -eq '') 'quiet优先错误' }
$null = Invoke-Case quiet-same @('-q',$mixed,$lf) -Check { param($r) Require ($r.Out -eq "0 0 0 0`n" -and $r.Err -eq '') 'quiet相同错误' }
$null = Invoke-Case verbose @('-v','--no-color',$old,$new) -Exit 1 -Check { param($r) Require ($r.Out.StartsWith("change left=2 right=2`n") -and $r.Out -match 'changed\s+1' -and $r.Out -match 'first\s+2' -and $r.Err -eq '' -and -not $r.Out.Contains([char]27)) 'verbose/人类轨同源错误' }
$null = Invoke-Case json-quiet @('--json','-q','-v',$old,$new) -Exit 1 -Check { param($r) Report-Is $r $old $new 0 0 1 2 }
$null = Invoke-Case human-stdin @('--no-color','-',$lf) -InputBytes $mixedBytes -Check { param($r) Require ($r.Out -match 'left\s+-\n' -and $r.Out.Contains($lf.Replace('\','\\')) -and $r.Out -match 'identical\s+true' -and $r.Err -eq '') '人类stdin路径错误' }
$null = Invoke-Case human-unicode-error @('--no-color',($mixed+'.missing'),$lf) -Exit 4 -Check { param($r) Require ($r.Out -eq '' -and $r.Err.Contains($mixed.Replace('\','\\')+'.missing')) '错误流/Unicode损坏' }
$null = Invoke-Case empty-path @('--json','',$one) -Exit 3 -KeepStdinOpen -Check { param($r) Error-Is $r invalid_path }
foreach ($argv in @(@('--json','--unknown'),@('--json',$one),@('--json',$one,$one,$one),@('--json','--dry-run'))) {
    $null = Invoke-Case ('parse-'+$records.Count) $argv -Exit 2 -KeepStdinOpen -Check { param($r) Error-Is $r usage }
}
$exampleCwd = Join-Path $run 'examples'
[void][IO.Directory]::CreateDirectory($exampleCwd)
$pwsh = (Get-Command pwsh -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$null = Invoke-Case generate @('-NoProfile','-File',(Join-Path $repo 'samples/generate.ps1'),'-OutputRoot',(Join-Path $exampleCwd 'samples/fixtures')) -Program $pwsh -Seconds 60 -Preparation
$main = 'samples/fixtures/tree/src/main.cpp'; $readme = 'samples/fixtures/tree/docs/README.md'
$mainBytes = [IO.File]::ReadAllBytes((Join-Path $exampleCwd $main))
$examples = @(@($main,$main),@('--json',$main,$readme),@('--ignore-space',$main,$main),@('--ignore-case',$main,$main),@('--collapse-space',$main,$main),@('-',$main),@($readme,'-'))
for ($i=0; $i -lt $examples.Count; $i++) {
    # 原七条业务流程继续完整执行；当前八条短帮助示例由task_acceptance逐条执行。
    $different = $i -in @(1,6)
    $r = Invoke-Case ('example-'+($i+1)) $examples[$i] -Cwd $exampleCwd -Exit ($different ? 1 : 0) -InputBytes ($i -in @(5,6) ? $mainBytes : [byte[]]@())
    if ($i -eq 1) { Report-Is $r $main $readme 0 0 1 1 }
    else { Require ($r.Out -match ('identical\s+'+($different ? 'false' : 'true')) -and $r.Err -eq '') '真实帮助示例结果错误' }
}
if ($IsWindows) {
    foreach ($path in @('NUL','CON','NUL:','\\.\NUL','bad|name',('x'*300))) {
        $null = Invoke-Case ('windows-invalid-'+$records.Count) @('--json',$path,'-') -Exit 3 -KeepStdinOpen -Check { param($r) Error-Is $r invalid_path }
    }
    $lock = [IO.File]::Open($one,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None)
    try { $null = Invoke-Case windows-denied @('--json',$one,'-') -Exit 5 -KeepStdinOpen -Check { param($r) Error-Is $r permission_denied } }
    finally { $lock.Dispose() }
    $link = Join-Path $fixture 'file-link'
    [void][IO.File]::CreateSymbolicLink($link,$one)
    try { $null = Invoke-Case windows-reparse @('--json',$link,'-') -Exit 3 -KeepStdinOpen -Check { param($r) Error-Is $r not_a_file } }
    finally { [IO.File]::Delete($link) }
}
else {
    $uid = & id -u
    Require ($LASTEXITCODE -eq 0 -and [int]$uid -ne 0) 'Linux必须普通用户执行'
    $fifo = Join-Path $fixture 'fifo'; $socket = Join-Path $fixture 'socket'
    $null = Invoke-Case mkfifo @($fifo) -Program (Get-Command mkfifo -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source -Preparation
    $null = Invoke-Case socket-create @('-c','import socket,sys; s=socket.socket(socket.AF_UNIX); s.bind(sys.argv[1]); s.close()',$socket) -Program (Get-Command python3 -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source -Preparation
    $fileLink = Join-Path $fixture 'file-link'; $fifoLink = Join-Path $fixture 'fifo-link'
    [void][IO.File]::CreateSymbolicLink($fileLink,$one); [void][IO.File]::CreateSymbolicLink($fifoLink,$fifo)
    try {
        foreach ($path in @($fifo,$socket,'/dev/null',$fileLink,$fifoLink)) {
            foreach ($side in @('left','right')) {
                $null = Invoke-Case ('nonregular-'+$records.Count) ($side -eq 'left' ? @('--json',$path,$one) : @('--json',$one,$path)) -Exit 3 -KeepStdinOpen -Check { param($r) Error-Is $r not_a_file $path }
                $null = Invoke-Case ('nonregular-stdin-'+$records.Count) ($side -eq 'left' ? @('--json',$path,'-') : @('--json','-',$path)) -Exit 3 -KeepStdinOpen -Check { param($r) Error-Is $r not_a_file $path }
            }
        }
    }
    finally { [IO.File]::Delete($fileLink); [IO.File]::Delete($fifoLink) }
    $null = Invoke-Case chmod-deny @('000',$one) -Program (Get-Command chmod -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source -Preparation
    try { $null = Invoke-Case linux-denied @('--json',$one,'-') -Exit 5 -KeepStdinOpen -Check { param($r) Error-Is $r permission_denied } }
    finally { $null = Invoke-Case chmod-restore @('600',$one) -Program (Get-Command chmod -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source -Preparation }
    foreach ($path in @(('x'*300), (('segment/'*600)+'missing'))) {
        $null = Invoke-Case ('linux-long-'+$records.Count) @('--json',$path,'-') -Exit 4 -KeepStdinOpen -Check { param($r) Error-Is $r not_found $path }
    }
}
Require ((Get-Item $exe).Length -lt 15000000) '单文件体积达到15MB'
$versionRow = $records[0]
Require ($versionRow.elapsedMs -lt 100) "首次全新version进程启动 $($versionRow.elapsedMs)ms，达到100ms"
@{sha=[string]$sha;binary=$exe;binarySha256=$hash;completed=$true;binaryBytes=(Get-Item $exe).Length;freshProcessVersionMs=$versionRow.elapsedMs;coldCache='未清空共享磁盘缓存';passed=$records.Count;skipped=0;cases=$records.ToArray()} | ConvertTo-Json -Depth 16 | Set-Content (Join-Path $run 'summary.json') -Encoding utf8
Write-Output "diffline指定产物完整黑盒通过：$($records.Count)项，零跳过；SHA=$sha；产物SHA256=$hash"
