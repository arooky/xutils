# ---------------------------------------------------------------- 前置准备

try {
    # 子进程的 stdout/stderr 按 UTF-8 读取，避免中文提示乱码（无控制台时忽略失败）
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
}
catch {
    Write-Note "设置 UTF-8 控制台编码失败，中文输出可能显示为乱码：$($_.Exception.Message)"
}

if ($Build -and @($SmokeTools | Where-Object { $_.Stack -eq 'dotnet' -and ($Tool -eq 'all' -or $_.Name -eq $Tool) }).Count -gt 0) { Invoke-DotnetBuild }

if ($Generate -or -not (Test-Path -LiteralPath (Join-Path $Fixtures 'env-snapshot.json'))) {
    if ($Generate) {
        Write-Note "生成夹具：pwsh `"$GeneratorScript`" -OutputRoot `"$Fixtures`""
        & $GeneratorScript -OutputRoot $Fixtures | Out-Null
    }
    else {
        Write-Host "夹具目录 $Fixtures 不存在或不完整。" -ForegroundColor Yellow
        Write-Host "请先运行：pwsh `"$GeneratorScript`" -OutputRoot `"$Fixtures`"" -ForegroundColor Yellow
        Write-Host '或以 -Generate 开关重跑本脚本自动生成。' -ForegroundColor Yellow
        exit 2
    }
}

# 变量名大小写不敏感：保留原工具段使用的 $Pathx / $needPathx 等绑定。
foreach ($registration in $SmokeTools) {
    $selected = $Tool -eq 'all' -or $Tool -eq $registration.Name
    Set-Variable -Name "need$($registration.Name)" -Value $selected
    Set-Variable -Name $registration.Name -Value $null
    if ($registration.Stack -eq 'dotnet') {
        Set-Variable -Name $registration.Name -Value (Resolve-ToolPath -Project $registration.Project -Executable $registration.Name)
    }
}
if (@($SmokeTools | Where-Object { $_.DotnetRequired -and (Get-Variable -Name "need$($_.Name)" -ValueOnly) -and -not (Get-Variable -Name $_.Name -ValueOnly) }).Count -gt 0) {
    Write-Host '未找到可执行文件（已查找 bin\Debug\net10.0 与 bin\Release\net10.0）。' -ForegroundColor Yellow
    Write-Host "请先运行：dotnet build `"$Solution`"" -ForegroundColor Yellow
    Write-Host '或以 -Build 开关重跑本脚本自动构建。' -ForegroundColor Yellow
    exit 2
}
foreach ($registration in $SmokeTools) {
    $name = $registration.Name
    $selected = Get-Variable -Name "need$name" -ValueOnly
    switch ($registration.Stack) {
        'go' {
            if ($selected) { Set-Variable -Name $name -Value (Resolve-GoToolPath -Name $name -ForceBuild:$Build) }
            Set-Variable -Name "${name}SkipReason" -Value "$name 产物缺失（Go 工具链不可用且 dist 无已有产物），用例跳过"
        }
        'cpp' {
            if ($selected) { Set-Variable -Name $name -Value (Resolve-CppToolPath -Name $name -ForceBuild:$Build) }
            Set-Variable -Name "${name}SkipReason" -Value "$name 产物缺失（cmake/ninja/vcpkg 不可用且 build 无已有产物），用例跳过"
        }
    }
}

Write-Note "仓库根：$RepoRoot"
foreach ($registration in $SmokeTools) {
    if (Get-Variable -Name "need$($registration.Name)" -ValueOnly) {
        Write-Note "$($registration.Label)：$(Get-Variable -Name $registration.Name -ValueOnly)"
    }
}
Write-Note "夹具  ：$Fixtures"

$SmokePreparationCompleted = $true
