# ---------------------------------------------------------------- encx 用例

if ($needEncx) {
    Write-Section 'encx'

    $encxMain = Join-Path $Tree 'src\main.cpp'

    $listFile = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($encxMain + [char]0))
        Invoke-Case -Name '只读 NUL 路径清单' -Exe $Encx -Expect 0 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.files.Count -eq 1 -and $o.result.files[0].path -ceq $encxMain -and $o.result.files[0].encoding_basis -ceq 'ascii'
            }
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($encxMain))
        Invoke-Case -Name '拒绝截断 NUL 清单' -Exe $Encx -Expect 3 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.error.code -eq 'invalid_path' -and $null -eq $o.result
            }
    } finally {
        [System.IO.File]::Delete($listFile)
    }

    Invoke-Case -Name '-V 输出版本' -Exe $Encx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'encx 0\.15\.0' }

    Invoke-Case -Name 'inspect 夹具 main.cpp' -Exe $Encx -Expect 0 `
        -CliArgs @('inspect', $encxMain) `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Encoding:' -and $r.StdOut -match 'UTF-8' }

    Invoke-Case -Name 'newline --dry-run 夹具' -Exe $Encx -Expect 0 `
        -CliArgs @('newline', $encxMain, '--to', 'crlf', '--dry-run') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'would rewrite newlines' }

    Invoke-Case -Name 'find 夹具树无非 utf-8' -Exe $Encx -Expect 0 `
        -CliArgs @('find', $Tree) `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }

    $encxExDir = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-ex-" + [guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Path $encxExDir | Out-Null
        Set-Content -LiteralPath (Join-Path $encxExDir 'keep.txt') -Value "ok`n" -Encoding utf8NoBOM
        [System.IO.File]::WriteAllBytes((Join-Path $encxExDir 'noise.bin'), [byte[]](0x68, 0x69, 0x00))
        Invoke-Case -Name 'find --exclude 跳过 .bin' -Exe $Encx -Expect 0 `
            -CliArgs @('find', '--exclude', '*.bin', $encxExDir) `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r) [string]::IsNullOrWhiteSpace($r.StdOut) }
    }
    finally {
        if (Test-Path -LiteralPath $encxExDir) {
            Remove-Item -LiteralPath $encxExDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $encxCtrlTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-ctrl-" + [guid]::NewGuid().ToString('N') + ".bin")
    try {
        [System.IO.File]::WriteAllBytes($encxCtrlTmp, [byte[]](0x68, 0x69, 0x00, 0x1B, 0x7A))
        Invoke-Case -Name 'inspect --control-characters NUL/ESC' -Exe $Encx -Expect 0 `
            -CliArgs @('inspect', '--json', '--control-characters', $encxCtrlTmp) `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $f = $o.result.files[0]
                $o.ok -eq $true -and $f.binary -eq $true -and
                    $f.has_control_characters -eq $true -and $f.control_character_count -ge 2
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxCtrlTmp) {
            Remove-Item -LiteralPath $encxCtrlTmp -Force -ErrorAction SilentlyContinue
        }
    }

    Invoke-Case -Name 'inspect stdin utf-8' -Exe $Encx -Expect 0 `
        -CliArgs @('inspect', '-') -StdIn @('hello') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'UTF-8' -and $r.StdOut -match 'File:' }

    $encxGbTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-gb18030-" + [guid]::NewGuid().ToString('N') + ".bin")
    try {
        [System.IO.File]::WriteAllBytes($encxGbTmp, [byte[]](0x81, 0x30, 0x81, 0x30))
        Invoke-Case -Name 'inspect 四字节 GB18030' -Exe $Encx -Expect 0 `
            -CliArgs @('inspect', '--json', $encxGbTmp) `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $f = $o.result.files[0]
                $o.ok -eq $true -and $o.version -eq '0.15.0' -and $f.encoding -eq 'gb18030'
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxGbTmp) {
            Remove-Item -LiteralPath $encxGbTmp -Force -ErrorAction SilentlyContinue
        }
    }

    $encxBakTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-bak-" + [guid]::NewGuid().ToString('N') + ".txt")
    $encxBakFile = $encxBakTmp + '.bak'
    try {
        $encxBakOrig = [byte[]](0x68, 0x69, 0x0A) # hi\n
        [System.IO.File]::WriteAllBytes($encxBakTmp, $encxBakOrig)
        Invoke-Case -Name 'convert --backup 核对 .bak' -Exe $Encx -Expect 0 `
            -CliArgs @('convert', $encxBakTmp, '--from', 'utf-8', '--to', 'utf-8-bom', '--backup') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                if (-not (Test-Path -LiteralPath $encxBakFile)) { return $false }
                $bak = [System.IO.File]::ReadAllBytes($encxBakFile)
                $after = [System.IO.File]::ReadAllBytes($encxBakTmp)
                if ($bak.Length -ne $encxBakOrig.Length) { return $false }
                for ($i = 0; $i -lt $encxBakOrig.Length; $i++) {
                    if ($bak[$i] -ne $encxBakOrig[$i]) { return $false }
                }
                $after.Length -eq 6 -and $after[0] -eq 0xEF -and $after[1] -eq 0xBB -and $after[2] -eq 0xBF
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxBakTmp) {
            Remove-Item -LiteralPath $encxBakTmp -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $encxBakFile) {
            Remove-Item -LiteralPath $encxBakFile -Force -ErrorAction SilentlyContinue
        }
    }

    $encxSjisTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("encx-smoke-sjis-" + [guid]::NewGuid().ToString('N') + ".bin")
    try {
        [System.IO.File]::WriteAllBytes($encxSjisTmp, [byte[]](0x82, 0xA0))
        Invoke-Case -Name 'convert --from shift-jis 日文平假名' -Exe $Encx -Expect 0 `
            -CliArgs @('convert', $encxSjisTmp, '--from', 'shift-jis', '--to', 'utf-8', '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $f = $o.result.files[0]
                $after = [System.IO.File]::ReadAllBytes($encxSjisTmp)
                $o.ok -eq $true -and $o.version -eq '0.15.0' -and
                    $f.encoding_from -eq 'shift-jis' -and $f.encoding_to -eq 'utf-8' -and
                    $after.Length -eq 3 -and $after[0] -eq 0xE3 -and $after[1] -eq 0x81 -and $after[2] -eq 0x82
            }
    }
    finally {
        if (Test-Path -LiteralPath $encxSjisTmp) {
            Remove-Item -LiteralPath $encxSjisTmp -Force -ErrorAction SilentlyContinue
        }
    }

    foreach ($codec in @(
        @{ Name = 'cp932'; Alias = 'mS932'; Bytes = [byte[]](0x87, 0x40); Text = [string][char]0x2460 },
        @{ Name = 'windows-1252'; Alias = 'Cp1252'; Bytes = [byte[]](0x80, 0x91, 0x92, 0x93, 0x94); Text = -join ([char[]](0x20AC, 0x2018, 0x2019, 0x201C, 0x201D)) }
    )) {
        $encxCodecTmp = Join-Path ([System.IO.Path]::GetTempPath()) ('encx-smoke-codec-' + [guid]::NewGuid().ToString('N') + '.bin')
        $encxCodecBak = $encxCodecTmp + '.bak'
        try {
            [System.IO.File]::WriteAllBytes($encxCodecTmp, $codec.Bytes)
            Invoke-Case -Name ($codec.Name + ' 解码与别名 backup') -Exe $Encx -Expect 0 `
                -CliArgs @('convert', $encxCodecTmp, '--from', $codec.Alias, '--to', 'utf-8', '--backup', '--json') `
                -RequiresPath $Encx -SkipReason $EncxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $f = $o.result.files[0]
                    $o.ok -eq $true -and $o.version -eq '0.15.0' -and
                        $f.encoding_from -eq $codec.Name -and $f.encoding_to -eq 'utf-8' -and
                        [System.IO.File]::ReadAllText($encxCodecTmp) -ceq $codec.Text -and
                        [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxCodecBak)) -eq [Convert]::ToHexString($codec.Bytes)
                }
            Invoke-Case -Name ($codec.Name + ' 反向编码') -Exe $Encx -Expect 0 `
                -CliArgs @('convert', $encxCodecTmp, '--from', 'utf-8', '--to', $codec.Alias, '--json') `
                -RequiresPath $Encx -SkipReason $EncxSkipReason `
                -Validate { param($r)
                    $o = $r.StdOut | ConvertFrom-Json
                    $o.ok -eq $true -and $o.result.files[0].encoding_to -eq $codec.Name -and
                        [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxCodecTmp)) -eq [Convert]::ToHexString($codec.Bytes)
                }
        }
        finally {
            foreach ($file in @($encxCodecTmp, $encxCodecBak)) {
                if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
            }
        }
    }

    $encxUndefinedTmp = Join-Path ([System.IO.Path]::GetTempPath()) ('encx-smoke-undefined-' + [guid]::NewGuid().ToString('N') + '.bin')
    $encxUndefinedBak = $encxUndefinedTmp + '.bak'
    try {
        [System.IO.File]::WriteAllBytes($encxUndefinedTmp, [byte[]](0x41, 0x81))
        Invoke-Case -Name 'windows-1252 未分配字节拒绝转换且不创建备份' -Exe $Encx -Expect 3 `
            -CliArgs @('convert', $encxUndefinedTmp, '--from', 'cp1252', '--to', 'utf-8', '--backup', '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.result.files[0].error.code -eq 'decode_error' -and
                    [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxUndefinedTmp)) -eq '4181' -and
                    -not [System.IO.File]::Exists($encxUndefinedBak)
            }
        [System.IO.File]::WriteAllBytes($encxUndefinedBak, [byte[]](0x4B))
        Invoke-Case -Name '备份冲突先于解码，保留原件和旧备份' -Exe $Encx -Expect 3 `
            -CliArgs @('convert', $encxUndefinedTmp, '--from', 'cp1252', '--to', 'utf-8', '--backup', '--json') `
            -RequiresPath $Encx -SkipReason $EncxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $null -eq $o.result -and $o.error.code -eq 'backup_conflict' -and
                    [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxUndefinedTmp)) -eq '4181' -and
                    [Convert]::ToHexString([System.IO.File]::ReadAllBytes($encxUndefinedBak)) -eq '4B'
            }
    }
    finally {
        foreach ($file in @($encxUndefinedTmp, $encxUndefinedBak)) {
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
        }
    }

    Invoke-Case -Name 'completion bash' -Exe $Encx -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match '_encx_complete' -and $r.StdOut -match 'newline' }

    Invoke-Case -Name 'completion zsh' -Exe $Encx -Expect 0 `
        -CliArgs @('completion', 'zsh') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'compdef _encx encx' }

    Invoke-Case -Name 'completion pwsh' -Exe $Encx -Expect 0 `
        -CliArgs @('completion', 'pwsh') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Register-ArgumentCompleter' }

    Invoke-Case -Name 'completion 缺 shell' -Exe $Encx -Expect 2 `
        -CliArgs @('completion') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }

    Invoke-Case -Name 'man roff' -Exe $Encx -Expect 0 `
        -CliArgs @('man') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) $r.StdOut -match '\.TH' -and $r.StdOut -match 'encx 0\.15\.0' }

    Invoke-Case -Name 'man 多余参数' -Exe $Encx -Expect 2 `
        -CliArgs @('man', 'extra') `
        -RequiresPath $Encx -SkipReason $EncxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
