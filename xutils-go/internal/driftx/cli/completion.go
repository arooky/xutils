package cli

import (
	"fmt"
	"github.com/spf13/pflag"
	"io"
	"strings"
)

func handleCompletion(args []string, cmd string, fs *pflag.FlagSet, shell string, stdout, stderr io.Writer) (int, bool) {
	if !fs.Changed("completion") {
		return 0, false
	}
	changed := 0
	fs.Visit(func(*pflag.Flag) { changed++ })
	occurrences := 0
	for _, a := range args {
		if a == "--completion" || strings.HasPrefix(a, "--completion=") {
			occurrences++
		}
	}
	if changed != 1 || cmd != "" || fs.NArg() != 0 || fs.ArgsLenAtDash() >= 0 || occurrences != 1 {
		fmt.Fprintln(stderr, "driftx: --completion 必须独立使用，例如 driftx --completion bash")
		return 2, true
	}
	script, err := makeCompletion(shell, fs)
	if err != nil {
		fmt.Fprintln(stderr, "driftx: "+err.Error())
		return 2, true
	}
	_, err = io.WriteString(stdout, script)
	if err != nil {
		return 1, true
	}
	return 0, true
}

func makeCompletion(shell string, fs *pflag.FlagSet) (string, error) {
	words := []string{}
	fs.VisitAll(func(f *pflag.Flag) {
		if !f.Hidden {
			words = append(words, "--"+f.Name)
			if f.Shorthand != "" {
				words = append(words, "-"+f.Shorthand)
			}
		}
	})
	flags := strings.Join(words, " ")
	var verifyWords []string
	fs.VisitAll(func(f *pflag.Flag) {
		if verifyFlag(f.Name) {
			verifyWords = append(verifyWords, "--"+f.Name)
			if f.Shorthand != "" {
				verifyWords = append(verifyWords, "-"+f.Shorthand)
			}
		}
	})
	verifyFlags := strings.Join(verifyWords, " ")
	switch shell {
	case "bash":
		return fmt.Sprintf(`# driftx Bash补全；只产生候选，不执行工具或探测命令。
_driftx() {
 local cur="${COMP_WORDS[COMP_CWORD]}" prev="" action="" i candidate words=""
 COMPREPLY=()
 if ((COMP_CWORD>0)); then prev="${COMP_WORDS[COMP_CWORD-1]}"; fi
 for ((i=1;i<COMP_CWORD;i++)); do
   [[ "${COMP_WORDS[i]}" == -- ]] && return 0
   case "${COMP_WORDS[i]}" in snapshot|diff|check|verify) action="${COMP_WORDS[i]}" ;; esac
 done
 case "$prev" in
  --completion) words='bash zsh pwsh' ;;
  --scope) words='path tools env' ;;
  --tools-file|--vars-file) while IFS= read -r candidate; do COMPREPLY+=("$candidate"); done < <(compgen -f -- "$cur"); return 0 ;;
  *) if [[ "$cur" == -* ]]; then if [[ "$action" == verify ]]; then words='%s'; else words='%s'; fi; elif [[ -z "$action" ]]; then words='snapshot diff check verify'; else while IFS= read -r candidate; do COMPREPLY+=("$candidate"); done < <(compgen -f -- "$cur"); return 0; fi ;;
 esac
 for candidate in $words; do
   [[ "$candidate" == --use-snapshot-scope && ( "$action" == diff || "$action" == snapshot ) ]] && continue
   [[ "$candidate" == "$cur"* ]] && COMPREPLY+=("$candidate")
 done
 return 0
}
complete -F _driftx driftx
`, verifyFlags, flags), nil
	case "zsh":
		specs := []string{}
		checkOptions := ""
		fs.VisitAll(func(f *pflag.Flag) {
			if f.Hidden {
				return
			}
			suffix := "[选项]"
			switch f.Name {
			case "completion":
				suffix = "[生成补全]:shell:(bash zsh pwsh)"
			case "scope":
				suffix = "[选择范围]:scope:(path tools env)"
			case "tools-file", "vars-file":
				suffix = "[读取清单]:file:_files"
			}
			if f.Name == "use-snapshot-scope" {
				checkOptions = "'--" + f.Name + suffix + "'"
				return
			}
			specs = append(specs, "'--"+f.Name+suffix+"'")
			if f.Shorthand != "" {
				specs = append(specs, "'-"+f.Shorthand+suffix+"'")
			}
		})
		return "#compdef driftx\n_driftx() {\n local i\n for ((i=2;i<CURRENT;i++)); do [[ ${words[i]} == -- ]] && return 0; done\n if (( ${words[(Ie)verify]} )); then _arguments -s " + strings.Join(verifyWords, " ") + " '*:要求文件:_files'; return; fi\n local -a extra\n if (( ! ${words[(Ie)snapshot]} && ! ${words[(Ie)diff]} )); then extra=(" + checkOptions + "); fi\n _arguments -s $extra " + strings.Join(specs, " ") + " '1:任务:(snapshot diff check verify)' '*:快照文件:_files'\n}\ncompdef _driftx driftx\n", nil
	case "pwsh":
		quoted := []string{}
		for _, w := range words {
			quoted = append(quoted, "'"+w+"'")
		}
		return fmt.Sprintf(`# driftx PowerShell补全；只读取命令文本，绝不执行AST。
Register-ArgumentCompleter -Native -CommandName driftx -ScriptBlock {
 param($wordToComplete,$commandAst,$cursorPosition)
 $words=@($commandAst.CommandElements | Where-Object { $_.Extent.StartOffset -lt $cursorPosition } | ForEach-Object {
 if ($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $_.Value } else { $_.Extent.Text }
 })
 if ($words -contains '--') { return }
 $previous=''
 if ($wordToComplete -ne '' -and $words.Count -gt 1) { $previous=$words[-2] }
 elseif ($wordToComplete -eq '' -and $words.Count -gt 0) { $previous=$words[-1] }
 $candidates=@()
 switch ($previous) {
  '--completion' { $candidates=@('bash','zsh','pwsh'); break }
  '--scope' { $candidates=@('path','tools','env'); break }
  { $_ -in '--tools-file','--vars-file' } { return }
  default { if ($wordToComplete.StartsWith('-')) { $candidates=@(%s); if ($words -contains 'verify') { $candidates='%s'.Split(' ') } }
            elseif (-not ($words | Where-Object { $_ -in 'snapshot','diff','check','verify' })) { $candidates=@('snapshot','diff','check','verify') } }
 }
 foreach ($candidate in $candidates) {
  if ($candidate -eq '--use-snapshot-scope' -and ($words -contains 'snapshot' -or $words -contains 'diff')) { continue }
  if ($candidate.StartsWith($wordToComplete,[StringComparison]::OrdinalIgnoreCase)) {
   [System.Management.Automation.CompletionResult]::new($candidate,$candidate,'ParameterValue',$candidate)
  }
 }
}
`, strings.Join(quoted, ","), verifyFlags), nil
	default:
		return "", fmt.Errorf("未知补全类型 %q；请选择 bash、zsh 或 pwsh", shell)
	}
}
