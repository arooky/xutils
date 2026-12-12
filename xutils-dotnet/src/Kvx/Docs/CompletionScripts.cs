namespace Kvx;

/// <summary>只消费命令行元数据和文件名的静态补全；不读配置、不执行候选、不写profile。</summary>
internal static class CompletionScripts
{
    public const string Bash = """
        # kvx bash：source生成的文件，仅注册当前shell。
        _kvx_complete() {
            local cur="${COMP_WORDS[COMP_CWORD]}" sub='' pending='' after=0 count=0 word i
            COMPREPLY=()
            for ((i=1;i<COMP_CWORD;i++)); do
                word="${COMP_WORDS[i]}"
                if ((after)); then ((count+=1)); continue; fi
                if [[ -n "$pending" ]]; then [[ "$word" == = ]] && continue; pending=''; continue; fi
                case "$word" in
                    --) after=1 ;;
                    --format|--section|--template|--rules|--type) pending="$word" ;;
                    --format=*|--section=*|--template=*|--rules=*|--type=*) ;;
                    -*) ;;
                    *) if [[ -z "$sub" ]]; then sub="$word"; else ((count+=1)); fi ;;
                esac
            done
            local values='' prefix='' value="$cur" flags='--json --quiet -q --verbose -v --no-color --reveal --format --help -h --version -V'
            if ((!after)); then
                case "$cur" in --format=*) pending=--format;prefix=--format=;value="${cur#*=}";; --section=*|--type=*) return;; esac
                if [[ -n "$pending" ]]; then
                    if [[ ( "$pending" == --template || "$pending" == --rules ) && "$sub" == check ]]; then
                        mapfile -t COMPREPLY < <(compgen -f -- "$cur")
                        compopt -o filenames 2>/dev/null || true
                        return
                    fi
                    if [[ "$pending" == --format && "$sub" != completion && "$sub" != man ]]; then values='toml auto yaml'; fi
                    local item
                    while IFS= read -r item; do COMPREPLY+=("$prefix$item"); done < <(compgen -W "$values" -- "$value")
                    return
                fi
                if [[ -z "$sub" ]]; then COMPREPLY=( $(compgen -W "inspect get diff check completion man $flags" -- "$cur") ); return; fi
                if [[ "$sub" == completion && "$cur" != -* ]]; then
                    ((count==0)) && COMPREPLY=( $(compgen -W 'bash zsh pwsh' -- "$cur") ); return
                fi
                if [[ "$cur" == -* ]]; then
                    [[ "$sub" == get ]] && flags="$flags --section"
                    [[ "$sub" == diff ]] && flags="$flags --keys-only"
                    [[ "$sub" == check ]] && flags='--json --quiet -q --verbose -v --no-color --format --help -h --version -V --template --rules --non-empty --reject-extra --type'
                    [[ "$sub" == man || "$sub" == completion ]] && flags='--quiet -q --verbose -v --no-color --help -h --version -V'
                    COMPREPLY=( $(compgen -W "$flags" -- "$cur") ); return
                fi
            fi
            if [[ "$sub" == diff && $count -lt 2 || "$sub" == check && $count -lt 1 || "$sub" == inspect && $count -lt 1 || "$sub" == get && $count -lt 1 ]]; then
                mapfile -t COMPREPLY < <(compgen -f -- "$cur")
                compopt -o filenames 2>/dev/null || true
            fi
        }
        complete -F _kvx_complete kvx

        """;

    public const string Zsh = """
        # kvx zsh：原生compdef，不使用bash兼容层。
        _kvx() {
            local LC_ALL=C.UTF-8
            local sub='' pending='' word cur="${words[CURRENT]}"
            integer after=0 count=0 i
            for ((i=2;i<CURRENT;i++)); do
                word="${words[i]}"
                if ((after)); then ((count+=1)); continue; fi
                if [[ -n "$pending" ]]; then pending=''; continue; fi
                case "$word" in
                    --) after=1 ;;
                    --format|--section|--template|--rules|--type) pending="$word" ;;
                    --format=*|--section=*|--template=*|--rules=*|--type=*) ;;
                    -*) ;;
                    *) if [[ -z "$sub" ]]; then sub="$word"; else ((count+=1)); fi ;;
                esac
            done
            local -a flags
            flags=(--json --quiet -q --verbose -v --no-color --reveal --format --help -h --version -V)
            if ((!after)); then
                case "$cur" in --format=*) pending=--format;compset -P '*=';; --section=*|--type=*) return;; esac
                if [[ -n "$pending" ]]; then
                    [[ ( "$pending" == --template || "$pending" == --rules ) && "$sub" == check ]] && _files
                    [[ "$pending" == --format && "$sub" != completion && "$sub" != man ]] && compadd -- toml auto yaml
                    return
                fi
                if [[ -z "$sub" ]]; then compadd -- inspect get diff check completion man $flags; return; fi
                if [[ "$sub" == completion && "$cur" != -* ]]; then ((count==0)) && compadd -- bash zsh pwsh; return; fi
                if [[ "$cur" == -* ]]; then
                    [[ "$sub" == get ]] && flags+=(--section)
                    [[ "$sub" == diff ]] && flags+=(--keys-only)
                    [[ "$sub" == check ]] && flags=(--json --quiet -q --verbose -v --no-color --format --help -h --version -V --template --rules --non-empty --reject-extra --type)
                    [[ "$sub" == man || "$sub" == completion ]] && flags=(--quiet -q --verbose -v --no-color --help -h --version -V)
                    compadd -- $flags; return
                fi
            fi
            if [[ "$sub" == diff && $count -lt 2 || "$sub" == check && $count -lt 1 || "$sub" == inspect && $count -lt 1 || "$sub" == get && $count -lt 1 ]]; then _files; fi
        }
        compdef _kvx kvx

        """;

