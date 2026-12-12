package cli

import (
	"fmt"
	"io"
	"strings"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/core"
)

// 只为独立请求生成脚本，不把位置路径或用户输入插入脚本。
func writeCompletion(args []string, fs *pflag.FlagSet, shell string, out, diag io.Writer) int {
	if !(len(args) == 2 && args[0] == "--completion" || len(args) == 1 && strings.HasPrefix(args[0], "--completion=")) {
		fmt.Fprintln(diag, "sizex: --completion 必须单独使用，不能与其他参数混用")
		return core.ExitUsage
	}
	var flags []string
	fs.VisitAll(func(f *pflag.Flag) {
		if f.Hidden {
			return
		}
		flags = append(flags, "--"+f.Name)
		if f.Shorthand != "" {
			flags = append(flags, "-"+f.Shorthand)
		}
	})
	switch shell {
	case "bash":
		fmt.Fprintf(out, bashCompletion, strings.Join(flags, " "))
	case "zsh":
		fmt.Fprintf(out, zshCompletion, strings.Join(flags, " "))
	case "pwsh":
		fmt.Fprintf(out, pwshCompletion, strings.Join(flags, " "))
	default:
		fmt.Fprintln(diag, "sizex: --completion 请选择 bash、zsh 或 pwsh")
		return core.ExitUsage
	}
	return core.ExitOK
}

const bashCompletion = `# sizex 静态补全
_sizex() {
  local cur="${COMP_WORDS[COMP_CWORD]}" prev="${COMP_WORDS[COMP_CWORD-1]}" candidate i
  local -a choices
  COMPREPLY=()
  for ((i=1; i<COMP_CWORD; i++)); do
    if [[ "${COMP_WORDS[i]}" == -- ]]; then return 0; fi
  done
  case "$prev" in
    --completion) choices=(bash zsh pwsh) ;;
    --top-by) choices=(bytes allocated) ;;
    --jobs|--max-depth|-d|--max-visited|--top-files|--exclude) return 0 ;;
    *) [[ "$cur" == -* ]] || return 0; choices=(%s) ;;
  esac
  for candidate in "${choices[@]}"; do
    if [[ "$candidate" == "$cur"* ]]; then COMPREPLY+=("$candidate"); fi
  done
}
complete -o default -F _sizex sizex sizex.exe
`

const zshCompletion = `#compdef sizex sizex.exe
_sizex() {
  local i
  for ((i=2; i<CURRENT; i++)); do
    if [[ "${words[i]}" == -- ]]; then _files; return; fi
  done
  case "${words[CURRENT-1]}" in
    --completion) compadd -- bash zsh pwsh ;;
    --top-by) compadd -- bytes allocated ;;
    --jobs|--max-depth|-d|--max-visited|--top-files|--exclude) return 0 ;;
    *) if [[ "$PREFIX" == -* ]]; then compadd -- %s; else _files; fi ;;
  esac
}
compdef _sizex sizex sizex.exe
`

const pwshCompletion = `# sizex 静态补全
Register-ArgumentCompleter -Native -CommandName sizex,sizex.exe -ScriptBlock {
  param($wordToComplete,$commandAst,$cursorPosition)
  $before = @($commandAst.CommandElements | Where-Object {
    $_.Extent.EndOffset -le ($cursorPosition - $wordToComplete.Length)
  } | ForEach-Object { $_.Extent.Text })
  if ($before -contains '--') { return }
  switch -CaseSensitive ($before[-1]) {
    '--completion' { $choices = 'bash','zsh','pwsh'; break }
    '--top-by' { $choices = 'bytes','allocated'; break }
    { $_ -cin '--jobs','--max-depth','-d','--max-visited','--top-files','--exclude' } { return }
    default {
      if (!$wordToComplete.StartsWith('-')) { return }
      $choices = '%s'.Split(' ')
    }
  }
  foreach ($item in $choices) {
    if ($item.StartsWith($wordToComplete,[StringComparison]::Ordinal)) {
      [System.Management.Automation.CompletionResult]::new($item,$item,'ParameterValue',$item)
    }
  }
}
`
