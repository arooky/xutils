namespace Gitrecent;

/// <summary>离线补全：只枚举目录或文件和固定选项，不执行Git、不读配置、不执行候选。</summary>
internal static class CompletionScripts
{
    internal static string For(string shell) => (shell switch
    {
        "bash" => Bash, "zsh" => Zsh, "pwsh" => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell)),
    }).ReplaceLineEndings("\n");

    private const string Bash = """
        # gitrecent bash补全；source此文件，仅注册当前会话。
        _gitrecent_complete() {
            COMPREPLY=()
            local cur="${COMP_WORDS[COMP_CWORD]}" word pending='' after=0 artifact=0 business=0 repo='' hasrepo=0 days=0 since=0 scope='' content=0 named=0
            local flags='--limit --days --since --author --first-parent --group --extensions --heatmap --range --files-only --net --staged --unstaged --untracked --renames --status --zero -0 --existing --json --quiet -q --verbose -v --no-color --completion --man --help -h --version -V --'
            for word in "${COMP_WORDS[@]:1:COMP_CWORD-1}"; do
                (( after )) && continue
                if [[ -n "$pending" ]]; then [[ "$word" == = ]] || pending=''; continue; fi
                case "$word" in
                    --) after=1 ;;
                    --completion) artifact=1; pending="$word" ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --days|--days=*) business=1; days=1; [[ "$word" == --days ]] && pending="$word" ;;
                    --since|--since=*) business=1; since=1; [[ "$word" == --since ]] && pending="$word" ;;
                    --staged-content) content=1; pending="$word" ;;
                    --staged-content=*) content=1 ;;
                    --repo) named=1; pending="$word" ;;
                    --repo=*) named=1 ;;
                    -q|--quiet|-v*|--verbose) business=1 ;;
                    --net|--staged|--unstaged|--untracked) business=1; scope="$word" ;;
                    --limit|--author|--group|--extensions|--range|--status) business=1; pending="$word" ;;
                    --limit=*|--author=*|--group=*|--extensions=*|--range=*|--first-parent|--first-parent=*|--heatmap|--heatmap=*|--files-only|--files-only=*|--net=*|--staged=*|--unstaged=*|--untracked=*|--renames|--renames=*|--status=*|--zero|--zero=*|-0|--existing|--existing=*|--json|--json=*) business=1 ;;
                    -*) ;;
                    *) if (( ! hasrepo )); then repo="$word"; hasrepo=1; fi ;;
                esac
            done
            if (( ! after )); then
                local values='' prefix='' value item flag
                case "$pending" in
                    --repo) mapfile -t COMPREPLY < <(compgen -d -- "$cur"); return ;;
                    --completion) values='bash zsh pwsh' ;;
                    --group) values='directory' ;;
                    --status) values='A M D R T AM' ;;
                    '') ;;
                    *) return ;;
                esac
                case "$cur" in
                    --completion=*) values='bash zsh pwsh'; prefix='--completion=' ;;
                    --group=*) values='directory'; prefix='--group=' ;;
                    --status=*) values='A M D R T AM'; prefix='--status=' ;;
                    --limit=*|--days=*|--since=*|--author=*|--extensions=*|--range=*) return ;;
                esac
                if [[ -n "$values" ]]; then
                    value="${cur#"$prefix"}"
                    while IFS= read -r item; do COMPREPLY+=("$prefix$item"); done < <(compgen -W "$values" -- "$value")
                    return
                fi
                if (( artifact )); then COMPREPLY=( $(compgen -W '--help -h' -- "$cur") ); return; fi
                if (( content || named )); then
                    flags='--no-color'
                    (( content )) || flags+=' --staged-content'
                    (( named )) || flags+=' --repo'
                    COMPREPLY=( $(compgen -W "$flags" -- "$cur") ); return
                fi
                (( business || hasrepo )) || flags+=' --staged-content --repo'
                if [[ "$cur" == -* ]]; then
                    local -a available=()
                    for flag in $flags; do
                        (( business || hasrepo )) && [[ "$flag" == --completion || "$flag" == --man ]] && continue
                        (( days )) && [[ "$flag" == --since ]] && continue
                        (( since )) && [[ "$flag" == --days ]] && continue
                        [[ -n "$scope" && ( "$flag" == --staged || "$flag" == --unstaged || "$flag" == --untracked || "$flag" == --net ) ]] && continue
                        [[ "$scope" == --untracked && ( "$flag" == --renames || "$flag" == --status ) ]] && continue
                        available+=("$flag")
                    done
                    COMPREPLY=( $(compgen -W "${available[*]}" -- "$cur") ); return
                fi
            fi
            if (( ! after && ! hasrepo )); then
                mapfile -t COMPREPLY < <(compgen -d -- "$cur")
            else
                local base="${repo:-.}" parent
                base=$(cd -- "$base" 2>/dev/null && pwd -P) || return
                while [[ ! -e "$base/.git" ]]; do
                    parent="${base%/*}"; [[ -n "$parent" ]] || parent=/
                    [[ "$parent" == "$base" ]] && return
                    base="$parent"
                done
                mapfile -t COMPREPLY < <(cd -- "$base" && compgen -f -- "$cur")
            fi
        }
        complete -o filenames -F _gitrecent_complete gitrecent
        """;

    private const string Zsh = """
        # gitrecent zsh补全；compinit后source此文件。
        _gitrecent() {
            local cur="${words[CURRENT]}" word pending='' after=0 artifact=0 business=0 repo='' hasrepo=0 days=0 since=0 scope='' content=0 named=0
            local -a flags available
            flags=(--limit --days --since --author --first-parent --group --extensions --heatmap --range --files-only --net --staged --unstaged --untracked --renames --status --zero -0 --existing --json --quiet -q --verbose -v --no-color --completion --man --help -h --version -V --)
            for word in "${words[@]:1:$((CURRENT-2))}"; do
                (( after )) && continue
                if [[ -n "$pending" ]]; then pending=''; continue; fi
                case "$word" in
                    --) after=1 ;;
                    --completion) artifact=1; pending="$word" ;;
                    --completion=*|--man|--man=*) artifact=1 ;;
                    --days|--days=*) business=1; days=1; [[ "$word" == --days ]] && pending="$word" ;;
                    --since|--since=*) business=1; since=1; [[ "$word" == --since ]] && pending="$word" ;;
                    --staged-content) content=1; pending="$word" ;;
                    --staged-content=*) content=1 ;;
                    --repo) named=1; pending="$word" ;;
                    --repo=*) named=1 ;;
                    -q|--quiet|-v*|--verbose) business=1 ;;
                    --net|--staged|--unstaged|--untracked) business=1; scope="$word" ;;
                    --limit|--author|--group|--extensions|--range|--status) business=1; pending="$word" ;;
                    --limit=*|--author=*|--group=*|--extensions=*|--range=*|--first-parent|--first-parent=*|--heatmap|--heatmap=*|--files-only|--files-only=*|--net=*|--staged=*|--unstaged=*|--untracked=*|--renames|--renames=*|--status=*|--zero|--zero=*|-0|--existing|--existing=*|--json|--json=*) business=1 ;;
                    -*) ;;
                    *) if (( ! hasrepo )); then repo="$word"; hasrepo=1; fi ;;
                esac
            done
            if (( ! after )); then
                case "$pending" in
                    --repo) _path_files -/; return ;;
                    --completion) compadd -- bash zsh pwsh; return ;;
                    --group) compadd -- directory; return ;;
                    --status) compadd -- A M D R T AM; return ;;
                    '') ;;
                    *) return ;;
                esac
                case "$cur" in
                    --completion=*) compset -P '*='; compadd -- bash zsh pwsh; return ;;
                    --group=*) compset -P '*='; compadd -- directory; return ;;
                    --status=*) compset -P '*='; compadd -- A M D R T AM; return ;;
                    --limit=*|--days=*|--since=*|--author=*|--extensions=*|--range=*) return ;;
                esac
                if (( artifact )); then compadd -- --help -h; return; fi
                if (( content || named )); then
                    flags=(--no-color)
                    (( content )) || flags+=(--staged-content)
                    (( named )) || flags+=(--repo)
                    compadd -- "${flags[@]}"; return
                fi
                (( business || hasrepo )) || flags+=(--staged-content --repo)
                if [[ "$cur" == -* ]]; then
                    for word in "${flags[@]}"; do
                        (( business || hasrepo )) && [[ "$word" == --completion || "$word" == --man ]] && continue
                        (( days )) && [[ "$word" == --since ]] && continue
                        (( since )) && [[ "$word" == --days ]] && continue
                        [[ -n "$scope" && ( "$word" == --staged || "$word" == --unstaged || "$word" == --untracked || "$word" == --net ) ]] && continue
                        [[ "$scope" == --untracked && ( "$word" == --renames || "$word" == --status ) ]] && continue
                        available+=("$word")
                    done
                    compadd -- "${available[@]}"; return
                fi
            fi
            if (( ! after && ! hasrepo )); then _path_files -/; return 0; fi
            local base="${repo:-.}" parent
            [[ -d "$base" ]] || return
            base="${base:A}"
            while [[ ! -e "$base/.git" ]]; do
                parent="${base:h}"
                [[ "$parent" == "$base" ]] && return
                base="$parent"
            done
            _files -W "$base"
        }
        compdef _gitrecent gitrecent
        """;

    private const string Pwsh = """
        # gitrecent PowerShell补全；仅在当前会话点源，不写profile。
        Register-ArgumentCompleter -Native -CommandName gitrecent -ScriptBlock {
            param($wordToComplete,$commandAst,$cursorPosition)
            $elements=@($commandAst.CommandElements | Select-Object -Skip 1)
            if($wordToComplete -and $elements.Count -gt 0 -and $elements[-1].Extent.EndOffset -eq $cursorPosition){$elements=@($elements|Select-Object -SkipLast 1)}
            $tokens=@($elements|ForEach-Object{if($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]){$_.Value}else{$_.Extent.Text}})
            $pending='';$after=$false;$artifact=$false;$business=$false;$repo='';$hasrepo=$false;$days=$false;$since=$false
            $scope='';$content=$false;$named=$false
            foreach($token in $tokens){
                if($after){continue}
                if($pending){$pending='';continue}
                switch -Wildcard ($token){
                    '--' {$after=$true}
                    '--staged-content' {$content=$true;$pending=$token}
                    '--staged-content=*' {$content=$true}
                    '--repo' {$named=$true;$pending=$token}
                    '--repo=*' {$named=$true}
                    {$_ -in '--quiet','-q','--verbose','-v','-vv'} {$business=$true}
                    '--completion' {$artifact=$true;$pending=$token}
                    '--completion=*' {$artifact=$true}
                    '--man' {$artifact=$true}
                    '--man=*' {$artifact=$true}
                    '--days' {$business=$true;$days=$true;$pending=$token}
                    '--days=*' {$business=$true;$days=$true}
                    '--since' {$business=$true;$since=$true;$pending=$token}
                    '--since=*' {$business=$true;$since=$true}
                    {$_ -in '--net','--staged','--unstaged','--untracked'} {$scope=$token;$business=$true}
                    {$_ -in '--limit','--author','--group','--extensions','--range','--status'} {$business=$true;$pending=$token}
                    {$_ -match '^--(limit|author|group|extensions|range|first-parent|heatmap|json|files-only|net|staged|unstaged|untracked|renames|status|existing|zero)(=|$)|^-0$'} {$business=$true}
                    default {if(!$token.StartsWith('-') -and !$hasrepo){$repo=$token;$hasrepo=$true}}
                }
            }
            $values=$null;$prefix=''
            if(!$after){
                switch($pending){
                    '--repo' {[System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete) | Where-Object ResultType -eq ProviderContainer;return}
                    '--completion' {$values=@('bash','zsh','pwsh')}
                    '--group' {$values=@('directory')}
                    '--status' {$values=@('A','M','D','R','T','AM')}
                    '' {}
                    default {return}
                }
                if($wordToComplete -like '--completion=*'){$values=@('bash','zsh','pwsh');$prefix='--completion='}
                elseif($wordToComplete -like '--group=*'){$values=@('directory');$prefix='--group='}
                elseif($wordToComplete -like '--status=*'){$values=@('A','M','D','R','T','AM');$prefix='--status='}
                elseif($wordToComplete -match '^--(limit|days|since|author|extensions|range)='){return}
                if($null -eq $values){
                    if($artifact){$values=@('--help','-h')}
                    elseif($content -or $named){
                        $values=@('--no-color')
                        if(!$content){$values+='--staged-content'}
                        if(!$named){$values+='--repo'}
                    }
                    elseif($wordToComplete.StartsWith('-')){
                        $flags=@('--limit','--days','--since','--author','--first-parent','--group','--extensions','--heatmap','--range','--files-only','--net','--staged','--unstaged','--untracked','--renames','--status','--zero','-0','--existing','--json','--quiet','-q','--verbose','-v','--no-color','--completion','--man','--help','-h','--version','-V','--')
                        if(!$business -and !$hasrepo){$flags+=@('--staged-content','--repo')}
                        if($scope){$flags=$flags|Where-Object {$_ -notin '--staged','--unstaged','--untracked','--net'}}
                        if($scope -eq '--untracked'){$flags=$flags|Where-Object {$_ -notin '--renames','--status'}}
                        $values=@($flags|Where-Object{!(($business -or $hasrepo) -and $_ -in '--completion','--man') -and !($days -and $_ -eq '--since') -and !($since -and $_ -eq '--days')})
                    }
                }
            }
            if($null -ne $values){
                foreach($value in $values){$candidate=$prefix+$value;if($candidate.StartsWith($wordToComplete,[StringComparison]::Ordinal)){
                    [System.Management.Automation.CompletionResult]::new($candidate,$candidate,'ParameterValue',$candidate)
                }}
                return
            }
            if(!$after -and !$hasrepo){
                [System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete) | Where-Object ResultType -eq ProviderContainer
                return
            }
            try{
                $base=Get-Item -LiteralPath $(if($repo){$repo}else{'.'}) -ErrorAction Stop
                if(!$base.PSIsContainer){return}
                while(!(Test-Path -LiteralPath (Join-Path $base.FullName '.git'))){
                    $base=$base.Parent
                    if($null -eq $base){return}
                }
                $current=$wordToComplete.Trim("'").Trim('"')
                $parent='';$leaf=''
                if($current){$parent=Split-Path -Path $current -Parent;$leaf=Split-Path -Path $current -Leaf}
                $directory=if($parent){Join-Path $base.FullName $parent}else{$base.FullName}
                foreach($item in Get-ChildItem -LiteralPath $directory -Force -ErrorAction Stop){
                    if(!$item.Name.StartsWith($leaf,[StringComparison]::OrdinalIgnoreCase)){continue}
                    $candidate=if($parent){Join-Path $parent $item.Name}else{$item.Name}
                    if($item.PSIsContainer){$candidate+=[IO.Path]::DirectorySeparatorChar}
                    $quoted="'"+$candidate.Replace("'","''")+"'"
                    [System.Management.Automation.CompletionResult]::new($quoted,$item.Name,$(if($item.PSIsContainer){'ProviderContainer'}else{'ProviderItem'}),$item.FullName)
                }
            }catch [System.Management.Automation.ItemNotFoundException]{}catch [System.UnauthorizedAccessException]{}
        }
        """;
}
