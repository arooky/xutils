namespace Linex;

/// <summary>
/// bash / zsh / pwsh 的静态补全脚本（设计文档 §2.5）。
/// 每条路径候选都引用。PowerShell 用单引号，覆盖分号、$、反引号、括号、空格和单引号。
/// 数值和扩展名的选项值位置不补路径。不修改 profile。
/// </summary>
internal static class CompletionScripts
{
    internal const string ShellBash = "bash";
    internal const string ShellZsh = "zsh";
    internal const string ShellPwsh = "pwsh";

    internal static string For(string shell) => shell switch
    {
        ShellBash => ArtifactText.Normalize(Bash),
        ShellZsh => ArtifactText.Normalize(Zsh),
        ShellPwsh => ArtifactText.Normalize(Pwsh),
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "unsupported completion shell"),
    };

    private const string Bash = """
        # linex bash 补全（由 `linex completion bash` 生成；假定 linex 在 PATH 中）
        # 在当前进程 source 本文件。本工具不修改 shell profile。
        # 每条路径候选都用单引号引用。名为 man / completion 或以 - 开头的路径写成 ./名称。
        _linex_quote()
        {
            local s="$1"
            s=${s//\'/\'\\\'\'}
            printf "'%s'" "$s"
        }

        _linex_complete()
        {
            local cur="" prev=""
            COMPREPLY=()
            if [ "${COMP_CWORD-0}" -ge 0 ]; then
                cur="${COMP_WORDS[COMP_CWORD]-}"
            fi
            if [ "${COMP_CWORD-0}" -gt 0 ]; then
                prev="${COMP_WORDS[COMP_CWORD-1]-}"
            fi

            case "$cur" in
                --longer-than=*|--extensions=*|-e=*)
                    return 0
                    ;;
            esac
            case "$prev" in
                --longer-than|--extensions|-e)
                    return 0
                    ;;
            esac

            local -a scan_flags=(
                --json --quiet -q --verbose -v --no-color --help -h --version -V
                --extensions -e --longer-than --histogram --text-metrics
            )
            local -a artifact_flags=(
                --quiet -q --verbose -v --no-color --help -h --version -V
            )
            local -a shells=(bash zsh pwsh)
            local cmd="" after_dd=0 skip=0 shell_seen=0 i=0 word=""

            for ((i = 1; i < ${COMP_CWORD-0}; i++)); do
                if [ "$skip" -eq 1 ]; then
                    skip=0
                    continue
                fi
                word="${COMP_WORDS[i]-}"
                if [ "$word" = "--" ]; then
                    after_dd=1
                    cmd="scan"
                    continue
                fi
                case "$word" in
                    --longer-than|--extensions|-e)
                        skip=1
                        ;;
                    --longer-than=*|--extensions=*|-e=*)
                        ;;
                    -*)
                        ;;
                    *)
                        if [ "$after_dd" -eq 1 ]; then
                            cmd="scan"
                        elif [ -z "$cmd" ]; then
                            case "$word" in
                                completion|man) cmd="$word" ;;
                                *) cmd="scan" ;;
                            esac
                        fi
                        if [ "$cmd" = "completion" ]; then
                            case "$word" in
                                bash|zsh|pwsh) shell_seen=1 ;;
                            esac
                        fi
                        ;;
                esac
            done

            local item quoted
            if [ "$cmd" = "completion" ]; then
                if [[ "$cur" == -* ]]; then
                    for item in "${artifact_flags[@]}"; do
                        if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                            COMPREPLY+=("$item")
                        fi
                    done
                elif [ "$shell_seen" -eq 0 ]; then
                    for item in "${shells[@]}"; do
                        if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                            COMPREPLY+=("$item")
                        fi
                    done
                fi
                return 0
            fi
            if [ "$cmd" = "man" ]; then
                if [[ "$cur" == -* ]]; then
                    for item in "${artifact_flags[@]}"; do
                        if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                            COMPREPLY+=("$item")
                        fi
                    done
                fi
                return 0
            fi
            if [[ "$cur" == -* ]]; then
                for item in "${scan_flags[@]}"; do
                    if [[ "$item" == "$cur"* ]]; then
                        COMPREPLY+=("$item")
                    fi
                done
                return 0
            fi
            if [ -z "$cmd" ] && [ "$after_dd" -eq 0 ]; then
                for item in completion man; do
                    if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                        COMPREPLY+=("$item")
                    fi
                done
            fi

            local f base show
            while IFS= read -r f; do
                [ -n "$f" ] || continue
                base="${f##*/}"
                show="$f"
                if [[ "$f" != */* ]]; then
                    if [[ "$base" == "man" || "$base" == "completion" || "$base" == -* ]]; then
                        show="./$base"
                    fi
                fi
                quoted=$(_linex_quote "$show")
                COMPREPLY+=("$quoted")
            done < <(compgen -f -- "$cur" | LC_ALL=C sort)
            return 0
        }
        complete -F _linex_complete linex
        """;

    private const string Zsh = """
        # linex zsh 补全（由 `linex completion zsh` 生成；假定 linex 在 PATH 中）
        # 在 compinit 之后 source 本文件。本工具不修改 shell profile。
        # _linex_collect 填充 reply；_linex 再交给 compadd。路径一律 ${(qq)} 单引号。
        _linex_collect()
        {
            reply=()
            local cur="" prev=""
            if (( CURRENT >= 1 )); then
                cur="${words[CURRENT]-}"
            fi
            if (( CURRENT > 1 )); then
                prev="${words[CURRENT-1]-}"
            fi

            case "$cur" in
                (--longer-than=*|--extensions=*|-e=*) return 0 ;;
            esac
            case "$prev" in
                (--longer-than|--extensions|-e) return 0 ;;
            esac

            local -a scan_flags artifact_flags shells
            scan_flags=(
                --json --quiet -q --verbose -v --no-color --help -h --version -V
                --extensions -e --longer-than --histogram --text-metrics
            )
            artifact_flags=(--quiet -q --verbose -v --no-color --help -h --version -V)
            shells=(bash zsh pwsh)

            local cmd="" after_dd=0 skip=0 shell_seen=0 i=2 word=""
            while (( i < CURRENT )); do
                if (( skip )); then
                    skip=0
                    i=$(( i + 1 ))
                    continue
                fi
                word="${words[i]-}"
                if [[ "$word" == "--" ]]; then
                    after_dd=1
                    cmd="scan"
                    i=$(( i + 1 ))
                    continue
                fi
                case "$word" in
                    (--longer-than|--extensions|-e) skip=1 ;;
                    (--longer-than=*|--extensions=*|-e=*) ;;
                    (-*) ;;
                    (*)
                        if (( after_dd )); then
                            cmd="scan"
                        elif [[ -z "$cmd" ]]; then
                            case "$word" in
                                (completion|man) cmd="$word" ;;
                                (*) cmd="scan" ;;
                            esac
                        fi
                        if [[ "$cmd" == "completion" ]]; then
                            case "$word" in
                                (bash|zsh|pwsh) shell_seen=1 ;;
                            esac
                        fi
                        ;;
                esac
                i=$(( i + 1 ))
            done

            local item
            if [[ "$cmd" == "completion" ]]; then
                if [[ "$cur" == -* ]]; then
                    for item in "${artifact_flags[@]}"; do
                        if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                            reply+=("$item")
                        fi
                    done
                elif (( ! shell_seen )); then
                    for item in "${shells[@]}"; do
                        if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                            reply+=("$item")
                        fi
                    done
                fi
                return 0
            fi
            if [[ "$cmd" == "man" ]]; then
                if [[ "$cur" == -* ]]; then
                    for item in "${artifact_flags[@]}"; do
                        if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                            reply+=("$item")
                        fi
                    done
                fi
                return 0
            fi
            if [[ "$cur" == -* ]]; then
                for item in "${scan_flags[@]}"; do
                    if [[ "$item" == "$cur"* ]]; then
                        reply+=("$item")
                    fi
                done
                return 0
            fi
            if [[ -z "$cmd" && "$after_dd" -eq 0 ]]; then
                for item in completion man; do
                    if [[ -z "$cur" || "$item" == "$cur"* ]]; then
                        reply+=("$item")
                    fi
                done
            fi

            local search_dir="." leaf="$cur" entry base show
            if [[ "$cur" == */* ]]; then
                search_dir="${cur%/*}"
                [[ -z "$search_dir" ]] && search_dir="/"
                leaf="${cur##*/}"
            fi
            local -a names=()
            for entry in "$search_dir"/*(N) "$search_dir"/.*(N); do
                base="${entry:t}"
                [[ "$base" == "." || "$base" == ".." ]] && continue
                [[ -n "$leaf" && "$base" != "$leaf"* ]] && continue
                names+=("$base")
            done
            names=(${(ou)names})
            for base in "${names[@]}"; do
                if [[ "$cur" == */* ]]; then
                    show="${search_dir%/}/$base"
                else
                    show="$base"
                    if [[ "$base" == man || "$base" == completion || "$base" == -* ]]; then
                        show="./$base"
                    fi
                fi
                reply+=("${(qq)show}")
            done
            return 0
        }

        _linex()
        {
            local -a reply
            _linex_collect
            local item
            for item in "${reply[@]}"; do
                compadd -Q -U -- "$item"
            done
        }
        compdef _linex linex
        """;

    private const string Pwsh = """
        # linex PowerShell 补全（由 `linex completion pwsh` 生成；面向 PowerShell 7+，假定 linex 在 PATH 中）
        # 在当前进程点源本文件。本工具不修改 $PROFILE。
        # 每条路径候选都放进单引号。分号、$、反引号、括号、空格按字面保留；内部单引号写成 ''。
        # linex.exe 也要登记：命令能解析到应用程序时，PowerShell 用带扩展名的名字查找补全。
        Register-ArgumentCompleter -Native -CommandName 'linex','linex.exe' -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)

            # 回调里不能再定义 function 或嵌套脚本块，否则 PowerShell 丢掉结果并退回路径补全。
            $scanFlags = @(
                '--json','--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V',
                '--extensions','-e','--longer-than','--histogram','--text-metrics'
            )
            $artifactFlags = @('--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V')
            $shells = @('bash','zsh','pwsh')
            $results = New-Object System.Collections.Generic.List[System.Management.Automation.CompletionResult]

            $texts = @($commandAst.CommandElements | ForEach-Object { $_.Extent.Text } | Select-Object -Skip 1)
            $current = [string]$wordToComplete
            if ($current.Length -ge 2 -and (($current.StartsWith("'") -and $current.EndsWith("'")) -or ($current.StartsWith('"') -and $current.EndsWith('"')))) {
                $current = $current.Substring(1, $current.Length - 2).Replace("''", "'")
            }
            if ($texts.Count -gt 0) {
                $lastRaw = [string]$texts[-1]
                $last = $lastRaw
                if ($last.Length -ge 2 -and (($last.StartsWith("'") -and $last.EndsWith("'")) -or ($last.StartsWith('"') -and $last.EndsWith('"')))) {
                    $last = $last.Substring(1, $last.Length - 2).Replace("''", "'")
                }
                if ($lastRaw -eq $wordToComplete -or $last -eq $current) {
                    if (-not [string]::IsNullOrEmpty([string]$wordToComplete) -or $lastRaw -eq '') {
                        if ($texts.Count -le 1) { $texts = @() }
                        else { $texts = @($texts | Select-Object -SkipLast 1) }
                    }
                }
            }

            if ($current -like '--longer-than=*' -or $current -like '--extensions=*' -or $current -like '-e=*') { return }
            $prev = $null
            if ($texts.Count -gt 0) {
                $prev = [string]$texts[-1]
                if ($prev.Length -ge 2 -and (($prev.StartsWith("'") -and $prev.EndsWith("'")) -or ($prev.StartsWith('"') -and $prev.EndsWith('"')))) {
                    $prev = $prev.Substring(1, $prev.Length - 2).Replace("''", "'")
                }
            }
            if ($prev -eq '--longer-than' -or $prev -eq '--extensions' -or $prev -eq '-e') {
                # 空词且没有任何输出时，PowerShell 会退回路径补全。这里不给路径。
                if ([string]::IsNullOrEmpty($current)) {
                    Write-Output ([System.Management.Automation.CompletionResult]::new("''", 'value', 'ParameterValue', 'value'))
                    Write-Output ([System.Management.Automation.CompletionResult]::new('""', 'value', 'ParameterValue', 'value'))
                }
                return
            }

            $cmd = ''
            $afterDd = $false
            $skip = $false
            $shellSeen = $false
            foreach ($token in $texts) {
                $raw = [string]$token
                if ($raw.Length -ge 2 -and (($raw.StartsWith("'") -and $raw.EndsWith("'")) -or ($raw.StartsWith('"') -and $raw.EndsWith('"')))) {
                    $raw = $raw.Substring(1, $raw.Length - 2).Replace("''", "'")
                }
                if ($skip) { $skip = $false; continue }
                if ($raw -eq '--') { $afterDd = $true; $cmd = 'scan'; continue }
                if ($raw -like '--longer-than=*' -or $raw -like '--extensions=*' -or $raw -like '-e=*') { continue }
                if ($raw -eq '--longer-than' -or $raw -eq '--extensions' -or $raw -eq '-e') { $skip = $true; continue }
                if ($raw.StartsWith('-') -and $raw -ne '-') { continue }
                if ($afterDd) { $cmd = 'scan' }
                elseif ([string]::IsNullOrEmpty($cmd)) {
                    if ($raw -eq 'completion' -or $raw -eq 'man') { $cmd = $raw } else { $cmd = 'scan' }
                }
                if ($cmd -eq 'completion' -and ($raw -eq 'bash' -or $raw -eq 'zsh' -or $raw -eq 'pwsh')) { $shellSeen = $true }
            }

            if ($cmd -eq 'completion' -or $cmd -eq 'man') {
                $flags = $null
                if ($current.StartsWith('-')) { $flags = $artifactFlags }
                elseif ($cmd -eq 'completion' -and -not $shellSeen) { $flags = $shells }
                if ($null -ne $flags) {
                    foreach ($flag in $flags) {
                        if ([string]::IsNullOrEmpty($current) -or $flag.StartsWith($current, [System.StringComparison]::Ordinal)) {
                            $results.Add([System.Management.Automation.CompletionResult]::new($flag, $flag, 'ParameterValue', $flag))
                        }
                    }
                }
                if ($results.Count -eq 0 -and [string]::IsNullOrEmpty($current)) {
                    Write-Output ([System.Management.Automation.CompletionResult]::new("''", 'value', 'ParameterValue', 'value'))
                    Write-Output ([System.Management.Automation.CompletionResult]::new('""', 'value', 'ParameterValue', 'value'))
                }
                else {
                    foreach ($item in $results) { Write-Output $item }
                }
                return
            }
            if ($current.StartsWith('-')) {
                foreach ($flag in $scanFlags) {
                    if ($flag.StartsWith($current, [System.StringComparison]::Ordinal)) {
                        $results.Add([System.Management.Automation.CompletionResult]::new($flag, $flag, 'ParameterValue', $flag))
                    }
                }
                foreach ($item in $results) { Write-Output $item }
                return
            }

            if ([string]::IsNullOrEmpty($cmd) -and -not $afterDd) {
                foreach ($name in @('completion','man')) {
                    if ([string]::IsNullOrEmpty($current) -or $name.StartsWith($current, [System.StringComparison]::Ordinal)) {
                        $results.Add([System.Management.Automation.CompletionResult]::new($name, $name, 'ParameterValue', $name))
                    }
                }
            }

            $prefix = $current
            $dir = '.'
            $leaf = $prefix
            $lastSep = [Math]::Max($prefix.LastIndexOf('\'), $prefix.LastIndexOf('/'))
            if ($lastSep -ge 0) {
                $dir = $prefix.Substring(0, $lastSep)
                if ([string]::IsNullOrEmpty($dir)) { $dir = [string]$prefix[$lastSep] }
                $leaf = $prefix.Substring($lastSep + 1)
            }
            $names = New-Object System.Collections.Generic.List[string]
            foreach ($item in @(Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue)) { $names.Add($item.Name) }
            $names.Sort([System.StringComparer]::Ordinal)
            foreach ($name in $names) {
                if ($leaf -and -not $name.StartsWith($leaf, [System.StringComparison]::Ordinal)) { continue }
                if ($lastSep -ge 0) { $shown = $prefix.Substring(0, $lastSep + 1) + $name }
                else {
                    $shown = $name
                    if ($name -eq 'man' -or $name -eq 'completion' -or $name.StartsWith('-')) { $shown = './' + $name }
                }
                $insert = "'" + ($shown.Replace("'", "''").Replace([string][char]0x2018, ([string][char]0x2018 + [char]0x2018)).Replace([string][char]0x2019, ([string][char]0x2019 + [char]0x2019))) + "'"
                $results.Add([System.Management.Automation.CompletionResult]::new($insert, $shown, 'ParameterValue', $shown))
            }
            foreach ($item in $results) { Write-Output $item }
        }
        """;
}
