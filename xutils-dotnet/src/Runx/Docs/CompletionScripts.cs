namespace Runx;

/// <summary>只使用shell公开补全API；不执行runx、候选命令或读取记录内容。</summary>
internal static class CompletionScripts
{
    internal static string For(string shell) => (shell switch
    {
        "bash" => Bash, "zsh" => Zsh, "pwsh" => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell)),
    }).ReplaceLineEndings("\n");

    private const string Bash = """
        # runx bash补全；source后只注册当前会话。
        _runx_complete() {
          COMPREPLY=()
          local cur="${COMP_WORDS[COMP_CWORD]}" word pending='' mode=root after=0 child=0 dir=0 artifact=0
          for word in "${COMP_WORDS[@]:1:COMP_CWORD-1}"; do
            if (( after )); then child=1; continue; fi
            if [[ -n "$pending" ]]; then [[ "$word" == = ]] && continue; pending=''; continue; fi
            case "$word" in
              --) after=1 ;;
              --completion) pending=--completion; artifact=1 ;;
              --completion=*|--man|--man=*) artifact=1 ;;
              --out|--timeout|--tail-bytes|--stream|--offset|--limit|--drift-report|--which-before|--which-after) pending="$word" ;;
              --*=*|-*) ;;
              show|output|compare) if [[ "$mode" == root ]]; then mode="$word"; else dir=$((dir+1)); fi ;;
              *) dir=$((dir+1)) ;;
            esac
          done
          if (( after )); then
            if (( ! child )); then mapfile -t COMPREPLY < <(compgen -c -- "$cur"); fi
            return
          fi
          local prefix='' value="$cur"
          if [[ "$cur" == --*=* ]]; then pending="${cur%%=*}"; prefix="$pending="; value="${cur#*=}"; fi
          case "$pending" in
            --completion) mapfile -t COMPREPLY < <(compgen -W 'bash zsh pwsh' -- "$value") ;;
            --stream) mapfile -t COMPREPLY < <(compgen -W 'stdout stderr' -- "$value") ;;
            --drift-report|--which-before|--which-after) mapfile -t COMPREPLY < <(compgen -f -- "$value"); compopt -o filenames 2>/dev/null ;;
            --out) mapfile -t COMPREPLY < <(compgen -d -- "$value"); compopt -o filenames 2>/dev/null ;;
            --timeout|--tail-bytes|--offset|--limit) return ;;
            *)
              (( artifact )) && return
              local flags='--json --quiet -q --verbose -v --no-color --help -h'
              case "$mode" in
                root) flags="$flags --version -V --out --timeout --tee --env --context --tail-bytes --dry-run --completion --man -- show output compare" ;;
                show) flags="$flags --tail-bytes" ;;
                compare) flags="$flags --text-diff --byte-diff --drift-report --which-before --which-after" ;;
                output) flags="$flags --stream --offset --limit --raw" ;;
              esac
              if [[ "$cur" == -* || "$mode" == root ]]; then mapfile -t COMPREPLY < <(compgen -W "$flags" -- "$cur"); fi
              if [[ "$cur" != -* && "$mode" != root && ( "$dir" == 0 || ( "$mode" == compare && "$dir" == 1 ) ) ]]; then
                mapfile -t COMPREPLY < <(compgen -d -- "$cur"); compopt -o filenames 2>/dev/null
              fi ;;
          esac
          if [[ -n "$prefix" ]]; then local i; for i in "${!COMPREPLY[@]}"; do COMPREPLY[$i]="$prefix${COMPREPLY[$i]}"; done; fi
        }
        complete -F _runx_complete runx
        """;

    private const string Zsh = """
        #compdef runx
        _runx_complete() {
          local word pending='' mode=root after=0 child=0 dir=0 artifact=0 i
          for (( i=2; i<CURRENT; i++ )); do
            word="$words[i]"
            if (( after )); then child=1; continue; fi
            if [[ -n "$pending" ]]; then pending=''; continue; fi
            case "$word" in
              --) after=1 ;;
              --completion) pending=--completion; artifact=1 ;;
              --completion=*|--man|--man=*) artifact=1 ;;
              --out|--timeout|--tail-bytes|--stream|--offset|--limit|--drift-report|--which-before|--which-after) pending="$word" ;;
              --*=*|-*) ;;
              show|output|compare) if [[ "$mode" == root ]]; then mode="$word"; else dir=$((dir+1)); fi ;;
              *) dir=$((dir+1)) ;;
            esac
          done
          if (( after )); then (( ! child )) && _command_names; return; fi
          if [[ "$PREFIX" == --*=* ]]; then pending="${PREFIX%%=*}"; compset -P '*='; fi
          case "$pending" in
            --completion) compadd -- bash zsh pwsh; return ;;
            --stream) compadd -- stdout stderr; return ;;
            --drift-report|--which-before|--which-after) _files; return ;;
            --out) _files -/; return ;;
            --timeout|--tail-bytes|--offset|--limit) return ;;
          esac
          (( artifact )) && return
          local -a flags=(--json --quiet -q --verbose -v --no-color --help -h)
          case "$mode" in
            root) flags+=(--version -V --out --timeout --tee --env --context --tail-bytes --dry-run --completion --man -- show output compare) ;;
            show) flags+=(--tail-bytes) ;;
            compare) flags+=(--text-diff --byte-diff --drift-report --which-before --which-after) ;;
            output) flags+=(--stream --offset --limit --raw) ;;
          esac
          if [[ "$PREFIX" == -* || "$mode" == root ]]; then compadd -- $flags; fi
          if [[ "$PREFIX" != -* && "$mode" != root && ( "$dir" == 0 || ( "$mode" == compare && "$dir" == 1 ) ) ]]; then _files -/; fi
        }
        compdef _runx_complete runx
        """;

    private const string Pwsh = """
        # runx原生补全，只注册当前PowerShell会话。
        Register-ArgumentCompleter -Native -CommandName runx -ScriptBlock {
          param($wordToComplete, $commandAst, $cursorPosition)
          $pending=''; $mode='root'; $after=$false; $child=$false; $dir=0; $artifact=$false
          $elements=@($commandAst.CommandElements | Select-Object -Skip 1 | Where-Object { $_.Extent.EndOffset -lt $cursorPosition })
          if($elements.Count -and $wordToComplete -and $elements[-1].Extent.EndOffset -eq $cursorPosition-1 -and $elements[-1].Extent.Text -eq $wordToComplete){$elements=@($elements | Select-Object -SkipLast 1)}
          foreach($e in $elements){
            $word=if($e -is [System.Management.Automation.Language.StringConstantExpressionAst]){$e.Value}else{$e.Extent.Text}
            if($after){$child=$true;continue}
            if($pending){$pending='';continue}
            if($word -eq '--'){$after=$true;continue}
            if($word -eq '--completion'){$pending=$word;$artifact=$true;continue}
            if($word -match '^--completion=|^--man(?:=|$)'){$artifact=$true;continue}
            if($word -in @('--out','--timeout','--tail-bytes','--stream','--offset','--limit','--drift-report','--which-before','--which-after')){$pending=$word;continue}
            if($word.StartsWith('-')){continue}
            if($mode -eq 'root' -and $word -in @('show','output','compare')){$mode=$word}else{$dir++}
          }
          if($after){return}
          $prefix='';$value=$wordToComplete
          if($wordToComplete -match '^(--[^=]+)=(.*)$'){$pending=$Matches[1];$prefix=$pending+'=';$value=$Matches[2]}
          $options=@();$paths=$false
          switch($pending){
            '--completion' {$options=@('bash','zsh','pwsh')}
            '--stream' {$options=@('stdout','stderr')}
            {$_ -in @('--drift-report','--which-before','--which-after')} {
              foreach($file in [System.Management.Automation.CompletionCompleters]::CompleteFilename($value)){
                [System.Management.Automation.CompletionResult]::new($prefix+$file.CompletionText,$file.ListItemText,$file.ResultType,$file.ToolTip)
              }
              return
            }
            '--out' {$paths=$true}
            {$_ -in @('--timeout','--tail-bytes','--offset','--limit')} {return}
            default {
              if($artifact){return}
              $options=@('--json','--quiet','-q','--verbose','-v','--no-color','--help','-h')
              if($mode -eq 'root'){$options+=@('--version','-V','--out','--timeout','--tee','--env','--context','--tail-bytes','--dry-run','--completion','--man','--','show','output','compare')}
              elseif($mode -eq 'compare'){$options+=@('--text-diff','--byte-diff','--drift-report','--which-before','--which-after')}elseif($mode -eq 'show'){$options+='--tail-bytes'}else{$options+=@('--stream','--offset','--limit','--raw')}
              if(!$value.StartsWith('-') -and $mode -ne 'root'){$options=@();$paths=($dir -eq 0 -or ($mode -eq 'compare' -and $dir -eq 1))}
            }
          }
          if($paths){
            [System.Management.Automation.CompletionCompleters]::CompleteFilename($value) |
              Where-Object ResultType -eq ProviderContainer | ForEach-Object {$_}
            return
          }
          foreach($candidate in $options){
            if($candidate.StartsWith($value,[System.StringComparison]::OrdinalIgnoreCase)){
              [System.Management.Automation.CompletionResult]::new($prefix+$candidate,$candidate,'ParameterValue',$candidate)
            }
          }
        }
        """;
}
