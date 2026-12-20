namespace Jsoncheck;

/// <summary>离线选项/文件补全，不执行输入文件或候选，不写用户profile。</summary>
internal static class CompletionScripts
{
    internal static string For(string shell) => (shell switch
    {
        "bash" => Bash, "zsh" => Zsh, "pwsh" => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell)),
    }).ReplaceLineEndings("\n");

    private const string Bash = """
        # jsoncheck bash补全；source此文件，仅注册当前会话。
        _jsoncheck_complete() {
            COMPREPLY=()
            local cur="${COMP_WORDS[COMP_CWORD]}" word pending='' after=0 artifact=0 business=0 pretty=0 get=0 asserting=0 jsonl=0 files=0 diffmode=0 structure=0 pointer=0 checking=0 baseline=0 format=0 quality=0 limit=0 rules=0 inline=0
            local flags='--json --quiet -q --verbose -v --no-color --pretty --sort-keys --duplicate-keys --get --assert --expect-type --input-format --completion --man --help -h --version -V --'
            for word in "${COMP_WORDS[@]:1:COMP_CWORD-1}"; do
                if (( after )); then ((files+=1)); continue; fi
                if [[ -n "$pending" ]]; then
                    [[ "$word" == = ]] && continue
                    [[ "$pending" == --input-format && "$word" == jsonl ]] && jsonl=1
                    pending=''; continue
                fi
                case "$word" in --expect-type*|--duplicate-keys*|--assert*) inline=1 ;; esac
                case "$word" in
                    --input-format*) format=1 ;;
                    --quality|--rules*|--sample-limit*|--get*|--assert*|--pretty*|--duplicate-keys*|--sort-keys*|--expect-type*) checking=1 ;;
                esac
                case "$word" in
                    diff) (( files == 0 )) && diffmode=1; ((files+=1)) ;;
                    --quality) quality=1; business=1 ;;
                    --rules) rules=1; business=1; pending=--rules ;;
                    --rules=*) rules=1; business=1 ;;
                    --sample-limit) limit=1; business=1; pending=--sample-limit ;;
                    --sample-limit=*) limit=1; business=1 ;;
                    --baseline) baseline=1; business=1; pending=--baseline ;;
                    --baseline=*) baseline=1; business=1 ;;
                    --structure|--structure=*) structure=1; business=1 ;;
                    --pointer) pointer=1; business=1; pending=--pointer ;;
                    --pointer=*) pointer=1; business=1 ;;
                    --) after=1 ;;
                    --completion) artifact=1; pending=--completion ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --assert) asserting=1; business=1; pending=--assert ;;
                    --assert=*) asserting=1; business=1 ;;
                    --get) get=1; business=1; pending=--get ;;
                    --get=*) get=1; business=1 ;;
                    --expect-type|--input-format) business=1; pending="$word" ;;
                    --input-format=jsonl) business=1; jsonl=1 ;;
                    --input-format=*|--expect-type=*) business=1 ;;
                    --pretty|--pretty=true) business=1; pretty=1 ;;
                    --json|--json=*|--sort-keys|--duplicate-keys|--pretty=*) business=1 ;;
                    -*) ;;
                    *) ((files+=1)) ;;
                esac
            done
            if (( ! after )); then
                local values='' prefix='' value item flag
                case "$pending" in
                    --completion) values='bash zsh pwsh' ;;
                    --expect-type) values='object array string number boolean null' ;;
                    --input-format) values='json jsonl'; (( quality )) && values=jsonl ;;
                    --get|--assert|--pointer|--sample-limit) return ;;
                esac
                case "$cur" in
                    --completion=*) values='bash zsh pwsh';prefix='--completion=' ;;
                    --expect-type=*) values='object array string number boolean null';prefix='--expect-type=' ;;
                    --input-format=*) values='json jsonl'; (( quality )) && values=jsonl;prefix='--input-format=' ;;
                    --get=*|--assert=*|--pointer=*|--sample-limit=*) return ;;
                esac
                if [[ -n "$values" ]]; then
                    value="${cur#"$prefix"}"
                    while IFS= read -r item; do COMPREPLY+=("$prefix$item"); done < <(compgen -W "$values" -- "$value")
                    return
                fi
                if (( artifact )); then COMPREPLY=( $(compgen -W '--help -h' -- "$cur") ); return; fi
                if [[ "$cur" == -* ]]; then
                    local -a available=()
                    (( ! structure && ! pointer && ! baseline && ! quality && ! pretty && ! get && ( ! format || jsonl ) )) && available+=(--quality)
                    (( quality && ! rules && ! inline )) && available+=(--rules)
                    (( quality && ! limit )) && available+=(--sample-limit)
                    (( ! structure && ! checking && ! baseline )) && available+=(--baseline)
                    (( baseline && ! pointer )) && available+=(--pointer)
                    if (( diffmode && ! checking && ! format && ! baseline && files <= 3 )); then
                        (( ! structure )) && available+=(--structure)
                        (( ! pointer )) && available+=(--pointer)
                    fi
                    for flag in $flags; do
                        if (( baseline )); then
                            case "$flag" in
                                --get|--assert|--pretty|--duplicate-keys|--sort-keys|--expect-type) continue ;;
                                --input-format) (( format )) && continue ;;
                            esac
                        elif (( structure || pointer )); then
                            case "$flag" in
                                --get|--assert|--pretty|--duplicate-keys|--sort-keys|--input-format|--expect-type) continue ;;
                            esac
                        fi
                        (( rules )) && [[ "$flag" == --assert || "$flag" == --expect-type || "$flag" == --duplicate-keys ]] && continue
                        (( quality )) && [[ "$flag" == --get || "$flag" == --pretty ]] && continue
                        (( quality && format )) && [[ "$flag" == --input-format ]] && continue
                        (( get || asserting || jsonl || files > 1 )) && [[ "$flag" == --pretty ]] && continue
                        (( ! pretty || jsonl )) && [[ "$flag" == --sort-keys ]] && continue
                        (( pretty || asserting )) && [[ "$flag" == --get ]] && continue
                        (( pretty || get )) && [[ "$flag" == --assert ]] && continue
                        (( business || files )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                        available+=("$flag")
                    done
                    COMPREPLY=( $(compgen -W "${available[*]}" -- "$cur") ); return
                fi
            fi
            mapfile -t COMPREPLY < <(compgen -f -- "$cur")
        }
        complete -o filenames -F _jsoncheck_complete jsoncheck
        """;

    private const string Zsh = """
        # jsoncheck zsh补全；compinit后source此文件。
        _jsoncheck() {
            local cur="${words[CURRENT]}" word pending='' after=0 artifact=0 business=0 pretty=0 get=0 asserting=0 jsonl=0 files=0 diffmode=0 structure=0 pointer=0 checking=0 baseline=0 format=0 quality=0 limit=0 rules=0 inline=0
            local -a flags available
            flags=(--json --quiet -q --verbose -v --no-color --pretty --sort-keys --duplicate-keys --get --assert --expect-type --input-format --completion --man --help -h --version -V --)
            for word in "${words[@]:1:$((CURRENT-2))}"; do
                if (( after )); then ((files+=1)); continue; fi
                if [[ -n "$pending" ]]; then
                    [[ "$pending" == --input-format && "$word" == jsonl ]] && jsonl=1
                    pending=''; continue
                fi
                case "$word" in --expect-type*|--duplicate-keys*|--assert*) inline=1 ;; esac
                case "$word" in
                    --input-format*) format=1 ;;
                    --quality|--rules*|--sample-limit*|--get*|--assert*|--pretty*|--duplicate-keys*|--sort-keys*|--expect-type*) checking=1 ;;
                esac
                case "$word" in
                    diff) (( files == 0 )) && diffmode=1; ((files+=1)) ;;
                    --quality) quality=1; business=1 ;;
                    --rules) rules=1; business=1; pending=--rules ;;
                    --rules=*) rules=1; business=1 ;;
                    --sample-limit) limit=1; business=1; pending=--sample-limit ;;
                    --sample-limit=*) limit=1; business=1 ;;
                    --baseline) baseline=1; business=1; pending=--baseline ;;
                    --baseline=*) baseline=1; business=1 ;;
                    --structure|--structure=*) structure=1; business=1 ;;
                    --pointer) pointer=1; business=1; pending=--pointer ;;
                    --pointer=*) pointer=1; business=1 ;;
                    --) after=1 ;;
                    --completion) artifact=1; pending=--completion ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --assert) asserting=1; business=1; pending=--assert ;;
                    --assert=*) asserting=1; business=1 ;;
                    --get) get=1; business=1; pending=--get ;;
                    --get=*) get=1; business=1 ;;
                    --expect-type|--input-format) business=1; pending="$word" ;;
                    --input-format=jsonl) business=1; jsonl=1 ;;
                    --input-format=*|--expect-type=*) business=1 ;;
                    --pretty|--pretty=true) business=1; pretty=1 ;;
                    --json|--json=*|--sort-keys|--duplicate-keys|--pretty=*) business=1 ;;
                    -*) ;;
                    *) ((files+=1)) ;;
                esac
            done
            if (( ! after )); then
                case "$pending" in
                    --completion) compadd -- bash zsh pwsh; return ;;
                    --expect-type) compadd -- object array string number boolean null; return ;;
                    --input-format) if (( quality )); then compadd -- jsonl; else compadd -- json jsonl; fi; return ;;
                    --get|--assert|--pointer|--sample-limit) return ;;
                esac
                case "$cur" in
                    --completion=*) compset -P '*='; compadd -- bash zsh pwsh; return ;;
                    --expect-type=*) compset -P '*='; compadd -- object array string number boolean null; return ;;
                    --input-format=*) compset -P '*='; if (( quality )); then compadd -- jsonl; else compadd -- json jsonl; fi; return ;;
                    --get=*|--assert=*|--pointer=*|--sample-limit=*) return ;;
                esac
                if (( artifact )); then compadd -- --help -h; return; fi
                if [[ "$cur" == -* ]]; then
                    local flag
                    (( ! structure && ! pointer && ! baseline && ! quality && ! pretty && ! get && ( ! format || jsonl ) )) && available+=(--quality)
                    (( quality && ! rules && ! inline )) && available+=(--rules)
                    (( quality && ! limit )) && available+=(--sample-limit)
                    (( ! structure && ! checking && ! baseline )) && available+=(--baseline)
                    (( baseline && ! pointer )) && available+=(--pointer)
                    if (( diffmode && ! checking && ! format && ! baseline && files <= 3 )); then
                        (( ! structure )) && available+=(--structure)
                        (( ! pointer )) && available+=(--pointer)
                    fi
                    for flag in $flags; do
                        if (( baseline )); then
                            case "$flag" in
                                --get|--assert|--pretty|--duplicate-keys|--sort-keys|--expect-type) continue ;;
                                --input-format) (( format )) && continue ;;
                            esac
                        elif (( structure || pointer )); then
                            case "$flag" in
                                --get|--assert|--pretty|--duplicate-keys|--sort-keys|--input-format|--expect-type) continue ;;
                            esac
                        fi
                        (( rules )) && [[ "$flag" == --assert || "$flag" == --expect-type || "$flag" == --duplicate-keys ]] && continue
                        (( quality )) && [[ "$flag" == --get || "$flag" == --pretty ]] && continue
                        (( quality && format )) && [[ "$flag" == --input-format ]] && continue
                        (( get || asserting || jsonl || files > 1 )) && [[ "$flag" == --pretty ]] && continue
                        (( ! pretty || jsonl )) && [[ "$flag" == --sort-keys ]] && continue
                        (( pretty || asserting )) && [[ "$flag" == --get ]] && continue
                        (( pretty || get )) && [[ "$flag" == --assert ]] && continue
                        (( business || files )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                        available+=("$flag")
                    done
                    compadd -- $available; return
                fi
            fi
            _files
        }
        compdef _jsoncheck jsoncheck
        """;

    private const string Pwsh = """
        # jsoncheck PowerShell补全；仅在当前会话点源，不写profile。
        Register-ArgumentCompleter -Native -CommandName jsoncheck -ScriptBlock {
            param($wordToComplete,$commandAst,$cursorPosition)
            $elements=@($commandAst.CommandElements | Select-Object -Skip 1)
            if($wordToComplete -and $elements.Count -gt 0 -and $elements[-1].Extent.EndOffset -eq $cursorPosition){$elements=@($elements|Select-Object -SkipLast 1)}
            $tokens=@($elements|ForEach-Object{if($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]){$_.Value}else{$_.Extent.Text}})
            $pending='';$after=$false;$artifact=$false;$business=$false;$pretty=$false;$get=$false;$asserting=$false;$jsonl=$false;$files=0
            $diffmode=$false;$structure=$false;$pointer=$false;$checking=$false;$baseline=$false;$format=$false;$quality=$false;$limit=$false;$rules=$false;$inline=$false
            foreach($token in $tokens){
                if($after){$files++;continue}
                if($pending){if($pending -eq '--input-format' -and $token -eq 'jsonl'){$jsonl=$true};$pending='';continue}
                if($token -match '^--(expect-type|duplicate-keys|assert)(=|$)'){$inline=$true}
                if($token -match '^--(quality|rules|sample-limit|assert|get|pretty|duplicate-keys|sort-keys|expect-type)(=|$)'){$checking=$true}
                if($token -like '--input-format*'){$format=$true}
                switch -Wildcard ($token){
                    '--quality' {$quality=$true;$business=$true}
                    '--rules' {$rules=$true;$business=$true;$pending='--rules'}
                    '--rules=*' {$rules=$true;$business=$true}
                    '--sample-limit' {$limit=$true;$business=$true;$pending='--sample-limit'}
                    '--sample-limit=*' {$limit=$true;$business=$true}
                    '--baseline' {$business=$true;$baseline=$true;$pending='--baseline'}
                    '--baseline=*' {$business=$true;$baseline=$true}
                    'diff' {if(!$files){$diffmode=$true};$files++}
                    '--structure*' {$business=$true;$structure=$true}
                    '--pointer' {$business=$true;$pointer=$true;$pending='--pointer'}
                    '--pointer=*' {$business=$true;$pointer=$true}
                    '--' {$after=$true}
                    '--completion' {$artifact=$true;$pending='--completion'}
                    '--completion=*' {$artifact=$true}
                    '--man' {$artifact=$true}
                    '--man=*' {$artifact=$true}
                    '--assert' {$asserting=$true;$business=$true;$pending='--assert'}
                    '--assert=*' {$asserting=$true;$business=$true}
                    '--get' {$get=$true;$business=$true;$pending='--get'}
                    '--get=*' {$get=$true;$business=$true}
                    '--expect-type' {$business=$true;$pending='--expect-type'}
                    '--expect-type=*' {$business=$true}
                    '--input-format' {$business=$true;$pending='--input-format'}
                    '--input-format=*' {$business=$true;$jsonl=$token -eq '--input-format=jsonl'}
                    '--pretty' {$business=$true;$pretty=$true}
                    '--pretty=*' {$business=$true;$pretty=$token -ne '--pretty=false'}
                    '--json' {$business=$true}
                    '--json=*' {$business=$true}
                    '--sort-keys' {$business=$true}
                    '--duplicate-keys' {$business=$true}
                    default {if(!$token.StartsWith('-')){$files++}}
                }
            }
            $flags=@('--json','--quiet','-q','--verbose','-v','--no-color','--pretty','--sort-keys','--duplicate-keys','--get','--assert','--expect-type','--input-format','--completion','--man','--help','-h','--version','-V','--')
            $values=$null;$prefix=''
            if(!$after){
                switch($pending){
                    '--completion' {$values=@('bash','zsh','pwsh')}
                    '--expect-type' {$values=@('object','array','string','number','boolean','null')}
                    '--input-format' {$values=@('json','jsonl');if($quality){$values=@('jsonl')}}
                    '--pointer' {return}
                    '--get' {return}
                    '--sample-limit' {return}
                    '--assert' {return}
                }
                if($wordToComplete -like '--completion=*'){$values=@('bash','zsh','pwsh');$prefix='--completion='}
                elseif($wordToComplete -like '--expect-type=*'){$values=@('object','array','string','number','boolean','null');$prefix='--expect-type='}
                elseif($wordToComplete -like '--input-format=*'){$values=@('json','jsonl');if($quality){$values=@('jsonl')};$prefix='--input-format='}
                elseif($wordToComplete -like '--sample-limit=*' -or $wordToComplete -like '--pointer=*' -or $wordToComplete -like '--get=*' -or $wordToComplete -like '--assert=*'){return}
                if($null -eq $values){
                    if($artifact){$values=@('--help','-h')}
                    elseif($wordToComplete.StartsWith('-')){
                        if(!$structure -and !$pointer -and !$baseline -and !$quality -and !$pretty -and !$get -and (!$format -or $jsonl)){$flags+='--quality'}
                        if($quality -and !$rules -and !$inline){$flags+='--rules'}
                        if($quality -and !$limit){$flags+='--sample-limit'}
                        if(!$structure -and !$checking -and !$baseline){$flags+='--baseline'}
                        if($baseline -and !$pointer){$flags+='--pointer'}
                        if($diffmode -and !$checking -and !$format -and !$baseline -and $files -le 3){
                            if(!$structure){$flags+='--structure'}
                            if(!$pointer){$flags+='--pointer'}
                        }
                        $values=@($flags|Where-Object{
                            !($baseline -and $_ -in @('--get','--assert','--pretty','--duplicate-keys','--sort-keys','--expect-type')) -and
                            !($baseline -and $format -and $_ -eq '--input-format') -and
                            !(($structure -or ($pointer -and !$baseline)) -and $_ -in @('--get','--assert','--pretty','--duplicate-keys','--sort-keys','--input-format','--expect-type')) -and
                            !($rules -and $_ -in @('--assert','--expect-type','--duplicate-keys')) -and
                            !($quality -and $_ -in @('--get','--pretty')) -and
                            !($quality -and $format -and $_ -eq '--input-format') -and
                            !(($get -or $asserting -or $jsonl -or $files -gt 1) -and $_ -eq '--pretty') -and
                            !((!$pretty -or $jsonl) -and $_ -eq '--sort-keys') -and !(($pretty -or $asserting) -and $_ -eq '--get') -and
                            !(($pretty -or $get) -and $_ -eq '--assert') -and
                            !(($business -or $files) -and $_ -in @('--completion','--man'))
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
            [System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete)
        }
        """;
}
