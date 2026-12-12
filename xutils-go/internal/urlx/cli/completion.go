package cli

import (
	"fmt"
	"io"
	"strings"
)

// 生成脚本是独立管理动作。只接受单个选项，错误信息不引用传入的命令行。
func completionRequested(args []string) bool {
	for i := 0; i < len(args); i++ {
		switch args[i] {
		case "--":
			return false
		case "--set":
			i++ // --set 的下一个词是值。
		case "--completion":
			return true
		default:
			if strings.HasPrefix(args[i], "--completion=") {
				return true
			}
		}
	}
	return false
}

func writeCompletion(args []string, shell string, stdout, stderr io.Writer) int {
	script := ""
	if len(args) == 2 && args[0] == "--completion" || len(args) == 1 && strings.HasPrefix(args[0], "--completion=") {
		switch shell {
		case "bash":
			script = bashCompletion
		case "zsh":
			script = zshCompletion
		case "pwsh":
			script = pwshCompletion
		}
	}
	if script == "" {
		fmt.Fprintln(stderr, "urlx: 请单独使用 --completion bash、--completion zsh 或 --completion pwsh")
		return 2
	}
	if _, err := io.WriteString(stdout, script); err != nil {
		return 1
	}
	return 0
}

// 两种 Shell 共用候选逻辑。只对固定单词做字面前缀匹配，不使用 eval 或动态命令。
const shCandidates = `
  local token item mode='' pending='' prefix='' has_set=0 seen=0
  local bool=''
  local -a candidates
  for token in "${before[@]}"; do
    seen=$((seen+1))
    if [[ $pending == set ]]; then
      [[ $token == '=' ]] || pending=''
      continue
    fi
    if [[ $pending == shell ]]; then
      [[ $token == '=' ]] && continue
      return 0
    fi
    # Bash 默认将等号拆成单独的词。
    if [[ $pending == bool ]]; then
      pending=''
      continue
    fi
    if [[ -n $bool && $token == '=' ]]; then
      pending=bool
      continue
    fi
    bool=''
    case "$token" in
      --|--help|--version|-h|-V|--completion=*) return 0 ;;
      --completion) (( seen == 1 )) || return 0; pending=shell ;;
      --set) has_set=1; pending=set ;;
      --set=*) has_set=1 ;;
      --json|--no-color|--quiet|--normalize) bool=$token ;;
      -) [[ -n $mode ]] || mode=parse ;;
      -*) ;;
      *)
        if [[ -z $mode ]]; then
          case "$token" in
            encode|decode) mode=codec ;;
            join|set) mode=rebuild ;;
            *) mode=parse ;;
          esac
        fi ;;
    esac
  done
  [[ $pending == set ]] && return 0
  if [[ $pending == bool || ( -n $bool && $cur == '=' ) ]]; then
    [[ $bool == --normalize && $mode == codec ]] && return 0
    [[ $cur == '=' ]] && cur=''
    candidates=(true false)
  elif [[ $pending == shell ]]; then
    [[ $cur == '=' ]] && cur=''
    candidates=(bash zsh pwsh)
  elif [[ $cur == --completion=* && ${#before[@]} == 0 ]]; then
    prefix=--completion=
    cur=${cur#*=}
    candidates=(bash zsh pwsh)
  elif [[ $cur == --*=* ]]; then
    prefix=${cur%%=*}=
    case "$prefix" in
      --normalize=) [[ $mode == codec ]] && return 0 ;;
      --json=|--no-color=|--quiet=|--help=|--version=) ;;
      *) return 0 ;;
    esac
    cur=${cur#*=}
    candidates=(true false)
  elif [[ $cur == -* ]]; then
    candidates=(--json --quiet -q --verbose -v --no-color --help -h --version -V)
    [[ $mode == codec ]] || candidates+=(--normalize)
    [[ -n $mode && $mode != parse ]] || candidates+=(--set)
    (( ${#before[@]} )) || candidates+=(--completion)
  elif [[ -z $mode && $has_set == 0 ]]; then
    candidates=(encode decode join set)
  else
    return 0
  fi
  for item in "${candidates[@]}"; do
    [[ $item == "$cur"* ]] && matches+=("$prefix$item")
  done
`

const bashCompletion = `# urlx Bash 静态补全
_urlx() {
  local cur="${COMP_WORDS[COMP_CWORD]}"
  local -a before=("${COMP_WORDS[@]:1:COMP_CWORD-1}") matches=()
  COMPREPLY=()
` + shCandidates + `  COMPREPLY=("${matches[@]}")
  return 0
}
complete -F _urlx urlx
`

const zshCompletion = `#compdef urlx
_urlx() {
  emulate -L zsh
  local cur="$PREFIX"
  local -a before=("${(@)words[2,CURRENT-1]}") matches=()
` + shCandidates + `  (( ${#matches[@]} )) && compadd -Q -- "${matches[@]}"
  return 0
}
compdef _urlx urlx
`

const pwshCompletion = `# urlx PowerShell 静态补全
Register-ArgumentCompleter -Native -CommandName urlx,urlx.exe -ScriptBlock {
  param($wordToComplete, $commandAst, $cursorPosition)
  $mode = ''
  $pending = ''
  $hasSet = $false
  $count = 0
  $start = $cursorPosition - $wordToComplete.Length
  for ($i=1; $i -lt $commandAst.CommandElements.Count; $i++) {
    $node = $commandAst.CommandElements[$i]
    if ($node.Extent.StartOffset -ge $start) { break }
    $word = $node.Extent.Text
    if ($node -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $word = $node.Value }
    $count++
    if ($pending -eq 'set') { $pending = ''; continue }
    if ($pending -eq 'shell') { return }
    if ($word -cin '--','--help','-h','--version','-V' -or $word.StartsWith('--completion=')) { return }
    if ($word -ceq '--completion') {
      if ($count -ne 1) { return }
      $pending = 'shell'
      continue
    }
    if ($word -ceq '--set') { $hasSet = $true; $pending = 'set'; continue }
    if ($word.StartsWith('--set=')) { $hasSet = $true; continue }
    if (!$mode -and ($word -ceq '-' -or !$word.StartsWith('-'))) {
      if ($word -cin 'encode','decode') { $mode = 'codec' }
      elseif ($word -cin 'join','set') { $mode = 'rebuild' }
      else { $mode = 'parse' }
    }
  }
  $values = @()
  if ($pending -eq 'set') { return }
  if ($pending -eq 'shell') {
    $values = @('bash','zsh','pwsh')
  } elseif ($wordToComplete.StartsWith('--completion=') -and !$count) {
    $values = @('--completion=bash','--completion=zsh','--completion=pwsh')
  } elseif ($wordToComplete -cmatch '^--(json|quiet|no-color|help|version|normalize)=') {
    if ($mode -eq 'codec' -and $Matches[1] -eq 'normalize') { return }
    $values = @("--$($Matches[1])=true","--$($Matches[1])=false")
  } elseif ($wordToComplete.StartsWith('-')) {
    $values = @('--json','--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V')
    if ($mode -ne 'codec') { $values += '--normalize' }
    if (!$mode -or $mode -eq 'parse') { $values += '--set' }
    if (!$count) { $values += '--completion' }
  } elseif (!$mode -and !$hasSet) {
    $values = @('encode','decode','join','set')
  }
  foreach ($value in $values) {
    if ($value.StartsWith($wordToComplete,[StringComparison]::Ordinal)) {
      [System.Management.Automation.CompletionResult]::new($value,$value,'ParameterValue',$value)
    }
  }
}
`
