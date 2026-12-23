# ---------------------------------------------------------------- headx 用例

if ($needHeadx) {
    Write-Section 'headx'

    $headxTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("headx-v014-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $headxTmp | Out-Null
    $headxReadme = Join-Path $Tree 'docs\README.md'
    $headxMain = Join-Path $Tree 'src\main.cpp'

    $listFile = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($headxMain + [char]0))
        Invoke-Case -Name '只读 NUL 路径清单' -Exe $Headx -Expect 0 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $true -and $o.result.files.Count -eq 1 -and $o.result.files[0].path -ceq $headxMain
            }
        [System.IO.File]::WriteAllBytes($listFile, [Text.Encoding]::UTF8.GetBytes($headxMain))
        Invoke-Case -Name '拒绝截断 NUL 清单' -Exe $Headx -Expect 3 `
            -CliArgs @('--files0-from', $listFile, '--json') `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate {
                param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.error.code -eq 'invalid_path' -and $null -eq $o.result
            }
    } finally {
        [System.IO.File]::Delete($listFile)
    }

    Invoke-Case -Name '-V 输出版本' -Exe $Headx -Expect 0 `
        -CliArgs @('-V') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'headx 0\.16\.0' }

    Invoke-Case -Name '文本夹具 README.md' -Exe $Headx -Expect 0 `
        -CliArgs @($headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Kind:' -and $r.StdOut -match 'text' }

    Invoke-Case -Name '--json ok=true kind=text' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxMain) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'headx' -and $o.command -eq 'headx' -and
                $o.result.files[0].kind -eq 'text' -and $o.result.files[0].size -eq 25
        }

    $headxZipDir = Join-Path $headxTmp 'headx-v02-smoke'
    $headxZip = Join-Path $headxTmp 'headx-v02-smoke.zip'
    New-Item -ItemType Directory -Force -Path $headxZipDir | Out-Null
    Set-Content -LiteralPath (Join-Path $headxZipDir 'hello.txt') -Value 'hi' -NoNewline
    Compress-Archive -LiteralPath (Join-Path $headxZipDir 'hello.txt') -DestinationPath $headxZip
    Invoke-Case -Name '--entries 列出 zip 中央目录' -Exe $Headx -Expect 0 `
        -CliArgs @('--entries', '--json', $headxZip) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $names = @($o.result.files[0].zip.entries)
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'zip' -and $names -contains 'hello.txt'
        }

    $emptyZip = Join-Path $headxTmp 'empty.zip'
    [byte[]]$endRecord = [byte[]]::new(22)
    ([byte[]](0x50, 0x4B, 0x05, 0x06)).CopyTo($endRecord, 0)
    [IO.File]::WriteAllBytes($emptyZip, $endRecord)
    Invoke-Case -Name '区分可读目录与空 ZIP' -Exe $Headx -Expect 0 `
        -CliArgs @('--entries', '--diagnose', '--json', $headxZip, $emptyZip) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $files = ($r.StdOut | ConvertFrom-Json).result.files
            $files.Count -eq 2 -and $files[0].zip.diagnostic.status -eq 'complete' -and
                $files[1].zip.diagnostic.status -eq 'empty' -and $files[1].zip.entries.Count -eq 0
        }
    Invoke-Case -Name '诊断需要条目检查' -Exe $Headx -Expect 2 `
        -CliArgs @('--diagnose', '--json', $headxZip) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).error.code -eq 'usage_error' }

    # 最小 PNG：签名 + IHDR + IDAT(4) + IEND，CRC 填 0（--chunks 不校验）
    $headxPng = Join-Path $headxTmp 'headx-v03-smoke.png'
    $pngBytes = [byte[]]@(
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x04, 0x49, 0x44, 0x41, 0x54,
        0x01, 0x02, 0x03, 0x04, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44,
        0x00, 0x00, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxPng, $pngBytes)
    Invoke-Case -Name '--chunks 列出 png IHDR 之后的 chunk' -Exe $Headx -Expect 0 `
        -CliArgs @('--chunks', '--json', $headxPng) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $chunks = @($o.result.files[0].png.chunks)
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'png' -and
                $chunks.Count -eq 2 -and $chunks[0].type -eq 'IDAT' -and $chunks[0].length -eq 4 -and
                $chunks[1].type -eq 'IEND' -and $chunks[1].length -eq 0
        }

    # 产物自身只在 Windows 上是 PE；其它平台是 ELF / Mach-O，--pe 应拒绝
    if ($IsWindows) {
        Invoke-Case -Name '--pe 列出节表（产物自身）' -Exe $Headx -Expect 0 `
            -CliArgs @('--pe', '--json', $Headx) `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $secs = @($o.result.files[0].pe.sections)
                $o.ok -eq $true -and $o.result.files[0].kind -eq 'pe' -and $secs.Count -gt 0 -and
                    $null -ne $secs[0].name -and $null -ne $secs[0].virtual_size -and $null -ne $secs[0].raw_size
            }
    } else {
        Invoke-Case -Name '--pe 拒绝非 PE 产物自身' -Exe $Headx -Expect 3 `
            -CliArgs @('--pe', '--json', $Headx) `
            -RequiresPath $Headx -SkipReason $HeadxSkipReason `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $o.ok -eq $false -and $o.result.files[0].error.code -eq 'invalid_input'
            }
    }

    Invoke-Case -Name '--pe 用于非 PE 退出码 3' -Exe $Headx -Expect 3 `
        -CliArgs @('--pe', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason

    # 最小 thin Mach-O 64 LE：magic + arm64 cputype + filetype=execute
    $headxMacho = Join-Path $headxTmp 'headx-v05-smoke-macho.bin'
    $machoBytes = [byte[]]@(
        0xCF, 0xFA, 0xED, 0xFE,
        0x0C, 0x00, 0x00, 0x01,
        0x00, 0x00, 0x00, 0x00,
        0x02, 0x00, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxMacho, $machoBytes)
    Invoke-Case -Name '合成 Mach-O kind=macho' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxMacho) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'macho' -and
                $o.result.files[0].macho.fat -eq $false -and
                $o.result.files[0].macho.cpu -eq 'arm64' -and
                $o.result.files[0].macho.filetype -eq 'execute'
        }

    # thin 64 LE：ncmds=2、sizeofcmds=40；cmd 0x19/24 字节 + 高位 cmd 0x80000022/16 字节
    $headxLc64 = Join-Path $headxTmp 'headx-v010-smoke-lc64le.bin'
    $lc64Bytes = [byte[]](
        @(0xCF, 0xFA, 0xED, 0xFE, 0x0C, 0x00, 0x00, 0x01,
          0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00,
          0x02, 0x00, 0x00, 0x00, 0x28, 0x00, 0x00, 0x00,
          0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00) +
        @(0x19, 0x00, 0x00, 0x00, 0x18, 0x00, 0x00, 0x00) + (@(0) * 16) +
        @(0x22, 0x00, 0x00, 0x80, 0x10, 0x00, 0x00, 0x00) + (@(0) * 8)
    )
    [System.IO.File]::WriteAllBytes($headxLc64, $lc64Bytes)
    Invoke-Case -Name '--load-commands thin 64 LE' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            $lc = @($f.macho.load_commands)
            $o.ok -eq $true -and $f.kind -eq 'macho' -and $f.bytes_read -eq 72 -and $lc.Count -eq 2 -and
                $lc[0].cmd -eq 25 -and $lc[0].offset -eq 32 -and $lc[0].size -eq 24 -and
                $lc[1].cmd -eq 2147483682 -and $lc[1].offset -eq 56 -and $lc[1].size -eq 16
        }

    Invoke-Case -Name '不加 --load-commands 无 load_commands 键' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'macho' -and
                -not ($o.result.files[0].macho.PSObject.Properties.Name -contains 'load_commands')
        }

    Invoke-Case -Name '--load-commands 人类轨列出命令' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Load cmds:\s+2' -and $r.StdOut -match '2147483682 56 16' }

    Invoke-Case -Name '-q --load-commands 只输出 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--load-commands', $headxLc64) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'macho' }

    # 截断：第二条命令声明 16 字节但文件只剩 8 字节，保留第一条
    $headxLcTrunc = Join-Path $headxTmp 'headx-v010-smoke-lc-trunc.bin'
    [System.IO.File]::WriteAllBytes($headxLcTrunc, $lc64Bytes[0..63])
    Invoke-Case -Name '--load-commands 截断保留已收集项' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLcTrunc) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $lc = @($o.result.files[0].macho.load_commands)
            $o.ok -eq $true -and $lc.Count -eq 1 -and $lc[0].offset -eq 32
        }

    # thin 32 BE：ncmds=1、sizeofcmds=12；cmd=1、cmdsize=12
    $headxLc32 = Join-Path $headxTmp 'headx-v010-smoke-lc32be.bin'
    $lc32Bytes = [byte[]]@(
        0xFE, 0xED, 0xFA, 0xCE, 0x00, 0x00, 0x00, 0x07,
        0x00, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0x02,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x0C,
        0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x0C,
        0x00, 0x00, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxLc32, $lc32Bytes)
    Invoke-Case -Name '--load-commands thin 32 BE' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLc32) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $lc = @($o.result.files[0].macho.load_commands)
            $o.ok -eq $true -and $o.result.files[0].macho.endian -eq 'be' -and $lc.Count -eq 1 -and
                $lc[0].cmd -eq 1 -and $lc[0].offset -eq 28 -and $lc[0].size -eq 12
        }

    $headxLcFat = Join-Path $headxTmp 'headx-v010-smoke-lc-fat.bin'
    [System.IO.File]::WriteAllBytes($headxLcFat, [byte[]]@(0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x02))
    Invoke-Case -Name '--load-commands fat 输出空数组' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxLcFat) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $m = $o.result.files[0].macho
            $o.ok -eq $true -and $m.fat -eq $true -and
                ($m.PSObject.Properties.Name -contains 'load_commands') -and @($m.load_commands).Count -eq 0
        }

    Invoke-Case -Name '--load-commands 忽略非 Mach-O' -Exe $Headx -Expect 0 `
        -CliArgs @('--load-commands', '--json', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'text' -and $null -eq $o.result.files[0].macho
        }

    # 最小 WASM：\0asm + little-endian version=1（8 字节）
    $headxWasm = Join-Path $headxTmp 'headx-v06-smoke-wasm.bin'
    $wasmBytes = [byte[]]@(0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00)
    [System.IO.File]::WriteAllBytes($headxWasm, $wasmBytes)
    Invoke-Case -Name '合成 WASM kind=wasm' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxWasm) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'wasm' -and
                $o.result.files[0].wasm.version -eq 1 -and
                -not ($o.result.files[0].wasm.PSObject.Properties.Name -contains 'sections')
        }

    Invoke-Case -Name '--sections 空模块输出空数组' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxWasm) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'wasm' -and
                $o.result.files[0].wasm.version -eq 1 -and
                @($o.result.files[0].wasm.sections).Count -eq 0
        }

    # version=1：零长度段、自定义段、普通段。offset 指向 section id。
    $headxWasmSections = Join-Path $headxTmp 'headx-v09-smoke-wasm-sections.bin'
    $wasmSec = [byte[]]@(
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
        0x01, 0x00,
        0x00, 0x03, 0x01, 0x61, 0x00,
        0x02, 0x04, 0x01, 0x60, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxWasmSections, $wasmSec)
    Invoke-Case -Name '--sections 列出 wasm section' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxWasmSections) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'wasm' -and
                $secs.Count -eq 3 -and
                $secs[0].id -eq 1 -and $secs[0].offset -eq 8 -and $secs[0].size -eq 0 -and
                $secs[1].id -eq 0 -and $secs[1].offset -eq 10 -and $secs[1].size -eq 3 -and
                $secs[2].id -eq 2 -and $secs[2].offset -eq 15 -and $secs[2].size -eq 4
        }

    Invoke-Case -Name '--sections 忽略非 wasm' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'text' -and $null -eq $o.result.files[0].wasm
        }

    Invoke-Case -Name '--custom-names 缺少 --sections 读取前退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--custom-names', 'headx-missing-custom-names.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -match '必须与 --sections' }

    Invoke-Case -Name '--sections --custom-names 忽略非 wasm' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--custom-names', '--json', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'text' -and $null -eq $o.result.files[0].wasm
        }

    # 自定义节：空名、中文「节」、非法 UTF-8（name=null）以及随后的 type 节。
    $headxWasmNames = Join-Path $headxTmp 'headx-v011-smoke-wasm-names.bin'
    $wasmNameBytes = [byte[]]@(
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
        0x00, 0x01, 0x00,
        0x00, 0x04, 0x03, 0xE8, 0x8A, 0x82,
        0x00, 0x02, 0x01, 0xFF,
        0x01, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxWasmNames, $wasmNameBytes)
    Invoke-Case -Name '--custom-names 空名、中文与坏名后续节' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--custom-names', '--json', $headxWasmNames) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $o.ok -eq $true -and $secs.Count -eq 4 -and
                $secs[0].name -eq '' -and $secs[1].name -eq '节' -and
                $null -eq $secs[2].name -and
                $secs[3].id -eq 1 -and $secs[3].offset -eq 21 -and $secs[3].size -eq 0 -and
                -not ($secs[3].PSObject.Properties.Name -contains 'name')
        }

    Invoke-Case -Name '--sections 默认省略 name' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--json', $headxWasmNames) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $secs.Count -eq 4 -and -not ($secs[1].PSObject.Properties.Name -contains 'name')
        }

    $headxWasmCtrl = Join-Path $headxTmp 'headx-v011-smoke-wasm-ctrl.bin'
    $wasmCtrl = [byte[]]@(
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
        0x00, 0x03, 0x02, 0x1B, 0x0A
    )
    [System.IO.File]::WriteAllBytes($headxWasmCtrl, $wasmCtrl)
    Invoke-Case -Name '--custom-names 人类轨转义控制字符' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--custom-names', $headxWasmCtrl) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $r.StdOut -match '\\x1b\\n' -and -not $r.StdOut.Contains([char]0x1B)
        }

    # 最小 VP8X WebP：RIFF + WEBP + VP8X canvas 10x20
    $headxWebp = Join-Path $headxTmp 'headx-v07-smoke-webp.bin'
    $webpBytes = [byte[]]@(
        0x52, 0x49, 0x46, 0x46, 0x16, 0x00, 0x00, 0x00,
        0x57, 0x45, 0x42, 0x50,
        0x56, 0x50, 0x38, 0x58, 0x0A, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x09, 0x00, 0x00, 0x13, 0x00, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxWebp, $webpBytes)
    Invoke-Case -Name '合成 WebP kind=webp' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxWebp) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'webp' -and
                $o.result.files[0].webp.width -eq 10 -and
                $o.result.files[0].webp.height -eq 20
        }

    # BITMAPINFOHEADER：10x-20、24 bpp
    $headxBmp = Join-Path $headxTmp 'headx-v08-smoke-bmp.bin'
    $bmpBytes = [byte[]]@(
        0x42, 0x4D, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x28, 0x00, 0x00, 0x00,
        0x0A, 0x00, 0x00, 0x00,
        0xEC, 0xFF, 0xFF, 0xFF,
        0x01, 0x00, 0x18, 0x00
    )
    [System.IO.File]::WriteAllBytes($headxBmp, $bmpBytes)
    Invoke-Case -Name '合成 BMP kind=bmp' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxBmp) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'bmp' -and
                $o.result.files[0].bmp.width -eq 10 -and
                $o.result.files[0].bmp.height -eq 20 -and
                $o.result.files[0].bmp.bits_per_pixel -eq 24
        }

    $headxBmpTruncated = Join-Path $headxTmp 'headx-v08-smoke-bmp-truncated.bin'
    [System.IO.File]::WriteAllBytes($headxBmpTruncated, $bmpBytes[0..24])
    Invoke-Case -Name '截断 BMP 不误判' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxBmpTruncated) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -ne 'bmp' -and $null -eq $o.result.files[0].bmp
        }

    $headxTiff = Join-Path $headxTmp 'headx-v08-smoke-bigtiff.bin'
    [System.IO.File]::WriteAllBytes($headxTiff, [byte[]]@(0x49, 0x49, 0x2B, 0x00))
    Invoke-Case -Name '合成 BigTIFF kind=tiff' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxTiff) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].kind -eq 'tiff' -and
                $o.result.files[0].tiff.byte_order -eq 'little' -and
                $o.result.files[0].tiff.bigtiff -eq $true
        }

    Invoke-Case -Name '--hex 缺值在读取前退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -notmatch '不存在' }

    Invoke-Case -Name '--hex 0 越界退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', '0', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -notmatch '不存在' }

    Invoke-Case -Name '--hex 4097 越界退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', '4097', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) }

    Invoke-Case -Name '--hex 重复退出 2' -Exe $Headx -Expect 2 `
        -CliArgs @('--hex', '16', '--hex', '32', 'headx-missing-hex.bin') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -notmatch '不存在' }

    $headxHex = Join-Path $headxTmp 'headx-v012-smoke-hex.bin'
    $hexBytes = New-Object byte[] 17
    $hexBytes[0] = 0xEF
    $hexBytes[1] = 0xBB
    $hexBytes[2] = 0xBF
    $hexBytes[3] = 0x00
    $hexBytes[4] = 0xFF
    for ($i = 5; $i -lt 17; $i++) { $hexBytes[$i] = 0x41 }
    [System.IO.File]::WriteAllBytes($headxHex, $hexBytes)
    Invoke-Case -Name '--hex BOM/NUL/高位字节' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '17', '--json', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].hex -eq 'efbbbf00ff414141414141414141414141' -and
                $o.result.files[0].bytes_read -eq 17
        }

    Invoke-Case -Name '--hex 人类轨每行 16 字节' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '17', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut -replace "`r", ''
            $text.Contains("Hex:`n  efbbbf00ff4141414141414141414141`n  41")
        }

    Invoke-Case -Name '-q --hex 仍只输出 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--hex', '17', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'text' -and $r.StdOut -notmatch 'Hex:' -and $r.StdOut -notmatch 'efbb' }

    $headxHexEmpty = Join-Path $headxTmp 'headx-v012-smoke-empty.bin'
    [System.IO.File]::WriteAllBytes($headxHexEmpty, [byte[]]@())
    Invoke-Case -Name '--hex 空文件为 empty' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '1', '--json', $headxHexEmpty) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'empty' -and $o.result.files[0].hex -eq '' -and
                $o.result.files[0].bytes_read -eq 0 -and $o.result.files[0].size -eq 0
        }

    Invoke-Case -Name '空普通文件 size=0' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxHexEmpty) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.16.0' -and
                $o.result.files[0].kind -eq 'empty' -and $o.result.files[0].size -eq 0 -and
                $null -ne $o.result.files[0].modified
        }

    Invoke-Case -Name '省略路径不把空 stdin 当空文件' -Exe $Headx -Expect 2 `
        -CliArgs @() -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) [string]::IsNullOrEmpty($r.StdOut) -and $r.StdErr -match '缺少路径' }

    Invoke-Case -Name '省略路径 --json 仍是用法错误' -Exe $Headx -Expect 2 `
        -CliArgs @('--json') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $false -and $o.error.code -eq 'usage_error' -and $null -eq $o.result
        }

    Invoke-Case -Name '空 stdin JSON size 未知' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', '-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.files[0].path -eq '-' -and
                $o.result.files[0].kind -eq 'empty' -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified -and
                $o.result.files[0].bytes_read -eq 0 -and
                -not ($o.result.files[0].PSObject.Properties.Name -contains 'hex')
        }

    Invoke-Case -Name '空 stdin --hex 仍为空前缀' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '4', '--json', '-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'empty' -and $o.result.files[0].hex -eq '' -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified -and
                $o.result.files[0].bytes_read -eq 0
        }

    Invoke-Case -Name '空 stdin 人类轨 Size 未知' -Exe $Headx -Expect 0 `
        -CliArgs @('-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut -replace "`r", ''
            $text -match 'Kind:\s+empty' -and $text -match 'Size:\s+-' -and $text -notmatch '0 B'
        }

    Invoke-Case -Name '空 stdin --hex 人类轨' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '8', '-') -UseArgumentList `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $text = $r.StdOut -replace "`r", ''
            $text -match 'Size:\s+-' -and $text -match 'Hex:' -and $text -notmatch 'Hex:\s*\r?\n  ' -and
                $text -notmatch '0 B'
        }

    Invoke-Case -Name '非空 stdin size 仍未知' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', '-') -StdIn @('hello') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.result.files[0].kind -eq 'text' -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified
        }

    Invoke-Case -Name '非空 stdin --hex 不改大小' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '8', '--json', '-') -StdIn @('hello') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hex = [string]$o.result.files[0].hex
            $o.result.files[0].kind -eq 'text' -and $hex.StartsWith('68656c6c6f') -and
                $null -eq $o.result.files[0].size -and $null -eq $o.result.files[0].modified
        }

    Invoke-Case -Name '默认 JSON 省略 hex' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxHex) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not ($o.result.files[0].PSObject.Properties.Name -contains 'hex')
        }

    $headxHexLimit = Join-Path $headxTmp 'headx-v012-smoke-4096.bin'
    $limitBytes = New-Object byte[] 4097
    for ($i = 0; $i -lt 4096; $i++) { $limitBytes[$i] = 0x7F }
    $limitBytes[4096] = 0x80
    [System.IO.File]::WriteAllBytes($headxHexLimit, $limitBytes)
    Invoke-Case -Name '--hex 4096 不含下一字节' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '4096', '--json', $headxHexLimit) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hex = [string]$o.result.files[0].hex
            $plain = & $Headx --json $headxHexLimit | ConvertFrom-Json
            $hex.Length -eq 8192 -and $hex -eq ('7f' * 4096) -and $hex.EndsWith('7f') -and
                $o.result.files[0].bytes_read -eq 4097 -and
                $plain.result.files[0].bytes_read -eq 4097
        }

    Invoke-Case -Name '--sections --hex 不改变 section' -Exe $Headx -Expect 0 `
        -CliArgs @('--sections', '--hex', '8', '--json', $headxWasmSections) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $secs = @($o.result.files[0].wasm.sections)
            $o.result.files[0].hex -eq '0061736d01000000' -and $secs.Count -eq 3 -and
                $secs[0].id -eq 1 -and $secs[0].offset -eq 8 -and $secs[0].size -eq 0 -and
                $o.result.files[0].bytes_read -eq (Get-Item -LiteralPath $headxWasmSections).Length
        }

    $headxFar = Join-Path $headxTmp 'headx-v012-smoke-far-pe.bin'
    $lfanew = 0x20000
    $far = New-Object byte[] ($lfanew + 94)
    $far[0] = 0x4D
    $far[1] = 0x5A
    $far[0x3C] = 0x00
    $far[0x3D] = 0x00
    $far[0x3E] = 0x02
    $far[0x3F] = 0x00
    $far[$lfanew] = 0x50
    $far[$lfanew + 1] = 0x45
    $far[$lfanew + 4] = 0x64
    $far[$lfanew + 5] = 0x86
    $far[$lfanew + 20] = 0x46
    $far[$lfanew + 24] = 0x0B
    $far[$lfanew + 25] = 0x02
    $far[$lfanew + 24 + 0x44] = 3
    [System.IO.File]::WriteAllBytes($headxFar, $far)
    Invoke-Case -Name '--hex 远偏移 PE 保留原始 e_lfanew' -Exe $Headx -Expect 0 `
        -CliArgs @('--hex', '64', '--json', $headxFar) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $hex = [string]$o.result.files[0].hex
            $plain = & $Headx --json $headxFar | ConvertFrom-Json
            $o.result.files[0].kind -eq 'pe' -and $hex.Length -eq 128 -and
                $hex.Substring(0, 4) -eq '4d5a' -and $hex.Substring(120, 8) -eq '00000200' -and
                $o.result.files[0].bytes_read -eq 65630 -and
                $plain.result.files[0].bytes_read -eq 65630 -and
                -not ($plain.result.files[0].PSObject.Properties.Name -contains 'hex')
        }

    $headxLink = Join-Path $headxTmp 'headx-v013-smoke-links.bin'
    $linkHex = 'cffaedfe0c000001000000000200000002000000380000000000000000000000' +
        '0c00000020000000180000000700000003020100000001006c69626100000000' +
        '1c000080180000000c000000407270617468000000000000'
    $linkBytes = New-Object byte[] ($linkHex.Length / 2)
    for ($i = 0; $i -lt $linkBytes.Length; $i++) {
        $linkBytes[$i] = [Convert]::ToByte($linkHex.Substring($i * 2, 2), 16)
    }
    [System.IO.File]::WriteAllBytes($headxLink, $linkBytes)
    Invoke-Case -Name '--macho-links 列出依赖与 rpath' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', '--json', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            $links = @($f.macho.links)
            $f.kind -eq 'macho' -and $links.Count -eq 2 -and
                $links[0].kind -eq 'load' -and $links[0].name -eq 'liba' -and
                $links[0].timestamp -eq 7 -and $links[0].current_version -eq 66051 -and
                $links[0].compatibility_version -eq 65536 -and
                $links[1].kind -eq 'rpath' -and $links[1].name -eq '@rpath' -and
                $null -eq $links[1].timestamp -and $null -eq $links[1].current_version
        }
    Invoke-Case -Name '--macho-links 人类轨与 quiet' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Links:' -and $r.StdOut -match 'liba' -and $r.StdOut -match '1\.2\.3' }
    Invoke-Case -Name '-q --macho-links 只输出 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--macho-links', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'macho' }
    Invoke-Case -Name '不开 --macho-links 则无 links' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            -not ($o.result.files[0].macho.PSObject.Properties.Name -contains 'links')
        }
    Invoke-Case -Name '--macho-links 与 --load-commands 同用' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', '--load-commands', '--json', $headxLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            @($f.macho.load_commands).Count -eq 2 -and @($f.macho.links).Count -eq 2 -and
                $f.macho.load_commands[0].cmd -eq 12 -and $f.macho.links[1].cmd -eq 2147483676
        }

    $headxLinkFat = Join-Path $headxTmp 'headx-v013-smoke-links-fat.bin'
    [System.IO.File]::WriteAllBytes($headxLinkFat, [byte[]](0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x01))
    Invoke-Case -Name '--macho-links fat 为空数组' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', '--json', $headxLinkFat) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $f = $o.result.files[0]
            $f.kind -eq 'macho' -and $f.macho.fat -eq $true -and @($f.macho.links).Count -eq 0
        }
    Invoke-Case -Name '--macho-links 非 Mach-O 忽略' -Exe $Headx -Expect 0 `
        -CliArgs @('--macho-links', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Kind:' -and $r.StdOut -match 'text' -and $r.StdOut -notmatch 'Links:' }

    $headxPeLink = Join-Path $headxTmp 'headx-v014-pe-links.bin'
    $peLinkBytes = [byte[]]::new(0x2000)
    $peLinkBytes[0] = 0x4d; $peLinkBytes[1] = 0x5a
    $peLinkBytes[0x40] = 0x50; $peLinkBytes[0x41] = 0x45
    $peLinkBytes[0x44] = 0x4c; $peLinkBytes[0x45] = 1; $peLinkBytes[0x46] = 1
    $peLinkBytes[0x54] = 0xe0; $peLinkBytes[0x58] = 0x0b; $peLinkBytes[0x59] = 1
    $peFields = @{
        0x3c = 0x40; 0x74 = 0x400000; 0xb4 = 16; 0xb8 = 0x1100; 0xbc = 40
        0x120 = 0x1000; 0x124 = 96; 0x140 = 0x2000; 0x144 = 0x1000
        0x148 = 0x2000; 0x14c = 0x200; 0x200 = 1; 0x204 = 0x1200
        0x224 = 0x401200; 0x30c = 0x1240; 0x310 = 1; 0x314 = 3; 0x318 = 2
        0x320 = 0x1180; 0x380 = 0x1220; 0x384 = 0xffff
    }
    foreach ($entry in $peFields.GetEnumerator()) {
        [BitConverter]::GetBytes([uint32]$entry.Value).CopyTo($peLinkBytes, [int]$entry.Key)
    }
    [Text.Encoding]::UTF8.GetBytes("DELAY.dll`0").CopyTo($peLinkBytes, 0x400)
    [Text.Encoding]::UTF8.GetBytes("Alpha`0").CopyTo($peLinkBytes, 0x420)
    [Text.Encoding]::UTF8.GetBytes("sample.dll`0").CopyTo($peLinkBytes, 0x440)
    [IO.File]::WriteAllBytes($headxPeLink, $peLinkBytes)
    Invoke-Case -Name '--pe-links 合成 PE32 的 delay 与 exports' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', '--json', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $p = $o.result.files[0].pe
            @($p.delay_imports).Count -eq 2 -and $p.delay_imports[0] -eq 'DELAY.dll' -and
                $p.delay_imports[1] -eq 'DELAY.dll' -and $p.exports.name -eq 'sample.dll' -and
                $p.exports.ordinal_base -eq 1 -and $p.exports.function_count -eq 3 -and
                $p.exports.name_count -eq 2 -and @($p.exports.names).Count -eq 2 -and
                $p.exports.names[0] -eq 'Alpha' -and $null -eq $p.exports.names[1]
        }
    Invoke-Case -Name '--pe-links 人类轨完整列表' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $r.StdOut -match 'Delay imports: 2' -and $r.StdOut -match 'Exports:\s+"sample.dll" 1 3 2' -and
                $r.StdOut -match '"Alpha"' -and $r.StdOut -match '  null'
        }
    Invoke-Case -Name '-q --pe-links 仍只有 kind' -Exe $Headx -Expect 0 `
        -CliArgs @('-q', '--pe-links', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq 'pe' }
    Invoke-Case -Name '--pe-links 与 --pe 共存' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', '--pe', '--json', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $p = ($r.StdOut | ConvertFrom-Json).result.files[0].pe
            @($p.sections).Count -eq 1 -and $p.exports.name -eq 'sample.dll' -and
                $p.PSObject.Properties.Name -contains 'imports'
        }
    Invoke-Case -Name '不开 --pe-links 则不加字段' -Exe $Headx -Expect 0 `
        -CliArgs @('--json', $headxPeLink) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r)
            $f = ($r.StdOut | ConvertFrom-Json).result.files[0]
            $p = $f.pe
            $f.kind -eq 'pe' -and $null -ne $p -and
                -not ($p.PSObject.Properties.Name -contains 'delay_imports') -and
                -not ($p.PSObject.Properties.Name -contains 'exports')
        }
    Invoke-Case -Name '--pe-links 非 PE 忽略' -Exe $Headx -Expect 0 `
        -CliArgs @('--pe-links', $headxReadme) `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut -match 'Kind:\s+text' -and $r.StdOut -notmatch 'Delay imports:|Exports:' }
    if ($IsWindows -and (Test-Path -LiteralPath $Headx)) {
        Write-Host '探索（非断言门禁）：只读 kernel32.dll --pe-links --json'
        & $Headx --pe-links --json 'C:\Windows\System32\kernel32.dll'
        Write-Host "探索退出码：$LASTEXITCODE"
    }

    Invoke-Case -Name 'completion bash 含新选项' -Exe $Headx -Expect 0 `
        -CliArgs @('completion', 'bash') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Contains('--macho-links') -and $r.StdOut.Contains('--pe-links') -and -not $r.StdOut.Contains("`r") }
    Invoke-Case -Name 'completion 拒绝 --json' -Exe $Headx -Expect 2 `
        -CliArgs @('completion', 'bash', '--json') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq '' }
    Invoke-Case -Name 'completion pwsh 含 --pe-links' -Exe $Headx -Expect 0 `
        -CliArgs @('completion', 'pwsh') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Contains('--pe-links') -and -not $r.StdOut.Contains("`r") }
    Invoke-Case -Name 'man 拒绝 --pe-links' -Exe $Headx -Expect 2 `
        -CliArgs @('man', '--pe-links') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Trim() -eq '' }
    Invoke-Case -Name 'man 含新选项' -Exe $Headx -Expect 0 `
        -CliArgs @('man') `
        -RequiresPath $Headx -SkipReason $HeadxSkipReason `
        -Validate { param($r) $r.StdOut.Contains('macho\-links') -and $r.StdOut.Contains('pe\-links') -and -not $r.StdOut.Contains("`r") }

    Remove-Item -LiteralPath $headxTmp -Recurse -Force -ErrorAction SilentlyContinue
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
