# ---------------------------------------------------------------- jsoncheck 用例
#
# 交叉点：scripts/smoke.ps1（conventions §13.3）。本段只加 jsoncheck 最小用例，不改已发布工具行为。

if ($needJsoncheck) {
    Write-Section 'jsoncheck'

    $jsonObject = Join-Path $JsonDir 'valid-object.json'
    $jsonInvalid = Join-Path $JsonDir 'invalid-syntax.json'
    $jsonUnicode = Join-Path $JsonDir 'unicode.json'
    $jsonCompact = Join-Path $JsonDir 'compact.json'
    $jsonDup = Join-Path $JsonDir 'duplicate-keys.json'

    Invoke-Case -Name '--version 输出' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--version') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq 'jsoncheck 0.15.1' }

    Invoke-Case -Name '合法对象文件' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @($jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut -match 'valid' -and $r.StdOut -match 'root_kind  object' }

    Invoke-Case -Name '--json envelope' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.tool -eq 'jsoncheck' -and $o.version -eq '0.15.1' -and
                $o.command -eq 'jsoncheck' -and $null -eq $o.error -and
                $o.result.valid -eq $true -and $o.result.root_kind -eq 'object'
        }

    Invoke-Case -Name '重复键的消息、指针和键名均转义' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--duplicate-keys', '--no-color', '-') `
        -StdIn @('{"x\u001b[31m\u202e":1,"x\u001b[31m\u202e":2}') `
        -Validate { param($r)
            $key = 'x\x1b[31m\u202e'
            $r.StdOut.Contains("duplicate object key '$key'") -and $r.StdOut.Contains("pointer    /$key`nkey        $key`n") -and
                $r.StdOut -notmatch "[`e`u{202e}]" -and !$r.StdErr
        }

    Invoke-Case -Name 'stdin --json -' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', '-') `
        -StdIn @('{"ok":true}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.result.source -eq '-' -and $o.result.valid -eq $true
        }

    Invoke-Case -Name '--assert 节点存在且为 null' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', '--assert', '/ok', '--assert', 'null:/ok', '-') `
        -StdIn @('{"ok":null}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $items = $o.result.assertions
            $o.ok -eq $true -and $items.Count -eq 2 -and $items[0].passed -eq $true -and
                $null -eq $items[0].expected_type -and $items[0].actual_type -ceq 'null' -and
                $items[1].expected_type -ceq 'null' -and $items[1].passed -eq $true
        }

    Invoke-Case -Name '--assert 缺失、类型不符后仍检查根' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--json', '--assert', '/missing', '--assert', 'number:/ok', '--assert', 'object:', '-') `
        -StdIn @('{"ok":null}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $items = $o.result.assertions
            $o.ok -eq $false -and $o.error.code -ceq 'assertion_failed' -and $items.Count -eq 3 -and
                $items[0].error_code -ceq 'not_found' -and $null -eq $items[0].actual_type -and
                $items[1].error_code -ceq 'type_mismatch' -and $items[1].actual_type -ceq 'null' -and
                $items[2].pointer -ceq '' -and $items[2].passed -eq $true
        }

    Invoke-Case -Name '质量汇总限制样本并隐藏输入值' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--input-format', 'jsonl', '--quality', '--assert', 'boolean:/ok', '--sample-limit', '1', '--json', '-') `
        -StdIn @('{"ok":true}', '{"ok":"quality-private"}', '{}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -ceq 'quality' -and $o.error.code -ceq 'quality_failed' -and
                $o.result.invalid -eq 2 -and $o.result.pointers[0].missing -eq 1 -and
                $o.result.samples.Count -eq 1 -and $o.result.samples[0].record_line -eq 2 -and
                $o.result.omitted -eq 1 -and $r.StdOut -notmatch 'quality-private' -and $r.StdErr -eq ''
        }

    $qualityRules = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($qualityRules, '{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status"]}')
        Invoke-Case -Name '复用质量规则区分字符串与数字' -Exe $Jsoncheck -Expect 1 `
            -CliArgs @('--input-format', 'jsonl', '--quality', '--rules', $qualityRules, '--json', '-') `
            -StdIn @('{"msg":"private","service":"api","status":503}', '{"service":"web","status":"503"}') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.StdErr -eq '' -and $o.command -ceq 'quality' -and $o.error.code -ceq 'quality_failed' -and
                    $o.result.valid -eq 1 -and $o.result.pointers[1].type_mismatches -eq 1 -and
                    $o.result.samples[0].record_line -eq 2 -and $r.StdOut -notmatch 'private|503'
            }

        [IO.File]::WriteAllText($qualityRules, '{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status","string:/msg"],"min_records":1,"non_empty":["/msg"],"enums":{"/service":["api","web"]}}')
        Invoke-Case -Name '整批行数达标，同一行空串和枚举不符只算一次失败' -Exe $Jsoncheck -Expect 1 `
            -CliArgs @('--input-format', 'jsonl', '--quality', '--rules', $qualityRules, '--json', '-') `
            -StdIn @('{"service":"api","status":200,"msg":"完成"}', '{"service":"private","status":503,"msg":""}') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.StdErr -eq '' -and $o.error.code -ceq 'quality_failed' -and $o.result.min_records_met -eq $true -and
                    $o.result.invalid -eq 1 -and $o.result.assertion_failures -eq 1 -and $o.result.valid -eq 1 -and
                    $o.result.pointers[0].enum_mismatches -eq 1 -and $o.result.pointers[2].empty_strings -eq 1 -and
                    $o.result.samples.Count -eq 2 -and $r.StdOut -notmatch 'private|api|web|503|完成'
            }

        [IO.File]::WriteAllText($qualityRules, '{"schema":"jsoncheck.rules.v1","assertions":["/private","number:/private"]}')
        Invoke-Case -Name '拒绝重复规则，隐藏指针并先于业务文件返回' -Exe $Jsoncheck -Expect 3 `
            -CliArgs @('--input-format', 'jsonl', '--quality', '--rules', $qualityRules, '--json', 'missing-private.jsonl') `
            -Validate { param($r)
                $o = $r.StdOut | ConvertFrom-Json
                $r.StdErr -eq '' -and $o.command -ceq 'quality' -and $o.error.code -ceq 'invalid_rules' -and
                    $null -eq $o.result -and $r.StdOut -notmatch 'private'
            }
    } finally {
        Remove-Item -LiteralPath $qualityRules -Force
    }

    Invoke-Case -Name '按基准逐行比较，坏行后继续' -Exe $Jsoncheck -Expect 3 `
        -CliArgs @('--baseline', $jsonObject, '--pointer', '/ok', '--input-format', 'jsonl', '--json', '-') `
        -RequiresPath $jsonObject `
        -StdIn @('{"ok":true}', '{', '{"ok":false}') `
        -Validate { param($r)
            $rows = @($r.StdOut.TrimEnd() -split "\r?\n" | ForEach-Object { $_ | ConvertFrom-Json })
            $rows.Count -eq 3 -and $rows[0].command -ceq 'baseline' -and $rows[0].result.equal -and
                $rows[1].error.code -ceq 'invalid_json' -and $rows[2].record_line -eq 3 -and $rows[2].ok
        }

    Invoke-Case -Name 'diff --structure 子树相同' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('diff', $jsonObject, $jsonCompact, '--structure', '--pointer', '/ok', '-q') `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut.TrimEnd() -ceq 'equal' }

    Invoke-Case -Name 'diff --structure 缺失数组' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('diff', $jsonObject, $jsonCompact, '--structure', '--json') `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.command -ceq 'diff' -and $o.ok -eq $false -and $o.error.code -ceq 'structure_mismatch' -and
                $o.result.equal -eq $false -and $o.result.changes.Count -eq 1 -and
                $o.result.changes[0].pointer -ceq '/tags' -and $o.result.changes[0].kind -ceq 'missing' -and
                $o.result.changes[0].before_type -ceq 'array' -and $null -eq $o.result.changes[0].after_type
        }

    Invoke-Case -Name '非法 JSON（结果为否）' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @($jsonInvalid) `
        -RequiresPath $jsonInvalid `
        -Validate { param($r) $r.StdOut -match 'invalid' }

    Invoke-Case -Name 'Unicode 键值' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @($jsonUnicode) `
        -RequiresPath $jsonUnicode `
        -Validate { param($r) $r.StdOut -match 'valid' }

    Invoke-Case -Name '--pretty 只读美化' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--pretty', $jsonCompact) `
        -RequiresPath $jsonCompact `
        -Validate { param($r)
            $r.StdOut -match '"name": "xutils"' -and $r.StdOut -notmatch 'valid' -and $r.StdOut -notmatch "`r"
        }

    Invoke-Case -Name '--duplicate-keys 发现重复' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--duplicate-keys', $jsonDup) `
        -RequiresPath $jsonDup `
        -Validate { param($r) $r.StdOut -match 'invalid' -and $r.StdOut -match 'duplicate object key' }

    Invoke-Case -Name '--duplicate-keys 无重复' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--duplicate-keys', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut -match 'valid' }

    Invoke-Case -Name '两份合法 JSON' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @($jsonObject, $jsonUnicode) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            ($r.StdOut -split "`n" | Where-Object { $_.Trim() -ne '' }).Count -eq 2 -and
                $r.StdOut -match 'valid' -and $r.StdOut -notmatch '(?m)^invalid'
        }

    Invoke-Case -Name '一份非法最终 1' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @($jsonObject, $jsonInvalid) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $r.StdOut -match 'valid' -and $r.StdOut -match 'invalid'
        }

    Invoke-Case -Name '文件不存在' -Exe $Jsoncheck -Expect 4 `
        -CliArgs @('no-such-jsoncheck-file.json')

    Invoke-Case -Name '未知 flag（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--no-such-flag')

    Invoke-Case -Name '--get JSON Pointer' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--get', '/a/b', '-') `
        -StdIn @('{"a":{"b":1}}') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '1' }

    Invoke-Case -Name '--get 引用重复成员失败' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--json', '--get', '/a', $jsonDup) `
        -RequiresPath $jsonDup `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $names = @($o.result.PSObject.Properties.Name)
            $o.ok -eq $false -and $o.version -eq '0.15.1' -and $o.error.code -eq 'ambiguous_pointer' -and
                $o.result.valid -eq $false -and $null -eq $o.result.line -and $null -eq $o.result.column -and
                $names -notcontains 'get' -and $o.result.message -match 'not unique' -and
                $o.result.message -notmatch '"a":'
        }

    Invoke-Case -Name '--get 未引用的重复键仍成功' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--get', '/ok', '-') `
        -StdIn @('{"a":1,"a":2,"ok":3}') `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '3' }

    Invoke-Case -Name '--get 空 pointer 不拒绝内部重复键' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--get', '', $jsonDup) `
        -RequiresPath $jsonDup `
        -UseArgumentList `
        -Validate { param($r) $r.StdOut.TrimEnd() -eq '{"a":1,"a":2}' }

    Invoke-Case -Name '--expect-type 根类型相符' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--expect-type', 'object', '--json', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.15.1' -and $o.result.valid -eq $true -and
                $o.result.root_kind -eq 'object' -and $o.result.expected_type -eq 'object' -and
                $null -eq $o.error
        }

    Invoke-Case -Name '--expect-type 根类型不符' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--expect-type', 'array', $jsonObject) `
        -RequiresPath $jsonObject `
        -Validate { param($r)
            $r.StdOut -match 'invalid' -and $r.StdOut -match "expected root type 'array', found 'object'" -and
                $r.StdOut -notmatch 'line='
        }

    $sortedPretty = "{`n  `"a`": [`n    {`n      `"x`": 2,`n      `"y`": 1`n    },`n    2,`n    1`n  ],`n  `"b`": 1,`n  `"b`": 3`n}`n"
    Invoke-Case -Name '--pretty --sort-keys 人类轨' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--pretty', '--sort-keys', '-') `
        -StdIn @('{"b":1,"a":[{"y":1,"x":2},2,1],"b":3}') `
        -Validate { param($r) $r.StdOut -ceq $sortedPretty.TrimEnd("`n") }

    Invoke-Case -Name '--pretty --sort-keys --json 同源' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--json', '--pretty', '--sort-keys', '-') `
        -StdIn @('{"b":1,"a":[{"y":1,"x":2},2,1],"b":3}') `
        -Validate { param($r)
            $o = $r.StdOut | ConvertFrom-Json
            $o.ok -eq $true -and $o.version -eq '0.15.1' -and $o.result.pretty -ceq $sortedPretty
        }

    Invoke-Case -Name '--sort-keys 缺 --pretty（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--sort-keys', 'no-such-jsoncheck-file.json') `
        -Validate { param($r) $r.StdErr -match '--sort-keys requires --pretty' }

    Invoke-Case -Name '--pretty --sort-keys 多文件（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--pretty', '--sort-keys', $jsonObject, $jsonUnicode) `
        -RequiresPath $jsonObject `
        -Validate { param($r) $r.StdOut -eq '' }

    Invoke-Case -Name '--input-format jsonl 好坏记录' -Exe $Jsoncheck -Expect 1 `
        -CliArgs @('--input-format', 'jsonl', '--json', '-') `
        -StdIn @('{"ok":true}', '{]') `
        -Validate { param($r)
            $rows = @($r.StdOut -split "`n" | Where-Object { $_.Trim() -ne '' })
            $rows.Count -eq 2 -and
                (($rows[0] | ConvertFrom-Json).result.record_line -eq 1) -and
                (($rows[0] | ConvertFrom-Json).result.valid -eq $true) -and
                (($rows[1] | ConvertFrom-Json).ok -eq $false) -and
                (($rows[1] | ConvertFrom-Json).error.code -eq 'invalid_json') -and
                (($rows[1] | ConvertFrom-Json).result.record_line -eq 2)
        }

    Invoke-Case -Name '--input-format jsonl --get' -Exe $Jsoncheck -Expect 0 `
        -CliArgs @('--input-format', 'jsonl', '--get', '/ok', '-') `
        -StdIn @('{"ok":1}', '{"ok":2}') `
        -Validate { param($r) ($r.StdOut -replace "`r", '').TrimEnd("`n") -eq "1`n2" }

    Invoke-Case -Name '--input-format jsonl 与 --pretty（用法错误）' -Exe $Jsoncheck -Expect 2 `
        -CliArgs @('--input-format', 'jsonl', '--pretty', 'no-such-jsoncheck-file.json') `
        -Validate { param($r) $r.StdErr -match 'jsonl' -and $r.StdOut -eq '' }
}

# 将工具段的提前 exit 传回公开入口；用例断言与退出契约保持不变。
$SmokeCaseCompleted = $true