    public const string Pwsh = """
        # kvx PowerShell：点源后只注册当前会话，不写profile。
        Register-ArgumentCompleter -Native -CommandName kvx -ScriptBlock {
            param($wordToComplete,$commandAst,$cursorPosition)
            $elements=@($commandAst.CommandElements | Select-Object -Skip 1)
            if($wordToComplete -and $elements.Count -gt 0 -and $elements[-1].Extent.EndOffset -eq $cursorPosition){$elements=@($elements|Select-Object -SkipLast 1)}
            $tokens=@($elements|ForEach-Object{if($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]){$_.Value}else{$_.Extent.Text}})
            $sub='';$pending='';$after=$false;$count=0
            foreach($word in $tokens){
                if($after){$count++;continue}
                if($pending){$pending='';continue}
                switch -Wildcard ($word){
                    '--' {$after=$true}
                    '--format' {$pending=$word}
                    '--section' {$pending=$word}
                    '--template' {$pending=$word}
                    '--rules' {$pending=$word}
                    '--type' {$pending=$word}
                    '--format=*' {}
                    '--section=*' {}
                    '-*' {}
                    default {if(-not $sub){$sub=$word}else{$count++}}
                }
            }
            $flags=@('--json','--quiet','-q','--verbose','-v','--no-color','--reveal','--format','--help','-h','--version','-V')
            $candidates=@();$prefix='';$value=$wordToComplete;$files=$false
            if(-not $after){
                if($wordToComplete -like '--format=*'){$pending='--format';$prefix='--format=';$value=$wordToComplete.Substring(9)}
                elseif($wordToComplete -like '--section=*' -or $wordToComplete -like '--type=*'){return}
                if($pending -in @('--template','--rules') -and $sub -eq 'check'){[System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete);return}
                if($pending){if($pending -eq '--format' -and $sub -notin @('completion','man')){$candidates=@('toml','auto','yaml')}}
                elseif(-not $sub){$candidates=@('inspect','get','diff','check','completion','man')+$flags}
                elseif($sub -eq 'completion' -and -not $wordToComplete.StartsWith('-')){if($count -eq 0){$candidates=@('bash','zsh','pwsh')}}
                elseif($wordToComplete.StartsWith('-')){
                    if($sub -eq 'get'){$flags+='--section'}
                    if($sub -eq 'check'){$flags=@('--json','--quiet','-q','--verbose','-v','--no-color','--format','--help','-h','--version','-V','--template','--rules','--non-empty','--reject-extra','--type')}
                    if($sub -eq 'diff'){$flags+='--keys-only'}
                    if($sub -in @('completion','man')){$flags=@('--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V')}
                    $candidates=$flags
                }else{$files=$true}
            }else{$files=$true}
            foreach($item in $candidates){if($item.StartsWith($value,[StringComparison]::OrdinalIgnoreCase)){[System.Management.Automation.CompletionResult]::new($prefix+$item,$item,'ParameterValue',$item)}}
            if($files -and (($sub -eq 'diff' -and $count -lt 2) -or ($sub -in @('inspect','get','check') -and $count -lt 1))){[System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete)}
        }

        """;

    public const string ShellBash = "bash";
    public const string ShellZsh = "zsh";
    public const string ShellPwsh = "pwsh";
    public static string For(string shell) => (shell switch
    {
        ShellBash => Bash, ShellZsh => Zsh, ShellPwsh => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell)),
    }).ReplaceLineEndings("\n");
}
