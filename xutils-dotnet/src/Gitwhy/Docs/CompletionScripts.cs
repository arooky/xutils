namespace Gitwhy;
internal static class CompletionScripts
{
    internal static string For(string shell) => (shell switch
    {
        "bash" => Bash, "zsh" => Zsh, "pwsh" => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell)),
    }).ReplaceLineEndings("\n");
    private const string Bash = """
        # gitwhy bash补全，仅注册当前会话。
        _gitwhy_complete() {
            COMPREPLY=()
            local cur="${COMP_WORDS[COMP_CWORD]}" word pending='' after=0 artifact=0 path=0 business=0
            local flags='--stat --show-files --follow --line --history --lines --revision --compare --json --quiet -q --verbose -v --no-color --completion --man --help -h --version -V --'
            for word in "${COMP_WORDS[@]:1:COMP_CWORD-1}"; do
                if (( after )); then path=1; continue; fi
                if [[ -n "$pending" ]]; then
                    [[ "$word" == = ]] && continue
                    if [[ "$pending" != --history || "$word" =~ ^[0-9]+$ ]]; then pending=''; continue; fi
                    pending=''
                fi
                case "$word" in
                    --) after=1 ;;
                    --completion) artifact=1; pending="$word" ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --line|--lines|--compare|--revision|--history) business=1; pending="$word" ;;
                    --line=*|--lines=*|--compare=*|--revision=*|--history=*|--stat|--stat=*|--show-files|--show-files=*|--follow|--follow=*|--json|--json=*) business=1 ;;
                    -*) ;;
                    *) path=1 ;;
                esac
            done
            if (( ! after )); then
                local prefix='' values='' item flag
                [[ "$pending" == --completion ]] && values='bash zsh pwsh'
                [[ "$cur" == --completion=* ]] && { values='bash zsh pwsh'; prefix='--completion='; }
                if [[ -n "$values" ]]; then
                    while IFS= read -r item; do COMPREPLY+=("$prefix$item"); done < <(compgen -W "$values" -- "${cur#"$prefix"}")
                    return
                fi
                case "$pending" in --line|--lines|--compare|--revision) return ;; esac
                case "$cur" in --line=*|--lines=*|--compare=*|--revision=*|--history=*) return ;; esac
                if (( artifact )); then COMPREPLY=( $(compgen -W '--help -h' -- "$cur") ); return; fi
                if [[ "$cur" == -* ]]; then
                    local available=''
                    for flag in $flags; do
                        (( business || path )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                        available+=" $flag"
                    done
                    COMPREPLY=( $(compgen -W "$available" -- "$cur") ); return
                fi
            fi
            (( path )) && return
            mapfile -t COMPREPLY < <(compgen -f -- "$cur")
        }
        complete -o filenames -F _gitwhy_complete gitwhy
        """;
    private const string Zsh = """
        # gitwhy zsh补全；compinit后source，仅当前会话。
        _gitwhy() {
            local cur="${words[CURRENT]}" word pending='' after=0 artifact=0 haspath=0 business=0
            local -a flags available
            flags=(--stat --show-files --follow --line --history --lines --revision --compare --json --quiet -q --verbose -v --no-color --completion --man --help -h --version -V --)
            for word in "${words[@]:1:$((CURRENT-2))}"; do
                if (( after )); then haspath=1; continue; fi
                if [[ -n "$pending" ]]; then
                    if [[ "$pending" != --history || "$word" == <-> ]]; then pending=''; continue; fi
                    pending=''
                fi
                case "$word" in
                    --) after=1 ;;
                    --completion) artifact=1; pending="$word" ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --line|--lines|--compare|--revision|--history) business=1; pending="$word" ;;
                    --line=*|--lines=*|--compare=*|--revision=*|--history=*|--stat|--stat=*|--show-files|--show-files=*|--follow|--follow=*|--json|--json=*) business=1 ;;
                    -*) ;;
                    *) haspath=1 ;;
                esac
            done
            if (( ! after )); then
                [[ "$pending" == --completion ]] && { compadd -- bash zsh pwsh; return; }
                case "$cur" in --completion=*) compset -P '*='; compadd -- bash zsh pwsh; return ;; esac
                case "$pending" in --line|--lines|--compare|--revision) return ;; esac
                case "$cur" in --line=*|--lines=*|--compare=*|--revision=*|--history=*) return ;; esac
                if (( artifact )); then compadd -- --help -h; return; fi
                if [[ "$cur" == -* ]]; then
                    local flag
                    for flag in $flags; do
                        (( business || haspath )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                        available+=("$flag")
                    done
                    compadd -- $available; return
                fi
            fi
            (( haspath )) && return
            _files
        }
        compdef _gitwhy gitwhy
        """;
    private const string Pwsh = """
        # gitwhy PowerShell补全；不查询Git、不读取文件内容。
        Register-ArgumentCompleter -Native -CommandName gitwhy -ScriptBlock {
            param($wordToComplete,$commandAst,$cursorPosition)
            $elements=@($commandAst.CommandElements|Select-Object -Skip 1)
            if($wordToComplete -and $elements.Count -gt 0 -and $elements[-1].Extent.EndOffset -eq $cursorPosition){$elements=@($elements|Select-Object -SkipLast 1)}
            $tokens=@($elements|ForEach-Object{if($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]){$_.Value}else{$_.Extent.Text}})
            $pending='';$after=$false;$artifact=$false;$haspath=$false;$business=$false
            foreach($token in $tokens){
                if($after){$haspath=$true;continue}
                if($pending){if($pending -ne '--history' -or $token -cmatch '^[0-9]+$'){$pending='';continue};$pending=''}
                switch -Wildcard ($token){
                    '--' {$after=$true}
                    '--completion' {$artifact=$true;$pending=$token}
                    '--completion=*' {$artifact=$true}
                    '--man' {$artifact=$true}
                    '--man=*' {$artifact=$true}
                    '--line' {$business=$true;$pending=$token}
                    '--lines' {$business=$true;$pending=$token}
                    '--compare' {$business=$true;$pending=$token}
                    '--revision' {$business=$true;$pending=$token}
                    '--history' {$business=$true;$pending=$token}
                    '--line=*' {$business=$true}
                    '--lines=*' {$business=$true}
                    '--compare=*' {$business=$true}
                    '--revision=*' {$business=$true}
                    '--history=*' {$business=$true}
                    '--stat*' {$business=$true}
                    '--show-files*' {$business=$true}
                    '--follow*' {$business=$true}
                    '--json*' {$business=$true}
                    default {if(!$token.StartsWith('-')){$haspath=$true}}
                }
            }
            $values=$null;$prefix=''
            if(!$after){
                if($pending -eq '--completion'){$values=@('bash','zsh','pwsh')}
                if($wordToComplete -like '--completion=*'){$values=@('bash','zsh','pwsh');$prefix='--completion='}
                if($pending -in @('--line','--lines','--compare','--revision') -or $wordToComplete -match '^--(line|lines|compare|revision|history)='){return}
                if($null -eq $values){
                    if($artifact){$values=@('--help','-h')}
                    elseif($wordToComplete.StartsWith('-')){
                        $values=@('--stat','--show-files','--follow','--line','--history','--lines','--compare','--revision','--json','--quiet','-q','--verbose','-v','--no-color','--completion','--man','--help','-h','--version','-V','--')
                        if($business -or $haspath){$values=@($values|Where-Object{$_ -notin @('--completion','--man')})}
                    }
                }
            }
            if($null -ne $values){
                foreach($value in $values){$text=$prefix+$value;if($text.StartsWith($wordToComplete,[StringComparison]::OrdinalIgnoreCase)){[System.Management.Automation.CompletionResult]::new($text,$text,'ParameterValue',$text)}}
                return
            }
            if($haspath){return}
            $resolved=[System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete)
            foreach($item in $resolved){$item}
        }
        """;
}
