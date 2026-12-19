# ---------------------------------------------------------------- 汇总

Write-ResultTable

$passed = @($script:Results | Where-Object { $_.Status -eq 'PASS' }).Count
$failed = @($script:Results | Where-Object { $_.Status -eq 'FAIL' }).Count
$skipped = @($script:Results | Where-Object { $_.Status -eq 'SKIP' }).Count

Write-Host ''
if ($script:UseColor) {
    Write-Host '汇总：' -NoNewline
    Write-Host " 通过 $passed" -ForegroundColor Green -NoNewline
    Write-Host ' /' -NoNewline
    Write-Host " 失败 $failed" -ForegroundColor ($failed -gt 0 ? 'Red' : 'DarkGray') -NoNewline
    Write-Host ' /' -NoNewline
    Write-Host " 跳过 $skipped" -ForegroundColor ($skipped -gt 0 ? 'Yellow' : 'DarkGray') -NoNewline
    Write-Host " （共 $($script:Results.Count) 条）"
}
else {
    Write-Host "汇总： 通过 $passed / 失败 $failed / 跳过 $skipped （共 $($script:Results.Count) 条）"
}

if ($Json) {
    $report = [ordered]@{
        generated_at = (Get-Date).ToString('o')
        tool         = $Tool
    }
    foreach ($registration in $SmokeTools) {
        $report[$registration.Name] = Get-Variable -Name $registration.Name -ValueOnly
    }
    $report.fixtures = $Fixtures
    $report += [ordered]@{
        summary      = [ordered]@{ total = $script:Results.Count; passed = $passed; failed = $failed; skipped = $skipped }
        cases        = @($script:Results | ForEach-Object {
            [ordered]@{
                name = $_.Name; command = $_.Command; expected = $_.Expected; actual = $_.Actual
                status = $_.Status; summary = $_.Summary; note = $_.Note
                stdout = $_.StdOut; stderr = $_.StdErr
            }
        })
    }
    # 变量名避开 $Json（与 -Json 开关同名，PowerShell 变量名大小写不敏感，赋值会因类型不匹配报错）
    $reportJson = $report | ConvertTo-Json -Depth 6
    if ($newReport) {
        $bytes = [Text.Encoding]::UTF8.GetBytes($reportJson + "`n")
        $stream = [IO.File]::Open($ReportPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
    } else {
        [System.IO.File]::WriteAllText($ReportPath, $reportJson + "`n", [System.Text.UTF8Encoding]::new($false))
    }
    Write-Note "结果已写入：$ReportPath"
}

Remove-Item -LiteralPath $script:StdErrFile -Force -ErrorAction SilentlyContinue
exit ($failed -gt 0 ? 1 : 0)
