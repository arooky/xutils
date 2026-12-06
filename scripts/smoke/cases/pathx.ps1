# ---------------------------------------------------------------- pathx 用例

if ($needPathx) {
    Write-Section 'pathx'
    $pathxNativeStyle = if ($IsWindows) { 'windows' } else { 'unix' }
    $pathxDirectoryLink = if ($IsWindows) { 'junction-to-target' } else { 'symlink-to-target' }

    Invoke-Case -Name '-V 输出版本' -Exe $Pathx -Expect 0 `
        -CliArgs @('-V') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'pathx 0.8.4' }

    Invoke-Case -Name 'normalize 折叠 . 与 ..' -Exe $Pathx -Expect 0 `
        -CliArgs @('normalize', (Join-Path $Tree 'src\..\docs\.\README.md')) `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq (Join-Path $Tree 'docs\README.md') }

    Invoke-Case -Name 'normalize --json envelope' -Exe $Pathx -Expect 0 `
        -CliArgs @('normalize', (Join-Path $Tree 'src\main.cpp'), '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'pathx' -and $o.command -eq 'normalize' -and $o.result.normalized
        }

    Invoke-Case -Name 'absolute --base 拼接' -Exe $Pathx -Expect 0 `
        -CliArgs @('absolute', 'src/main.cpp', '--as', $pathxNativeStyle, '--base', $Tree) `
        -Validate { param($r)
            $out = $r.StdOut.TrimEnd()
            $out -eq (Join-Path $Tree 'src/main.cpp')
        }

    Invoke-Case -Name 'absolute --json envelope' -Exe $Pathx -Expect 0 `
        -CliArgs @('absolute', 'src/main.cpp', '--as', $pathxNativeStyle, '--base', $Tree, '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.command -eq 'absolute' -and
                $o.result.absolute -eq (Join-Path $Tree 'src\main.cpp')
        }

    Invoke-Case -Name 'split --json 多扩展名' -Exe $Pathx -Expect 0 `
        -CliArgs @('split', (Join-Path $Tree 'build\Debug\obj\x64\artifacts\app.tar.gz'), '--json') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.file_name -eq 'app.tar.gz' -and
                $o.result.extensions -contains 'tar' -and $o.result.extensions -contains 'gz'
        }

    Invoke-Case -Name 'split --json Unicode 文件名' -Exe $Pathx -Expect 0 `
        -CliArgs @('split', (Join-Path $Names "emoji-$([char]::ConvertFromUtf32(0x1F680))-file.txt"), '--json') `
        -Validate { param($r) ($r.StdOut | ConvertFrom-Json).result.extension -eq 'txt' }

    Invoke-Case -Name 'relative 同根跨子树' -Exe $Pathx -Expect 0 `
        -CliArgs @('relative', (Join-Path $Tree 'src\core'), (Join-Path $Tree 'docs\api\v1')) `
        -Validate { param($r) $r.StdOut -match '\.\.' -and $r.StdOut -match 'docs' }

    Invoke-Case -Name 'relative 跨根（结果为否）' -Exe $Pathx -Expect 1 `
        -CliArgs @('relative', 'C:\windows', 'D:\data')

    Invoke-Case -Name 'isabs 绝对路径' -Exe $Pathx -Expect 0 `
        -CliArgs @('isabs', $Tree) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'true' }

    Invoke-Case -Name 'isabs 相对路径' -Exe $Pathx -Expect 1 `
        -CliArgs @('isabs', 'src\main.cpp') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'false' }

    Invoke-Case -Name 'same 词法相同' -Exe $Pathx -Expect 0 `
        -CliArgs @('same', (Join-Path $Tree 'src\main.cpp'), (Join-Path $Tree 'docs\..\src\.\main.cpp')) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'same' }

    Invoke-Case -Name 'same 词法不同' -Exe $Pathx -Expect 1 `
        -CliArgs @('same', (Join-Path $Tree 'src\main.cpp'), (Join-Path $Tree 'docs\README.md')) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'different' }

    Invoke-Case -Name 'same --physical 穿透本平台目录链接' -Exe $Pathx -Expect 0 `
        -CliArgs @('same', '--physical',
            (Join-Path $Links ($pathxDirectoryLink + '/payload.txt')),
            (Join-Path $Links 'real-target\payload.txt')) `
        -RequiresPath (Join-Path $Links $pathxDirectoryLink) `
        -Validate { param($r) $r.StdOut.Trim() -eq 'same' }

    Invoke-Case -Name 'resolve 穿透本平台目录链接' -Exe $Pathx -Expect 0 `
        -CliArgs @('resolve', (Join-Path $Links ($pathxDirectoryLink + '/payload.txt'))) `
        -RequiresPath (Join-Path $Links $pathxDirectoryLink) `
        -Validate { param($r) $r.StdOut.Trim() -eq (Join-Path $Links 'real-target\payload.txt') }

    Invoke-Case -Name 'resolve 穿透文件 symlink' -Exe $Pathx -Expect 0 `
        -CliArgs @('resolve', (Join-Path $Links 'symlink-to-file.txt')) `
        -RequiresPath (Join-Path $Links 'symlink-to-file.txt') `
        -Validate { param($r) $r.StdOut.Trim().EndsWith('payload.txt') }

    Invoke-Case -Name 'resolve 本平台大小写规则' -Exe $Pathx -Expect $(if ($IsWindows) { 0 } else { 4 }) `
        -CliArgs @('resolve', (Join-Path $Names 'main.txt')) `
        -Validate { param($r)
            if ($IsWindows) { $r.StdOut.Trim().EndsWith('Main.TXT') -and -not $r.StdErr }
            else { -not $r.StdOut -and $r.StdErr -match 'main.txt' }
        }

    Invoke-Case -Name 'resolve 精确大小写正例' -Exe $Pathx -Expect 0 `
        -CliArgs @('resolve', (Join-Path $Names 'Main.TXT')) `
        -Validate { param($r) $r.StdOut.Trim().EndsWith('Main.TXT') -and -not $r.StdErr }

    Invoke-Case -Name 'resolve 路径不存在' -Exe $Pathx -Expect 4 `
        -CliArgs @('resolve', (Join-Path $Fixtures 'no-such-dir\no-such-file.txt'))

    Invoke-Case -Name 'basename --strip 去后缀' -Exe $Pathx -Expect 0 `
        -CliArgs @('basename', (Join-Path $Tree 'src\main.cpp'), '--strip', '.cpp') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'main' }

    Invoke-Case -Name 'basename --strip 多扩展名' -Exe $Pathx -Expect 0 `
        -CliArgs @('basename', (Join-Path $Names 'archive.tar.gz'), '--strip', '.gz') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'archive.tar' }

    Invoke-Case -Name 'join --as unix 三段拼接' -Exe $Pathx -Expect 0 `
        -CliArgs @('join', '--as', 'unix', 'usr', 'local', 'bin') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'usr/local/bin' }

    Invoke-Case -Name 'join 段数不足（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('join', 'a')

    Invoke-Case -Name 'join 空段（输入无效）' -Exe $Pathx -Expect 3 `
        -CliArgs @('join', '--as', 'unix', 'a', '', 'b')

    Invoke-Case -Name 'dirname 提取父目录' -Exe $Pathx -Expect 0 `
        -CliArgs @('dirname', 'a/b/c.txt') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'a/b' }

    Invoke-Case -Name 'is-under 位于 base 下' -Exe $Pathx -Expect 0 `
        -CliArgs @('is-under', '--base', '/usr', '/usr/local') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'true' }

    Invoke-Case -Name 'is-under 自身不算 under' -Exe $Pathx -Expect 1 `
        -CliArgs @('is-under', '--base', '/usr', '/usr') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'false' }

    Invoke-Case -Name 'commonpath 组件前缀' -Exe $Pathx -Expect 0 `
        -CliArgs @('commonpath', '/usr/lib', '/usr/local/lib') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '/usr' }

    Invoke-Case -Name 'commonpath 无公共目录（结果为否）' -Exe $Pathx -Expect 1 `
        -CliArgs @('commonpath', 'foo', 'bar')

    Invoke-Case -Name 'commonpath 段数不足（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('commonpath', 'a')

    Invoke-Case -Name 'change-extension 替换最后扩展' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', 'a.tar.gz', '--to', 'txt') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'a.tar.txt' }

    Invoke-Case -Name 'change-extension 隐藏文件添加扩展' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', '.gitignore', '--to', 'bak') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '.gitignore.bak' }

    Invoke-Case -Name 'change-extension 空 --to 删除扩展' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', 'a.txt', '--to', '') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'a' }

    Invoke-Case -Name 'change-extension 非法扩展（输入无效）' -Exe $Pathx -Expect 3 `
        -CliArgs @('change-extension', 'a.txt', '--to', 'tar.gz')

    Invoke-Case -Name 'change-extension stdin 批处理' -Exe $Pathx -Expect 0 `
        -CliArgs @('change-extension', '-', '--to', 'txt') -StdIn @('src/a.tar.gz', 'Makefile') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq "src/a.tar.txt`nMakefile.txt" }

    Invoke-Case -Name 'convert --to wsl' -Exe $Pathx -Expect 0 `
        -CliArgs @('convert', 'C:\Users\dev\project', '--to', 'wsl') `
        -Validate { param($r) $r.StdOut.Trim() -eq '/mnt/c/Users/dev/project' }

    Invoke-Case -Name 'quote --shell powershell' -Exe $Pathx -Expect 0 `
        -CliArgs @('quote', (Join-Path $Names 'with space.txt'), '--shell', 'powershell') `
        -Validate { param($r) $r.StdOut.Trim().StartsWith("'") -and $r.StdOut -match 'with space' }

    Invoke-Case -Name 'uri 路径 → file URI' -Exe $Pathx -Expect 0 `
        -CliArgs @('uri', (Join-Path $Names 'with space.txt')) `
        -Validate { param($r) $r.StdOut.Trim().StartsWith('file:///') -and $r.StdOut -match '%20' }

    Invoke-Case -Name 'uri --decode 反向' -Exe $Pathx -Expect 0 `
        -CliArgs @('uri', 'file:///C:/a%20b/c.txt', '--decode') `
        -Validate { param($r) $r.StdOut.Trim() -eq 'C:\a b\c.txt' }

    Invoke-Case -Name 'stdin 批处理 normalize -' -Exe $Pathx -Expect 0 `
        -CliArgs @('normalize', '-') -StdIn @('C:\a\.\b', 'x\..\y') `
        -Validate { param($r) ($r.StdOut -split "`n").Count -eq 2 -and $r.StdOut -match 'C:\\a\\b' }

    Invoke-Case -Name 'man 输出 roff 手册页' -Exe $Pathx -Expect 0 `
        -CliArgs @('man') `
        -Validate { param($r) $r.StdOut -match '^\.TH PATHX 1' }

    Invoke-Case -Name 'completion pwsh 脚本' -Exe $Pathx -Expect 0 `
        -CliArgs @('completion', 'pwsh') `
        -Validate { param($r) $r.StdOut.Length -gt 0 }

    Invoke-Case -Name 'completion 非法 shell（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('completion', 'fish') `
        -Note 'pathx completion 只支持 bash|zsh|pwsh；fish 为解析错误 → 2'

    Invoke-Case -Name '--no-color 错误无 ANSI 转义' -Exe $Pathx -Expect 3 `
        -CliArgs @('normalize', '', '--no-color') `
        -Validate { param($r) -not $r.StdErr.Contains([char]27) -and $r.StdErr -match 'pathx:' }

    Invoke-Case -Name '-0 与 --json 互斥（用法错误）' -Exe $Pathx -Expect 2 `
        -CliArgs @('normalize', $Tree, '-0', '--json')

    Invoke-Case -Name '空路径（输入无效）' -Exe $Pathx -Expect 3 `
        -CliArgs @('normalize', '')
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
