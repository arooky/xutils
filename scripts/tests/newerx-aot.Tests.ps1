param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$RunDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$project = [xml][IO.File]::ReadAllText((Join-Path $repo 'xutils-dotnet/src/Newerx/Newerx.csproj'))
$versions = @($project.SelectNodes('/Project/PropertyGroup/Version'))
if ($versions.Count -ne 1 -or $versions[0].InnerText -notmatch '^\d+\.\d+\.\d+$') { throw '项目版本缺失或不唯一' }
$expectedVersion = $versions[0].InnerText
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
        @{sha=[string]$sha;binary=$exe;binarySha256=$hash;cases=$records.ToArray()} | ConvertTo-Json -Depth 16 | Set-Content (Join-Path $run 'summary.json') -Encoding utf8
    }
}
function Keys-Is($Object, [string[]]$Keys) { Require ((@($Object.Keys | Sort-Object) -join ',') -eq (@($Keys | Sort-Object) -join ',')) 'JSON字段集合错误' }
function Json-Result($r) {
    Require ($r.Err -eq '') 'JSON stderr非空'
    Require (-not $r.Out.Contains([char]27)) 'JSON含ANSI'
    $j=$r.Out|ConvertFrom-Json -AsHashtable -DateKind String
    Keys-Is $j @('tool','version','command','ok','result','error')
    Require ($j.tool -eq 'newerx' -and $j.version -eq $expectedVersion -and $j.command -eq 'newerx') 'envelope身份错误'
    return $j
}
function Report-Is($r,[string]$Side,[string]$First,[string]$Second,[string]$Evidence='') {
    $j=Json-Result $r; $v=$j.result
    Require ($null -ne $v -and $v.newer -eq $Side -and $v.first -ceq $First -and $v.second -ceq $Second) '原始路径或赢家错误'
    Require ($j.ok -eq ($Side -eq 'first')) 'ok语义错误'
    if($Side -eq 'first'){Require ($null -eq $j.error) '成功error非空'}
    else {Require ($j.error.code -eq ($Side -eq 'equal' ? 'equal' : 'not_newer')) '否结果错误码错误'}
    Require ($v.first_mtime.EndsWith('Z') -and $v.second_mtime.EndsWith('Z')) 'mtime不是UTC'
    $keys=@('first','second','first_mtime','second_mtime','newer')
    if($Evidence){$keys+=@('first_evidence_path','second_evidence_path');Require ($v.first_evidence_path -ceq [IO.Path]::GetFullPath($Evidence)) '证据路径错误'}
    Keys-Is $v $keys
}
function Error-Is($r,[string]$Code) {
    $j=Json-Result $r
    Require (-not $j.ok -and $null -eq $j.result -and $j.error.code -eq $Code) "错误不是 $Code 或含部分赢家"
}
function Stamp([string]$Path,[datetime]$Time) {
    if([IO.Directory]::Exists($Path)){[IO.Directory]::SetLastWriteTimeUtc($Path,$Time)}
    else{[IO.File]::SetLastWriteTimeUtc($Path,$Time)}
    $actual=[IO.File]::GetLastWriteTimeUtc($Path)
    Require ($actual -eq $Time) 'mtime写后读回不符'
}
function New-CaseDirectory([string]$Name){$p=Join-Path $fixture $Name;[void][IO.Directory]::CreateDirectory($p);return $p}
function Invoke-ReportCase([string]$Name,[string[]]$Argv,[string]$Side,[string]$First,[string]$Second,[string]$Evidence=''){
    $null=Invoke-Case $Name $Argv -Exit ($Side -eq 'first' ? 0 : 1) -KeepStdinOpen -Check {param($r) Report-Is $r $Side $First $Second $Evidence}
}
$t0=[datetime]::new(2026,1,1,0,0,0,[DateTimeKind]::Utc);$t1=$t0.AddSeconds(2);$t2=$t0.AddSeconds(4)
$a=Put ('中文-'+[char]::ConvertFromUtf32(0x1f680)+'.txt') ([byte[]]@(255,0,13,10))
$b=Put 'b.txt' @();Stamp $a $t1;Stamp $b $t0
$missing=Join-Path $fixture '未找到'
$null=Invoke-Case version @('-V') -KeepStdinOpen -Check {param($r) Require ($r.Out.Trim() -eq "newerx $expectedVersion" -and $r.Err -eq '') '版本错误'}
$helpResult=Invoke-Case help @('--help') -KeepStdinOpen -Check {param($r) Require ($r.Out.Contains('示例') -and $r.Out.Contains('--recursive') -and $r.Err -eq '') '帮助错误'}
Invoke-ReportCase first @('--json',$a,$b) first $a $b
Invoke-ReportCase second @('--json',$b,$a) second $b $a
Invoke-ReportCase equal @('--json',$a,$a) equal $a $a
foreach($tol in @('0s','0ms','1ms','1s','1.999s','1m30s',' 2s ','2s','2000ms')){
    $side=$tol -in @('1m30s',' 2s ','2s','2000ms') ? 'equal' : 'first'
    Invoke-ReportCase ('tolerance-'+[array]::IndexOf(@('0s','0ms','1ms','1s','1.999s','1m30s',' 2s ','2s','2000ms'),$tol)) @('--json','--tolerance',$tol,$a,$b) $side $a $b
}
$index=0
foreach($tol in @('-1s','5','5x','1h','',' ','1..2s',('9'*300+'s'),'600000000000s600000000000s','9223372036854775807ms')){
    $null=Invoke-Case ("bad-duration-"+$index++) @('--json','--tolerance',$tol,$missing,$b) -Exit 3 -KeepStdinOpen -Check {param($r) Error-Is $r invalid_duration}
}
foreach($argsCase in @(@(),@($a),@($a,$b,$a),@('--bogus',$a,$b),@('--tolerance'),@('--dry-run',$a,$b))){
    $null=Invoke-Case ("usage-"+$index++) $argsCase -Exit 2 -Check {param($r) Require ($r.Out -eq '' -and $r.Err -ne '') '用法错误流分离失败'}
}
foreach($pair in @(@($missing,$b),@($a,$missing))){
    $null=Invoke-Case ("missing-"+$index++) (@('--json')+$pair) -Exit 4 -Check {param($r) Error-Is $r not_found}
}
$null=Invoke-Case blank @('--json',' ',$a) -Exit 3 -Check {param($r) Error-Is $r invalid_path}
foreach($flags in @(@(),@('-v'),@('-vv'),@('-q'),@('-q','-v'),@('--no-color'))){
    $null=Invoke-Case ("human-"+$index++) ($flags+@($a,$b)) -Check {param($r)
        Require ($r.Err -eq '' -and -not $r.Out.Contains([char]27)) '人类轨流/颜色错误'
        if($flags -contains '-q'){Require ($r.Out.Trim() -eq 'first') 'quiet不优先'}
        else{Require ($r.Out.Contains($a) -and $r.Out.Contains('first_mtime')) 'Unicode人类摘要错误'
            Require ($r.Out.Contains('first_ticks') -eq ($flags -contains '-v' -or $flags -contains '-vv')) 'verbose错误'}
    }
    Invoke-ReportCase ("json-flags-"+$index++) (@('--json')+$flags+@($a,$b)) first $a $b
}
$dash=Put '-' @();Stamp $dash $t0
$null=Invoke-Case literal-dash @('--json','-','-') -Exit 1 -KeepStdinOpen -Cwd $fixture -Check {param($r) Report-Is $r equal '-' '-'}
$null=Invoke-Case absent-dash @('--json','-',$a) -Exit 4 -KeepStdinOpen -Cwd $repo -Check {param($r) Error-Is $r not_found}
$l=New-CaseDirectory 'left';$r=New-CaseDirectory 'right';$sub=New-CaseDirectory 'left/a';$deep=Put 'left/a/b' @();$a0=Put 'left/a0' @()
Stamp $a0 $t2;Stamp $deep $t2;Stamp $sub $t0;Stamp $l $t0;Stamp $r $t1
Invoke-ReportCase node-only @('--json',$l,$r) second $l $r
Invoke-ReportCase mixed @('--json',$a,$r) equal $a $r
Invoke-ReportCase recursive @('--json','--recursive',$l,$r) first $l $r $deep
Invoke-ReportCase recursive-second @('--json','--recursive',$r,$l) second $r $l $r
Invoke-ReportCase recursive-tolerance @('--json','--recursive','--tolerance','2s',$l,$r) equal $l $r $deep
Stamp $l $t2
Invoke-ReportCase root-tie @('--json','--recursive',$l,$r) first $l $r $l
Stamp $l $t0
$cap=Put 'left/B' @();Stamp $cap $t2;Stamp $l $t0
Invoke-ReportCase ordinal-case @('--json','--recursive',$l,$r) first $l $r $cap
foreach($combo in @(@($a,$b),@($a,$l),@($l,$a))){
    $null=Invoke-Case ("recursive-nondir-"+$index++) (@('--json','--recursive')+$combo) -Exit 3 -Check {param($x) Error-Is $x invalid_path}
}
$empty=New-CaseDirectory 'empty';Stamp $empty $t2
Invoke-ReportCase empty @('--json','--recursive',$empty,$r) first $empty $r $empty
foreach($flags in @(@('-q'),@('-v'),@('-q','-v'))){
    $null=Invoke-Case ("recursive-human-"+$index++) (@('--recursive')+$flags+@($l,$r)) -Check {param($x)
        if($flags -contains '-q'){Require ($x.Out.Trim() -eq 'first') '递归quiet错误'}
        else{Require ($x.Out.Contains($cap) -and $x.Out.Contains('first_evidence_path') -and $x.Out.Contains('first_ticks')) '递归证据/ticks错误'}
        Require ($x.Err -eq '') '递归成功stderr非空'
    }
}
$long=New-CaseDirectory 'deep';$cur=$long
for($i=0;$i-lt 140;$i++){$cur=Join-Path $cur 'd';[void][IO.Directory]::CreateDirectory($cur)}
$winner=Join-Path $cur 'win';[IO.File]::WriteAllBytes($winner,@())
$cur=$long;Stamp $cur $t0
for($i=0;$i-lt 140;$i++){$cur=Join-Path $cur 'd';Stamp $cur $t0}
Stamp $winner $t2
Invoke-ReportCase deep-tree @('--json','--recursive',$long,$r) first $long $r $winner
$outside=New-CaseDirectory 'outside';$outsideFile=Put 'outside/future' @();Stamp $outsideFile $t2.AddYears(1)
$links=[Collections.Generic.List[string]]::new()
try {
    foreach($linkCase in @(@('external',$outside),@('cycle',$l))){
        $link=Join-Path $l $linkCase[0]
        if($IsWindows){
            $null=Invoke-Case ('prepare-junction-'+$linkCase[0]) @('/d','/c','mklink','/J',$link,$linkCase[1]) -Program $env:ComSpec -Preparation
        }else{[void][IO.Directory]::CreateSymbolicLink($link,$linkCase[1])}
        $links.Add($link);Stamp $l $t0
        Invoke-ReportCase ('skip-link-'+$linkCase[0]) @('--json','--recursive',$l,$r) first $l $r $cap
        foreach($mode in @(@(),@('--recursive'))){
            $null=Invoke-Case ("root-link-"+$index++) (@('--json')+$mode+@($link,$r)) -Exit 3 -Check {param($x) Error-Is $x not_a_file}
        }
    }
}finally{foreach($link in $links){[IO.Directory]::Delete($link)}}
$secret=New-CaseDirectory 'left/secret';$hiddenFile=Put 'left/secret/hidden' @();Stamp $hiddenFile $t2.AddYears(1);Stamp $secret $t0;Stamp $l $t0
if($IsWindows){
    $acl=Get-Acl -LiteralPath $secret
    $deny=Get-Acl -LiteralPath $secret
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $rule=[Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::ListDirectory,[Security.AccessControl.AccessControlType]::Deny)
    $deny.AddAccessRule($rule);Set-Acl -LiteralPath $secret -AclObject $deny
}else{
    $oldMode=[IO.File]::GetUnixFileMode($secret);[IO.File]::SetUnixFileMode($secret,[IO.UnixFileMode]0)
}
try{
    $null=Invoke-Case permission-first @('--json','--recursive',$l,$r) -Exit 5 -Check {param($x) Error-Is $x permission_denied}
    $null=Invoke-Case permission-second @('--json','--recursive',$r,$l) -Exit 5 -Check {param($x) Error-Is $x permission_denied}
    Invoke-ReportCase no-recursion-permission @('--json',$l,$r) second $l $r
}finally{
    if($IsWindows){Set-Acl -LiteralPath $secret -AclObject $acl}
    else{[IO.File]::SetUnixFileMode($secret,$oldMode)}
}
if(-not $IsWindows){
    $fifo=Join-Path $fixture 'fifo'
    $null=Invoke-Case prepare-fifo @($fifo) -Program '/usr/bin/mkfifo' -Preparation
    try{
        Stamp $fifo $t2
        Invoke-ReportCase fifo-metadata @('--json',$fifo,$b) first $fifo $b
        $fifoTree=Join-Path $l 'fifo';[IO.File]::Move($fifo,$fifoTree);Stamp $secret $t0;Stamp $hiddenFile $t0;Stamp $l $t0
        Invoke-ReportCase fifo-recursive @('--json','--recursive',$l,$r) first $l $r $cap
        [IO.File]::Delete($fifoTree)
    }finally{if([IO.File]::Exists($fifo)){[IO.File]::Delete($fifo)}}
    $socketPath=Join-Path ([IO.Path]::GetTempPath()) ('nx-'+[guid]::NewGuid().ToString('N'))
    $socket=[Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::Unix,[Net.Sockets.SocketType]::Stream,[Net.Sockets.ProtocolType]::Unspecified)
    try{
        $socket.Bind([Net.Sockets.UnixDomainSocketEndPoint]::new($socketPath));Stamp $socketPath $t2
        Invoke-ReportCase socket-metadata @('--json',$socketPath,$b) first $socketPath $b
    }finally{$socket.Dispose();[IO.File]::Delete($socketPath)}
}
if($IsWindows){
    Invoke-ReportCase win-separators @('--json',$a.Replace('\','/'),$b.Replace('\','/')) first ($a.Replace('\','/')) ($b.Replace('\','/'))
}
$rootHelp = @($helpResult.Out.Split("`n") | ForEach-Object { $_.Trim() })
$demo = New-CaseDirectory '示例'
$sourceFile = Put '示例/source.txt' @()
$buildFile = Put '示例/build.txt' @()
$sourceDir = New-CaseDirectory '示例/src'
$buildDir = New-CaseDirectory '示例/build'
$child = Put '示例/src/main.cpp' @()
Stamp $sourceFile $t2
Stamp $buildFile $t1
Stamp $sourceDir $t0
Stamp $buildDir $t1
Stamp $child $t2
# 单独放置示例输入。目录本身较旧，内部文件较新，必须区分两种口径。
$helpCases = @(
    @('source.txt','build.txt'),
    @('--json','source.txt','build.txt'),
    @('--tolerance','1s','source.txt','build.txt'),
    @('src','build'),
    @('--recursive','src','build')
)
foreach ($n in 0..4) {
    $argsHelp = $helpCases[$n]
    $line = 'newerx ' + ($argsHelp -join ' ')
    Require ($rootHelp -ccontains $line) "帮助缺少当前示例 $line"
    $null = Invoke-Case ("help-example-" + ($n+1)) $argsHelp -Cwd $demo -Exit ($n -eq 3 ? 1 : 0) -Check {
        param($x)
        Require ($x.Err -eq '' -and $x.Out -ne '') '帮助例双流错误'
        if ($n -eq 1) {
            Report-Is $x first 'source.txt' 'build.txt'
        } else {
            $winner = $n -eq 3 ? 'second' : 'first'
            Require ($x.Out -match "(?m)^newer\s+$winner\s*$") "帮助示例赢家应为 $winner"
        }
        if ($n -eq 4) {
            Require ($x.Out.Contains('evidence_path') -and $x.Out.Contains('main.cpp')) '帮助递归缺少子项证据'
        }
    }
}
@{sha=[string]$sha;binary=$exe;binarySha256=$hash;platform=( $IsWindows ? 'win-x64' : 'linux-x64');passed=@($records|Where-Object passed).Count;total=$records.Count;cases=$records.ToArray()}|ConvertTo-Json -Depth 16|Set-Content (Join-Path $run 'summary.json') -Encoding utf8
Write-Output "newerx 指定产物专项矩阵全部通过：$($records.Count)，SHA=$sha"