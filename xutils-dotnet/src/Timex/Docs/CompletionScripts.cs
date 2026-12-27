namespace Timex;

/// <summary>离线补全，不运行候选；物理--之后不再建议timex选项。</summary>
internal static class CompletionScripts
{
    internal static string For(string shell) => (shell switch
    {
        "bash" => Bash, "zsh" => Zsh, "pwsh" => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell)),
    }).ReplaceLineEndings("\n");

    private const string Bash = """
        # timex bash补全；source此文件，仅注册当前会话。
        _timex_complete() {
            COMPREPLY=()
            local cur="${COMP_WORDS[COMP_CWORD]}" word pending='' after=0 children=0 artifact=0 runs=0 sampling=0 isolated=0
            local flags='--runs --warmup --timeout --resources --exclude-failures --discard-child-output --child-output-dir --min-time --max-runs --json --quiet -q --verbose -v --no-color --completion --man --help -h --version -V --'
            for word in "${COMP_WORDS[@]:1:COMP_CWORD-1}"; do
                if (( after )); then ((children+=1)); continue; fi
                if [[ -n "$pending" ]]; then [[ "$word" == = ]] && continue; pending=''; continue; fi
                case "$word" in
                    --) after=1; children=0 ;;
                    --completion) artifact=1; pending=--completion ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --runs) runs=1; pending=--runs ;;
                    --runs=*) runs=1 ;;
                    --min-time|--max-runs) sampling=1; pending="$word" ;;
                    --min-time=*|--max-runs=*) sampling=1 ;;
                    --child-output-dir) isolated=1; pending="$word" ;;
                    --child-output-dir=*|--discard-child-output) isolated=1 ;;
                    --warmup|--timeout) pending="$word" ;;
                    --warmup=*|--timeout=*|-*) ;;
                    *) ((children+=1)) ;;
                esac
            done
            if (( ! after )); then
                (( children )) && return 0
                case "$pending" in
                    --child-output-dir) mapfile -t COMPREPLY < <(compgen -d -- "$cur"); return ;;
                    --completion) COMPREPLY=( $(compgen -W 'bash zsh pwsh' -- "$cur") ); return ;;
                    --runs|--warmup|--timeout|--min-time|--max-runs) return ;;
                esac
                case "$cur" in
                    --completion=*)
                        local value="${cur#*=}" item
                        while IFS= read -r item; do COMPREPLY+=("--completion=$item"); done < <(compgen -W 'bash zsh pwsh' -- "$value")
                        return ;;
                    --runs=*|--warmup=*|--timeout=*|--min-time=*|--max-runs=*) return ;;
                esac
                if (( artifact )); then COMPREPLY=( $(compgen -W '--help -h' -- "$cur") ); return; fi
                if [[ -z "$cur" || "$cur" == -* ]]; then
                    local flag; local -a available=()
                    for flag in $flags; do
                        (( runs )) && [[ "$flag" == --min-time || "$flag" == --max-runs ]] && continue
                        (( sampling )) && [[ "$flag" == --runs ]] && continue
                        (( isolated )) && [[ "$flag" == --child-output-dir || "$flag" == --discard-child-output ]] && continue
                        (( runs || sampling || isolated )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                        available+=("$flag")
                    done
                    COMPREPLY=( $(compgen -W "${available[*]}" -- "$cur") ); return
                fi
                return 0
            fi
            if (( children )); then mapfile -t COMPREPLY < <(compgen -f -- "$cur"); return; fi
            # type -P只查PATH，不执行候选，也不把只有shell内部实现的名称当作外部命令。
            local item resolved previous duplicate
            while IFS= read -r item; do
                resolved=$(type -P -- "$item") || continue
                if [[ "$OSTYPE" == msys* || "$OSTYPE" == cygwin* ]]; then
                    case "${resolved,,}" in *.exe|*.com) ;; *) continue ;; esac
                fi
                duplicate=0
                for previous in "${COMPREPLY[@]}"; do [[ "$previous" == "$item" ]] && duplicate=1; done
                (( duplicate )) || COMPREPLY+=("$item")
            done < <(compgen -c -- "$cur")
        }
        complete -o filenames -F _timex_complete timex
        """;

    private const string Zsh = """
        # timex zsh补全；compinit后source此文件。
        _timex() {
            local cur="${words[CURRENT]}" word pending='' after=0 children=0 artifact=0 runs=0 sampling=0 isolated=0
            local -a flags available
            flags=(--runs --warmup --timeout --resources --exclude-failures --discard-child-output --child-output-dir --min-time --max-runs --json --quiet -q --verbose -v --no-color --completion --man --help -h --version -V --)
            for word in "${words[@]:1:$((CURRENT-2))}"; do
                if (( after )); then ((children+=1)); continue; fi
                if [[ -n "$pending" ]]; then pending=''; continue; fi
                case "$word" in
                    --) after=1; children=0 ;;
                    --completion) artifact=1; pending=--completion ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --runs) runs=1; pending=--runs ;;
                    --runs=*) runs=1 ;;
                    --min-time|--max-runs) sampling=1; pending="$word" ;;
                    --min-time=*|--max-runs=*) sampling=1 ;;
                    --child-output-dir) isolated=1; pending="$word" ;;
                    --child-output-dir=*|--discard-child-output) isolated=1 ;;
                    --warmup|--timeout) pending="$word" ;;
                    --warmup=*|--timeout=*|-*) ;;
                    *) ((children+=1)) ;;
                esac
            done
            if (( ! after )); then
                (( children )) && return 0
                case "$pending" in
                    --child-output-dir) _files -/; return ;;
                    --completion) compadd -- bash zsh pwsh; return ;;
                    --runs|--warmup|--timeout|--min-time|--max-runs) return ;;
                esac
                case "$cur" in
                    --completion=*) compset -P '*='; compadd -- bash zsh pwsh; return ;;
                    --runs=*|--warmup=*|--timeout=*|--min-time=*|--max-runs=*) return ;;
                esac
                if (( artifact )); then compadd -- --help -h; return; fi
                if [[ -z "$cur" || "$cur" == -* ]]; then
                    local flag
                    for flag in $flags; do
                        (( runs )) && [[ "$flag" == --min-time || "$flag" == --max-runs ]] && continue
                        (( sampling )) && [[ "$flag" == --runs ]] && continue
                        (( isolated )) && [[ "$flag" == --child-output-dir || "$flag" == --discard-child-output ]] && continue
                        (( runs || sampling || isolated )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                        available+=("$flag")
                    done
                    compadd -- $available; return
                fi
                return 0
            fi
            if (( children )); then _files; else _command_names -e; fi
        }
        compdef _timex timex
        """;

    private const string Pwsh = """
        # timex PowerShell补全；仅在当前会话点源，不写profile。
        Register-ArgumentCompleter -Native -CommandName timex -ScriptBlock {
            param($wordToComplete,$commandAst,$cursorPosition)
            $elements=@($commandAst.CommandElements | Select-Object -Skip 1)
            if($wordToComplete -and $elements.Count -gt 0 -and $elements[-1].Extent.EndOffset -eq $cursorPosition){$elements=@($elements|Select-Object -SkipLast 1)}
            $tokens=@($elements|ForEach-Object{if($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]){$_.Value}else{$_.Extent.Text}})
            $pending='';$after=$false;$children=0;$artifact=$false;$runs=$false;$sampling=$false;$isolated=$false
            foreach($token in $tokens){
                if($after){$children++;continue}
                if($pending){$pending='';continue}
                switch -Wildcard ($token){
                    '--' {$after=$true;$children=0}
                    '--completion' {$artifact=$true;$pending='--completion'}
                    '--completion=*' {$artifact=$true}
                    '--man' {$artifact=$true}
                    '--man=*' {$artifact=$true}
                    '--runs' {$runs=$true;$pending='--runs'}
                    '--runs=*' {$runs=$true}
                    '--min-time' {$sampling=$true;$pending='--min-time'}
                    '--max-runs' {$sampling=$true;$pending='--max-runs'}
                    '--min-time=*' {$sampling=$true}
                    '--max-runs=*' {$sampling=$true}
                    '--child-output-dir' {$pending=$token;$isolated=$true}
                    '--child-output-dir=*' {$isolated=$true}
                    '--discard-child-output' {$isolated=$true}
                    '--warmup' {$pending='--warmup'}
                    '--timeout' {$pending='--timeout'}
                    default {if(!$token.StartsWith('-')){$children++}}
                }
            }
            $flags=@('--runs','--warmup','--timeout','--resources','--exclude-failures','--discard-child-output','--child-output-dir','--min-time','--max-runs','--json','--quiet','-q','--verbose','-v','--no-color','--completion','--man','--help','-h','--version','-V','--')
            $values=$null;$prefix=''
            if(!$after){
                if($children){return}
                if($pending -eq '--completion'){$values=@('bash','zsh','pwsh')}
                elseif($pending -eq '--child-output-dir'){[System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete) | Where-Object ResultType -eq ProviderContainer;return}
                elseif($pending){return}
                if($wordToComplete -like '--completion=*'){$values=@('bash','zsh','pwsh');$prefix='--completion='}
                elseif($wordToComplete -match '^--(runs|warmup|timeout|min-time|max-runs)='){return}
                if($null -eq $values){
                    if($artifact){$values=@('--help','-h')}
                    elseif(!$wordToComplete -or $wordToComplete.StartsWith('-')){
                        $values=@($flags|Where-Object{
                            !($runs -and $_ -in @('--min-time','--max-runs')) -and !($sampling -and $_ -eq '--runs') -and
                            !($isolated -and $_ -in @('--discard-child-output','--child-output-dir')) -and
                            !(($runs -or $sampling -or $isolated) -and $_ -in @('--completion','--man'))
                        })
                    }
                }
            }
            if($null -ne $values){
                foreach($value in $values){$candidate=$prefix+$value;if($candidate.StartsWith($wordToComplete,[StringComparison]::Ordinal)){
                    [System.Management.Automation.CompletionResult]::new($candidate,$candidate,'ParameterValue',$candidate)
                }}
                return
            }
            if(!$after){return}
            if($children){[System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete);return}
            # 只查应用程序元数据，不建议别名/函数/cmdlet，不执行候选命令。
            $pattern=[System.Management.Automation.WildcardPattern]::Escape($wordToComplete)+'*'
            Get-Command -Name $pattern -CommandType Application -All -ErrorAction Ignore | ForEach-Object{
                if($IsWindows -and [IO.Path]::GetExtension($_.Source) -notin @('.exe','.com')){return}
                $name=if($wordToComplete.Contains('/') -or $wordToComplete.Contains('\')){$_.Source}else{$_.Name}
                $quoted="'"+$name.Replace("'","''")+"'"
                [System.Management.Automation.CompletionResult]::new($quoted,$_.Name,'Command',$_.Name)
            }
        }
        """;
}
