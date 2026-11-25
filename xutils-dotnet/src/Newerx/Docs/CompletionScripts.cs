namespace Newerx;
/// <summary>静态原生shell补全；不读取文件内容，不调用工具，不执行候选。</summary>
internal static class CompletionScripts
{
 internal static string For(string shell)=>ArtifactText.Normalize(shell switch
 {"bash"=>Bash,"zsh"=>Zsh,"pwsh"=>Pwsh,_=>throw new ArgumentOutOfRangeException(nameof(shell))});
 private const string Bash="""
# newerx Bash补全；source本文件，不修改profile，不执行工具或候选。
_newerx_quote() {
 local s="$1"
 s=${s//\'/\'\\\'\'}
 printf "'%s'" "$s"
}
_newerx_complete() {
 COMPREPLY=()
 local cur="${COMP_WORDS[COMP_CWORD]-}" mode='' need=0 shell_seen=0 inputs=0 after=0 business=0 bool_pending=0 duration_pending=0 recursive_mode=0 recursive_pending=0 word item i
 local -a flags=(--json --quiet -q --verbose -v --no-color --help -h --version -V --recursive --tolerance --completion --man)
 local -a meta=(--quiet -q --verbose -v --no-color --help -h --version -V)
 for ((i=1;i<COMP_CWORD;i++));do
  word="${COMP_WORDS[i]-}"
  if ((duration_pending));then [[ "$word" == = ]]||duration_pending=0;continue;fi
  if ((need));then [[ "$word" == = ]] || { need=0; shell_seen=1; };continue;fi
  if ((after));then inputs=$((inputs+1));continue;fi
  if ((bool_pending));then
   [[ "$word" != = ]]||continue
   bool_pending=0
   if ((recursive_pending));then
    [[ "$word" != [Ff][Aa][Ll][Ss][Ee] ]]||recursive_mode=0
    recursive_pending=0
   fi
   case "$word" in [Tt][Rr][Uu][Ee]|[Ff][Aa][Ll][Ss][Ee])continue;;esac
  fi
  case "$word" in
   --tolerance) business=1;duration_pending=1;;
   --tolerance=*) business=1;;
   --) after=1;;
   --completion) mode=completion;need=1;;
   --completion=*) mode=completion;shell_seen=1;;
   --man) mode=man;bool_pending=1;;
   --man=*) mode=man;;
   --recursive) business=1;bool_pending=1;recursive_mode=1;recursive_pending=1;;
   --recursive=[Ff][Aa][Ll][Ss][Ee]) business=1;recursive_mode=0;;
   --recursive=*) business=1;recursive_mode=1;;
   --json) business=1;bool_pending=1;;
   --json=*) business=1;;
   --quiet|-q|--no-color) bool_pending=1;;
   -) inputs=$((inputs+1));;
   -*) :;;
   *) inputs=$((inputs+1));;
  esac
 done
 if ((!after))&&[[ "$cur" == --tolerance=* ]];then
  for item in 500ms 1s 1m30s;do [[ "--tolerance=$item" != "$cur"* ]]||COMPREPLY+=("--tolerance=$item");done;return 0
 fi
 if ((duration_pending));then
  for item in 500ms 1s 1m30s;do [[ "$item" != "$cur"* ]]||COMPREPLY+=("$item");done;return 0
 fi
 if ((!after))&&[[ "$cur" == --completion=* ]];then
  ((inputs||business))&&return 0
  for item in bash zsh pwsh;do [[ "--completion=$item" != "$cur"* ]]||COMPREPLY+=("--completion=$item");done;return 0
 fi
 if [[ "$mode" == completion && "$shell_seen" == 0 && "$cur" != -* ]];then
  ((inputs||business))&&return 0
  for item in bash zsh pwsh;do [[ "$item" != "$cur"* ]]||COMPREPLY+=("$item");done;return 0
 fi
 if [[ -n "$mode" ]];then
  if ((inputs||business));then meta=(--help -h --version -V);fi
  for item in "${meta[@]}";do [[ -z "$cur" || "$item" != "$cur"* ]]||COMPREPLY+=("$item");done;return 0
 fi
 if ((!after))&&[[ "$cur" == -* ]];then
  for item in "${flags[@]}";do
   if ((inputs||business))&&[[ "$item" == --completion || "$item" == --man ]];then continue;fi
   [[ "$item" != "$cur"* ]]||COMPREPLY+=("$item")
  done
  return 0
 fi
 ((inputs<2))||return 0
 local search_dir=. leaf="$cur" f base show
 local -a matches=()
 if [[ "$cur" == */* ]];then search_dir="${cur%/*}";[[ -n "$search_dir" ]]||search_dir=/;leaf="${cur##*/}";fi
 if [[ "$leaf" == .* ]];then matches=("$search_dir"/.*);else matches=("$search_dir"/*);fi
 for f in "${matches[@]}";do
  [[ -e "$f" && ! -L "$f" ]]||continue
  (( !recursive_mode ))||[[ -d "$f" ]]||continue
  base="${f##*/}";[[ "$base" != . && "$base" != .. && "$base" == "$leaf"* ]]||continue
  if [[ "$cur" == */* ]];then show="${search_dir%/}/$base";else show="$base";[[ "$base" != -* ]]||show="./$base";fi
  COMPREPLY+=("$(_newerx_quote "$show")")
 done
 return 0
}
complete -F _newerx_complete newerx
""";
 private const string Zsh="""
# newerx Zsh补全；compinit后source，不修改profile，不执行工具或候选。
_newerx_collect() {
 reply=()
 local cur="${words[CURRENT]-}" mode='' need=0 shell_seen=0 inputs=0 after=0 business=0 bool_pending=0 duration_pending=0 recursive_mode=0 recursive_pending=0 word item i
 local -a flags=(--json --quiet -q --verbose -v --no-color --help -h --version -V --recursive --tolerance --completion --man)
 local -a meta=(--quiet -q --verbose -v --no-color --help -h --version -V)
 for ((i=2;i<CURRENT;i++));do
  word="${words[i]-}"
  if ((duration_pending));then [[ "$word" == = ]]||duration_pending=0;continue;fi
  if ((need));then need=0;shell_seen=1;continue;fi
  if ((after));then inputs=$((inputs+1));continue;fi
  if ((bool_pending));then
   [[ "$word" != = ]]||continue
   bool_pending=0
   if ((recursive_pending));then
    [[ "$word" != [Ff][Aa][Ll][Ss][Ee] ]]||recursive_mode=0
    recursive_pending=0
   fi
   case "$word" in [Tt][Rr][Uu][Ee]|[Ff][Aa][Ll][Ss][Ee])continue;;esac
  fi
  case "$word" in
   --tolerance) business=1;duration_pending=1;;
   --tolerance=*) business=1;;
   --) after=1;;
   --completion) mode=completion;need=1;;
   --completion=*) mode=completion;shell_seen=1;;
   --man) mode=man;bool_pending=1;;
   --man=*) mode=man;;
   --recursive) business=1;bool_pending=1;recursive_mode=1;recursive_pending=1;;
   --recursive=[Ff][Aa][Ll][Ss][Ee]) business=1;recursive_mode=0;;
   --recursive=*) business=1;recursive_mode=1;;
   --json) business=1;bool_pending=1;;
   --json=*) business=1;;
   --quiet|-q|--no-color) bool_pending=1;;
   -) inputs=$((inputs+1));;
   -*) :;;
   *) inputs=$((inputs+1));;
  esac
 done
 if ((!after))&&[[ "$cur" == --tolerance=* ]];then
  for item in 500ms 1s 1m30s;do [[ "--tolerance=$item" != "$cur"* ]]||reply+=("--tolerance=$item");done;return 0
 fi
 if ((duration_pending));then
  for item in 500ms 1s 1m30s;do [[ "$item" != "$cur"* ]]||reply+=("$item");done;return 0
 fi
 if ((!after))&&[[ "$cur" == --completion=* ]];then
  ((inputs||business))&&return 0
  for item in bash zsh pwsh;do [[ "--completion=$item" != "$cur"* ]]||reply+=("--completion=$item");done;return 0
 fi
 if [[ "$mode" == completion && "$shell_seen" == 0 && "$cur" != -* ]];then
  ((inputs||business))&&return 0
  for item in bash zsh pwsh;do [[ "$item" != "$cur"* ]]||reply+=("$item");done;return 0
 fi
 if [[ -n "$mode" ]];then
  if ((inputs||business));then meta=(--help -h --version -V);fi
  for item in "${meta[@]}";do [[ -z "$cur" || "$item" != "$cur"* ]]||reply+=("$item");done;return 0
 fi
 if ((!after))&&[[ "$cur" == -* ]];then
  for item in "${flags[@]}";do
   if ((inputs||business))&&[[ "$item" == --completion || "$item" == --man ]];then continue;fi
   [[ "$item" != "$cur"* ]]||reply+=("$item")
  done
  return 0
 fi
 ((inputs<2))||return 0
 local search_dir=. leaf="$cur" entry base show
 if [[ "$cur" == */* ]];then search_dir="${cur%/*}";[[ -n "$search_dir" ]]||search_dir=/;leaf="${cur##*/}";fi
 local -a names=()
 for entry in "$search_dir"/*(N) "$search_dir"/.*(N);do
  [[ ! -L "$entry" ]]||continue
  (( !recursive_mode ))||[[ -d "$entry" ]]||continue
  base="${entry:t}";[[ "$base" != . && "$base" != .. && "$base" == "$leaf"* ]]||continue;names+=("$base")
 done
 for base in "${(@ou)names}";do
  if [[ "$cur" == */* ]];then show="${search_dir%/}/$base";else show="$base";[[ "$base" != -* ]]||show="./$base";fi
  reply+=("${(qq)show}")
 done
 return 0
}
_newerx() {
 local -a reply
 _newerx_collect
 local item
 for item in "${reply[@]}";do compadd -U -- "${(Q)item}";done
 return 0
}
compdef _newerx newerx
""";
 private const string Pwsh="""
# newerx PowerShell补全；当前进程加载，不修改profile，不执行工具或候选。
Register-ArgumentCompleter -Native -CommandName newerx -ScriptBlock {
 param($wordToComplete,$commandAst,$cursorPosition)
 $flags=@('--json','--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V','--recursive','--tolerance','--completion','--man')
 $meta=@('--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V')
 $shells=@('bash','zsh','pwsh')
 $current=[string]$wordToComplete
 $tokens=$null;$errors=$null
 $prefixAst=[System.Management.Automation.Language.Parser]::ParseInput(('newerx '+$current),[ref]$tokens,[ref]$errors)
 if($prefixAst.EndBlock.Statements.Count -and $prefixAst.EndBlock.Statements[0].PipelineElements.Count){
  $elements=$prefixAst.EndBlock.Statements[0].PipelineElements[0].CommandElements
  if($elements.Count -gt 1 -and $elements[1] -is [System.Management.Automation.Language.StringConstantExpressionAst]){$current=$elements[1].Value}
 }
 $texts=New-Object System.Collections.Generic.List[string]
 for($index=1;$index -lt $commandAst.CommandElements.Count;$index++){
  $element=$commandAst.CommandElements[$index]
  if($element.Extent.StartOffset -ge $cursorPosition){continue}
  if($wordToComplete.Length -gt 0 -and $element.Extent.EndOffset -eq $cursorPosition){continue}
  $texts.Add($(if($element -is [System.Management.Automation.Language.StringConstantExpressionAst]){$element.Value}else{$element.Extent.Text}))
 }
 $mode='';$need=$false;$shellSeen=$false;$inputs=0;$after=$false;$business=$false;$boolPending=$false;$durationPending=$false;$recursiveMode=$false;$recursivePending=$false
 foreach($word in $texts){
  if($durationPending){$durationPending=$false;continue}
  if($need){$need=$false;$shellSeen=$true;continue}
  if($after){$inputs++;continue}
  if($boolPending){$boolPending=$false;if($recursivePending){if($word -eq 'false'){$recursiveMode=$false};$recursivePending=$false};if($word -in 'true','false'){continue}}
  if($word -eq '--tolerance'){$business=$true;$durationPending=$true;continue}
  if($word.StartsWith('--tolerance=')){$business=$true;continue}
  if($word -eq '--'){$after=$true;continue}
  if($word -eq '--completion'){$mode='completion';$need=$true;continue}
  if($word.StartsWith('--completion=')){$mode='completion';$shellSeen=$true;continue}
  if($word -eq '--man'){$mode='man';$boolPending=$true;continue}
  if($word.StartsWith('--man=')){$mode='man';continue}
  if($word -eq '--recursive'){$business=$true;$boolPending=$true;$recursiveMode=$true;$recursivePending=$true;continue}
  if($word.StartsWith('--recursive=')){$business=$true;$recursiveMode=$word -ne '--recursive=false';continue}
  if($word -eq '--json'){$business=$true;$boolPending=$true;continue}
  if($word -match '^--(?:json|recursive)='){$business=$true;continue}
  if($word -in '--quiet','-q','--no-color'){$boolPending=$true;continue}
  if($word -eq '-'){$inputs++;continue}
  if($word.StartsWith('-')){continue}
  $inputs++
 }
 if(!$after -and $current.StartsWith('--tolerance=')){
  foreach($item in '500ms','1s','1m30s'){$candidate='--tolerance='+$item;if($candidate.StartsWith($current,[StringComparison]::Ordinal)){[System.Management.Automation.CompletionResult]::new($candidate,$candidate,'ParameterValue',$candidate)}}
  return
 }
 if($durationPending){
  foreach($item in '500ms','1s','1m30s'){if($item.StartsWith($current,[StringComparison]::Ordinal)){[System.Management.Automation.CompletionResult]::new($item,$item,'ParameterValue',$item)}}
  return
 }
 if(!$after -and $current.StartsWith('--completion=')){
  if($inputs -gt 0 -or $business){return}
  foreach($item in $shells){$candidate='--completion='+$item;if($candidate.StartsWith($current,[StringComparison]::Ordinal)){[System.Management.Automation.CompletionResult]::new($candidate,$candidate,'ParameterValue',$candidate)}}
  return
 }
 if($mode -eq 'completion' -and !$shellSeen -and !$current.StartsWith('-')){
  if($inputs -gt 0 -or $business){return}
  foreach($item in $shells){if($item.StartsWith($current,[StringComparison]::Ordinal)){[System.Management.Automation.CompletionResult]::new($item,$item,'ParameterValue',$item)}}
  return
 }
 if($mode){
  if($inputs -gt 0 -or $business){$meta=@('--help','-h','--version','-V')}
  if($current.StartsWith('-')){foreach($item in $meta){if($item.StartsWith($current,[StringComparison]::Ordinal)){[System.Management.Automation.CompletionResult]::new($item,$item,'ParameterValue',$item)}}}
  return
 }
 if(!$after -and $current.StartsWith('-')){
  foreach($item in $flags){
   if(($inputs -gt 0 -or $business) -and $item -in '--completion','--man'){continue}
   if($item.StartsWith($current,[StringComparison]::Ordinal)){[System.Management.Automation.CompletionResult]::new($item,$item,'ParameterValue',$item)}
  }
  return
 }
 if($inputs -ge 2){return}
 $dir='.';$leaf=$current;$lastSep=[Math]::Max($current.LastIndexOf('/'),$current.LastIndexOf('\'))
 if($lastSep -ge 0){$dir=$current.Substring(0,$lastSep);if(!$dir){$dir=[string]$current[$lastSep]};$leaf=$current.Substring($lastSep+1)}
 $names=New-Object System.Collections.Generic.List[string]
 foreach($item in @(Get-ChildItem -LiteralPath $dir -Force -ErrorAction Ignore)){if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -and (!$recursiveMode -or $item.PSIsContainer)){$names.Add($item.Name)}}
 $names.Sort([StringComparer]::Ordinal)
 foreach($name in $names){
  if(!$name.StartsWith($leaf,[StringComparison]::Ordinal)){continue}
  if($lastSep -ge 0){$shown=$current.Substring(0,$lastSep+1)+$name}else{$shown=$name;if($name.StartsWith('-')){$shown='./'+$name}}
  $quoted="'"+($shown.Replace("'","''").Replace([string][char]0x2018,([string][char]0x2018+[char]0x2018)).Replace([string][char]0x2019,([string][char]0x2019+[char]0x2019)))+"'"
  [System.Management.Automation.CompletionResult]::new($quoted,$shown,'ParameterValue',$shown)
 }
}
""";
}
