package cli

import (
	"fmt"
	"github.com/spf13/pflag"
	"io"
	"strings"
)

// 先就近验证三shell消费；三个真实消费者形成稳定重复行为后再提取。
func handleCompletion(args []string, fs *pflag.FlagSet, shell string, stdout, stderr io.Writer) (int, bool) {
	if !fs.Changed("completion") {
		return 0, false
	}
	changed := 0
	fs.Visit(func(*pflag.Flag) { changed++ })
	occurrences := 0
	for _, arg := range args {
		if arg == "--completion" || strings.HasPrefix(arg, "--completion=") {
			occurrences++
		}
	}
	if changed != 1 || fs.NArg() != 0 || fs.ArgsLenAtDash() >= 0 || occurrences != 1 {
		fmt.Fprintln(stderr, "waitx: --completion 必须独立使用，例如 waitx --completion bash")
		return 2, true
	}
	script, err := makeCompletion(shell, fs)
	if err != nil {
		fmt.Fprintln(stderr, "waitx: "+err.Error())
		return 2, true
	}
	if _, err := io.WriteString(stdout, script); err != nil {
		markOutputError(stdout)
		fmt.Fprintf(stderr, "waitx: 无法写入补全脚本：%v\n", err)
		return 1, true
	}
	return 0, true
}
func makeCompletion(shell string, fs *pflag.FlagSet) (string, error) {
	flags := []string{}
	fs.VisitAll(func(flag *pflag.Flag) {
		if flag.Hidden {
			return
		}
		flags = append(flags, "--"+flag.Name)
		if flag.Shorthand != "" {
			flags = append(flags, "-"+flag.Shorthand)
		}
	})
	flagWords := strings.Join(flags, " ")
	const kinds = "file tcp http pid unix name udp"
	switch shell {
	case "bash":
		return fmt.Sprintf(`# waitx Bash补全：source本文件后生效，不运行目标命令。
_waitx() {
  local cur="${COMP_WORDS[COMP_CWORD]}" prev="" candidate i
  COMPREPLY=()
  if ((COMP_CWORD > 0)); then prev="${COMP_WORDS[COMP_CWORD-1]}"; fi
  for ((i=1; i<COMP_CWORD; i++)); do
    if [[ "${COMP_WORDS[i]}" == -- ]]; then return 0; fi
  done
  local words=""
  case "$prev" in
    --completion) words='bash zsh pwsh' ;;
    --method) words='GET HEAD' ;;
    --timeout|-t) words='30s 1m 0' ;;
    --interval|-i|--stable-for) words='500ms 1s 2s' ;;
    --contains|--header|--user|--expect-status) return 0 ;;
    *)
      if [[ "$cur" == -* ]]; then words='%s'
      elif ((COMP_CWORD == 1)); then words='%s'
      fi ;;
  esac
  if [[ -n "$words" ]]; then
    while IFS= read -r candidate; do COMPREPLY+=("$candidate"); done < <(compgen -W "$words" -- "$cur")
  elif [[ "$prev" == file || "$prev" == unix ]]; then
    while IFS= read -r candidate; do COMPREPLY+=("$candidate"); done < <(compgen -f -- "$cur")
  fi
}
complete -F _waitx waitx waitx.exe
`, flagWords, kinds), nil
	case "zsh":
		return fmt.Sprintf(`#compdef waitx waitx.exe
# waitx Zsh补全，不运行目标命令。
_waitx() {
  local cur="${words[CURRENT]}" prev="${words[CURRENT-1]}" i
  local -a candidates
  for ((i=2; i<CURRENT; i++)); do
    if [[ "${words[i]}" == -- ]]; then return 0; fi
  done
  case "$prev" in
    --completion) candidates=(bash zsh pwsh) ;;
    --method) candidates=(GET HEAD) ;;
    --timeout|-t) candidates=(30s 1m 0) ;;
    --interval|-i|--stable-for) candidates=(500ms 1s 2s) ;;
    --contains|--header|--user|--expect-status) return 0 ;;
    *)
      if [[ "$cur" == -* ]]; then candidates=(%s)
      elif ((CURRENT == 2)); then candidates=(%s)
      elif [[ "$prev" == file || "$prev" == unix ]]; then _files; return
      fi ;;
  esac
  if ((${#candidates})); then compadd -- "${candidates[@]}"; fi
}
compdef _waitx waitx waitx.exe
`, flagWords, kinds), nil
	case "pwsh":
		quoted := []string{}
		for _, flag := range flags {
			quoted = append(quoted, "'"+strings.ReplaceAll(flag, "'", "''")+"'")
		}
		return fmt.Sprintf(`# waitx PowerShell补全：点源本文件后生效，不运行目标命令。
Register-ArgumentCompleter -Native -CommandName waitx,waitx.exe -ScriptBlock {
  param($wordToComplete,$commandAst,$cursorPosition)
  $elements=@($commandAst.CommandElements | Where-Object { $_.Extent.StartOffset -lt $cursorPosition })
  $words=@($elements | ForEach-Object {
    if ($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $_.Value } else { $_.Extent.Text }
  })
  if ($words -contains '--') { return }
  $previous=''
  if ($wordToComplete -ne '' -and $words.Count -gt 1) { $previous=$words[-2] }
  elseif ($wordToComplete -eq '' -and $words.Count -gt 0) { $previous=$words[-1] }
  $candidates=@()
  switch ($previous) {
    '--completion' { $candidates=@('bash','zsh','pwsh'); break }
    '--method' { $candidates=@('GET','HEAD'); break }
    { $_ -in '--timeout','-t' } { $candidates=@('30s','1m','0'); break }
    { $_ -in '--interval','-i','--stable-for' } { $candidates=@('500ms','1s','2s'); break }
    { $_ -in '--contains','--header','--user','--expect-status' } { return }
    default {
      if ($wordToComplete.StartsWith('-')) { $candidates=@(%s) }
      elseif ($words.Count -le 2) { $candidates=@('file','tcp','http','pid','unix','name','udp') }
    }
  }
  foreach ($candidate in $candidates) {
    if ($candidate.StartsWith($wordToComplete,[StringComparison]::OrdinalIgnoreCase)) {
      [System.Management.Automation.CompletionResult]::new($candidate,$candidate,'ParameterValue',$candidate)
    }
  }
}
`, strings.Join(quoted, ",")), nil
	default:
		return "", fmt.Errorf("未知补全类型 %q；请选择 bash、zsh 或 pwsh", shell)
	}
}
