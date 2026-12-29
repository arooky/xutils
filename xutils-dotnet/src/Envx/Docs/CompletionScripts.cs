namespace Envx;

/// <summary>离线静态补全；不调用envx，不读取配置正文，不输出环境变量值。</summary>
internal static class CompletionScripts
{
    internal static string For(string shell) => (shell switch
    {
        "bash" => Bash,
        "zsh" => Zsh,
        "pwsh" => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell)),
    }).ReplaceLineEndings("\n");

    private const string Bash = """
        # envx bash补全；source此文件后使用，不修改profile。
        _envx_complete() {
            COMPREPLY=()
            local cur="${COMP_WORDS[COMP_CWORD]}" word pending='' source='' artifact=0 filemode=0 literal=0 hasname=0 queried=0 check=0 split=0 reveal=0
            local flags='--json --quiet -q --verbose -v --no-color --split --reveal --check --non-empty --names-from --target --file --completion --man --help -h --version -V'
            for word in "${COMP_WORDS[@]:1:COMP_CWORD-1}"; do
                if [[ -n "$pending" ]]; then
                    # Bash默认COMP_WORDBREAKS会把--target=value拆成三个词。
                    [[ "$word" == = ]] && continue
                    if [[ "$pending" == --target && "$word" != process ]]; then filemode=1; fi
                    pending=''; continue
                fi
                if (( literal )); then hasname=1; continue; fi
                case "$word" in
                    --) literal=1 ;;
                    --target) source=target; queried=1; pending=--target ;;
                    --completion) artifact=1; pending=--completion ;;
                    --completion=*|--man) artifact=1 ;;
                    --names-from) source=names; queried=1; filemode=1; pending=--names-from ;;
                    --names-from=*) source=names; queried=1; filemode=1 ;;
                    --file) source=file; queried=1; filemode=1; pending=--file ;;
                    --file=*) source=file; queried=1; filemode=1 ;;
                    --target=*) source=target; queried=1; [[ "$word" == --target=process ]] || filemode=1 ;;
                    --json) queried=1 ;;
                    --split) queried=1; split=1 ;;
                    --reveal) queried=1; reveal=1 ;;
                    --check) queried=1; check=1 ;;
                    --non-empty) queried=1 ;;
                    -*) ;;
                    *) hasname=1; queried=1 ;;
                esac
            done
            case "$pending" in
                --target) COMPREPLY=( $(compgen -W 'process user machine' -- "$cur") ); return ;;
                --completion) COMPREPLY=( $(compgen -W 'bash zsh pwsh' -- "$cur") ); return ;;
                --file|--names-from) mapfile -t COMPREPLY < <(compgen -f -- "$cur"); return ;;
            esac
            if (( ! literal )); then case "$cur" in
                --target=*)
                    local value="${cur#*=}" item
                    while IFS= read -r item; do COMPREPLY+=("--target=$item"); done < <(compgen -W 'process user machine' -- "$value")
                    return ;;
                --completion=*)
                    local value="${cur#*=}" item
                    while IFS= read -r item; do COMPREPLY+=("--completion=$item"); done < <(compgen -W 'bash zsh pwsh' -- "$value")
                    return ;;
            esac; fi
            if (( artifact )); then COMPREPLY=( $(compgen -W '--help -h' -- "$cur") ); return; fi
            if (( ! literal )) && [[ "$cur" == -* ]]; then
                local flag; local -a available=()
                for flag in $flags; do
                    [[ "$source" == file && "$flag" == --target || "$source" == target && "$flag" == --file ]] && continue
                    [[ "$flag" == --names-from && ( "$check" == 0 || -n "$source" || "$hasname" == 1 ) ]] && continue
                    [[ "$source" == names && ( "$flag" == --file || "$flag" == --target || "$flag" == --split ) ]] && continue
                    (( queried )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                    (( check )) && [[ "$flag" == --split ]] && continue
                    (( ! check )) && [[ "$flag" == --non-empty ]] && continue
                    [[ "$flag" == --reveal && ( "$source" == names || "$check" == 1 || "$split" == 1 || "$hasname" == 1 || "$reveal" == 1 ) ]] && continue
                    (( reveal )) && [[ "$flag" == --check || "$flag" == --split ]] && continue
                    (( split )) && [[ "$flag" == --check ]] && continue
                    available+=("$flag")
                done
                COMPREPLY=( $(compgen -W "${available[*]}" -- "$cur") ); return
            fi
            if (( reveal || filemode || (hasname && ! check) )); then return; fi
            mapfile -t COMPREPLY < <(compgen -e -- "$cur")
        }
        complete -o filenames -F _envx_complete envx
        """;

    private const string Zsh = """
        # envx zsh补全；在compinit后source此文件。
        _envx() {
            local cur="${words[CURRENT]}" word pending='' source='' artifact=0 filemode=0 literal=0 hasname=0 queried=0 check=0 split=0 reveal=0
            local -a flags
            flags=(--json --quiet -q --verbose -v --no-color --split --reveal --check --non-empty --names-from --target --file --completion --man --help -h --version -V)
            for word in "${words[@]:1:$((CURRENT-2))}"; do
                if [[ -n "$pending" ]]; then
                    if [[ "$pending" == --target && "$word" != process ]]; then filemode=1; fi
                    pending=''; continue
                fi
                if (( literal )); then hasname=1; continue; fi
                case "$word" in
                    --) literal=1 ;;
                    --target) source=target; queried=1; pending=--target ;;
                    --completion) artifact=1; pending=--completion ;;
                    --completion=*|--man) artifact=1 ;;
                    --names-from) source=names; queried=1; filemode=1; pending=--names-from ;;
                    --names-from=*) source=names; queried=1; filemode=1 ;;
                    --file) source=file; queried=1; filemode=1; pending=--file ;;
                    --file=*) source=file; queried=1; filemode=1 ;;
                    --target=*) source=target; queried=1; [[ "$word" == --target=process ]] || filemode=1 ;;
                    --json) queried=1 ;;
                    --split) queried=1; split=1 ;;
                    --reveal) queried=1; reveal=1 ;;
                    --check) queried=1; check=1 ;;
                    --non-empty) queried=1 ;;
                    -*) ;;
                    *) hasname=1; queried=1 ;;
                esac
            done
            case "$pending" in
                --target) compadd -- process user machine; return ;;
                --completion) compadd -- bash zsh pwsh; return ;;
                --file|--names-from) _files; return ;;
            esac
            if (( ! literal )); then case "$cur" in
                --target=*) compset -P '*='; compadd -- process user machine; return ;;
                --completion=*) compset -P '*='; compadd -- bash zsh pwsh; return ;;
            esac; fi
            if (( artifact )); then compadd -- --help -h; return; fi
            if (( ! literal )) && [[ "$cur" == -* ]]; then
                local flag; local -a available
                for flag in $flags; do
                    [[ "$source" == file && "$flag" == --target || "$source" == target && "$flag" == --file ]] && continue
                    [[ "$flag" == --names-from && ( "$check" == 0 || -n "$source" || "$hasname" == 1 ) ]] && continue
                    [[ "$source" == names && ( "$flag" == --file || "$flag" == --target || "$flag" == --split ) ]] && continue
                    (( queried )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                    (( check )) && [[ "$flag" == --split ]] && continue
                    (( ! check )) && [[ "$flag" == --non-empty ]] && continue
                    [[ "$flag" == --reveal && ( "$source" == names || "$check" == 1 || "$split" == 1 || "$hasname" == 1 || "$reveal" == 1 ) ]] && continue
                    (( reveal )) && [[ "$flag" == --check || "$flag" == --split ]] && continue
                    (( split )) && [[ "$flag" == --check ]] && continue
                    available+=("$flag")
                done
                compadd -- $available; return
            fi
            if (( reveal || filemode || (hasname && ! check) )); then return; fi
            # parameters关联表只给类型；不让用户的extra-verbose样式展开变量值。
            compadd -- "${(@k)parameters[(R)*export*]}"
        }
        compdef _envx envx
        """;

    private const string Pwsh = """
        # envx PowerShell补全；仅在当前会话点源，不写profile。
        Register-ArgumentCompleter -Native -CommandName envx -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)
            $elements = @($commandAst.CommandElements | Select-Object -Skip 1)
            if ($wordToComplete -and $elements.Count -gt 0 -and $elements[-1].Extent.EndOffset -eq $cursorPosition) { $elements = @($elements | Select-Object -SkipLast 1) }
            $tokens = @($elements | ForEach-Object {
                if ($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $_.Value } else { $_.Extent.Text }
            })
            $pending=''; $source=''; $artifact=$false; $filemode=$false; $literal=$false; $hasname=$false; $queried=$false; $check=$false; $split=$false; $reveal=$false
            foreach ($token in $tokens) {
                if ($pending) {
                    if ($pending -eq '--target' -and $token -ne 'process') { $filemode=$true }
                    $pending=''; continue
                }
                if ($literal) { $hasname=$true; continue }
                switch -Wildcard ($token) {
                    '--' { $literal=$true }
                    '--target' { $source='target'; $queried=$true; $pending='--target' }
                    '--completion' { $artifact=$true; $pending='--completion' }
                    '--completion=*' { $artifact=$true }
                    '--man' { $artifact=$true }
                    '--names-from' { $source='names'; $queried=$true; $filemode=$true; $pending='--names-from' }
                    '--names-from=*' { $source='names'; $queried=$true; $filemode=$true }
                    '--file' { $source='file'; $queried=$true; $filemode=$true; $pending='--file' }
                    '--file=*' { $source='file'; $queried=$true; $filemode=$true }
                    '--target=*' { $source='target'; $queried=$true; if ($token -ne '--target=process') { $filemode=$true } }
                    '--json' { $queried=$true }
                    '--split' { $queried=$true; $split=$true }
                    '--reveal' { $queried=$true; $reveal=$true }
                    '--check' { $queried=$true; $check=$true }
                    '--non-empty' { $queried=$true }
                    default { if (!$token.StartsWith('-')) { $hasname=$true; $queried=$true } }
                }
            }
            $flags = @('--json','--quiet','-q','--verbose','-v','--no-color','--split','--reveal','--check','--non-empty','--names-from','--target','--file','--completion','--man','--help','-h','--version','-V')
            $values = if ($pending -eq '--target') { @('process','user','machine') } elseif ($pending -eq '--completion') { @('bash','zsh','pwsh') } else { $null }
            if ($pending -in @('--file','--names-from')) {
                [System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete)
                return
            }
            $prefix = ''
            if (!$literal -and $wordToComplete -like '--target=*') { $values=@('process','user','machine'); $prefix='--target=' }
            if (!$literal -and $wordToComplete -like '--completion=*') { $values=@('bash','zsh','pwsh'); $prefix='--completion=' }
            if ($null -eq $values) {
                if ($artifact) { $values=@('--help','-h') }
                elseif (!$literal -and $wordToComplete.StartsWith('-')) {
                    $values=@($flags | Where-Object {
                        !($source -eq 'file' -and $_ -eq '--target') -and !($source -eq 'target' -and $_ -eq '--file') -and
                        !($_ -eq '--names-from' -and (!$check -or $source -or $hasname)) -and
                        !($source -eq 'names' -and $_ -in @('--file','--target','--split')) -and
                        !($_ -eq '--reveal' -and ($reveal -or $check -or $split -or $hasname -or $source -eq 'names')) -and
                        !($reveal -and $_ -in @('--check','--split')) -and
                        !($check -and $_ -eq '--split') -and !(!$check -and $_ -eq '--non-empty') -and
                        !($split -and $_ -eq '--check') -and !($queried -and $_ -in @('--completion','--man'))
                    })
                }
                elseif (!$reveal -and !$filemode -and (!$hasname -or $check)) {
                    # 只使用键集合，不打印变量值；配置文件模式不误建议进程变量。
                    foreach ($name in [Environment]::GetEnvironmentVariables().Keys) {
                        if ($name.StartsWith($wordToComplete,[StringComparison]::OrdinalIgnoreCase)) {
                            $quoted="'"+$name.Replace("'","''")+"'"
                            [System.Management.Automation.CompletionResult]::new($quoted,$name,'ParameterValue',$name)
                        }
                    }
                    return
                }
                else { $values=@('--help','-h') }
            }
            foreach ($value in $values) {
                $candidate=$prefix+$value
                if ($candidate.StartsWith($wordToComplete,[StringComparison]::Ordinal)) {
                    [System.Management.Automation.CompletionResult]::new($candidate,$candidate,'ParameterValue',$candidate)
                }
            }
        }
        """;
}
