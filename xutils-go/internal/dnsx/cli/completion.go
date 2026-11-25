package cli

import (
	"fmt"
	"github.com/spf13/pflag"
	"io"
	"strings"
)

func handleCompletion(args []string, fs *pflag.FlagSet, shell string, stdout, stderr io.Writer) (int, bool) {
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
	if changed != 1 || fs.NArg() != 0 || fs.ArgsLenAtDash() >= 0 || occurrences != 1 {
		fmt.Fprintln(stderr, "dnsx: --completion 必须独立使用，例如 dnsx --completion bash")
		return 2, true
	}
	script, err := makeCompletion(shell, fs)
	if err != nil {
		fmt.Fprintln(stderr, "dnsx: "+err.Error())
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
	switch shell {
	case "bash":
		return fmt.Sprintf(`# dnsx Bash补全；只产生候选，不执行工具或探测命令。
_dnsx() {
 local cur="${COMP_WORDS[COMP_CWORD]}" prev="" i candidate words=""
 COMPREPLY=()
 if ((COMP_CWORD>0)); then prev="${COMP_WORDS[COMP_CWORD-1]}"; fi
 for ((i=1;i<COMP_CWORD;i++)); do
   [[ "${COMP_WORDS[i]}" == -- ]] && return 0
 done
 case "$prev" in
  --completion) words='bash zsh pwsh' ;;
  --type) words='A AAAA A,AAAA MX TXT NS CNAME PTR SOA' ;;
  --jobs) words='1 2 4 8 16 32 64' ;;
  --repeat) words='2 3 5 10' ;;
  --timeout|-t) words='100ms 500ms 1s 5s' ;;
  --server) return 0 ;;
  *) if [[ "$cur" == -* ]]; then words='%s'; else return 0; fi ;;
 esac
 for candidate in $words; do [[ "$candidate" == "$cur"* ]] && COMPREPLY+=("$candidate"); done
 return 0
}
complete -F _dnsx dnsx
`, flags), nil
	case "zsh":
		specs := []string{}
		fs.VisitAll(func(f *pflag.Flag) {
			if f.Hidden {
				return
			}
			suffix := "[选项]"
			switch f.Name {
			case "completion":
				suffix = "[生成补全]:shell:(bash zsh pwsh)"
			case "type":
				suffix = "[查询类型]:type:(A AAAA A,AAAA MX TXT NS CNAME PTR SOA)"
			case "jobs":
				suffix = "[查询并发]:jobs:(1 2 4 8 16 32 64)"
			case "repeat":
				suffix = "[查询次数]:repeat:(2 3 5 10)"
			case "timeout":
				suffix = "[查询预算]:timeout:(100ms 500ms 1s 5s)"
			case "server":
				suffix = "[指定服务器]:server:"
			}
			specs = append(specs, "'--"+f.Name+suffix+"'")
			if f.Shorthand != "" {
				specs = append(specs, "'-"+f.Shorthand+suffix+"'")
			}
		})
		return "#compdef dnsx\n_dnsx() {\n local i\n for ((i=2;i<CURRENT;i++)); do [[ ${words[i]} == -- ]] && return 0; done\n _arguments -s " + strings.Join(specs, " ") + " '*:显式名字:'\n}\ncompdef _dnsx dnsx\n", nil
	case "pwsh":
		quoted := []string{}
		for _, w := range words {
			quoted = append(quoted, "'"+w+"'")
		}
		return fmt.Sprintf(`# dnsx PowerShell补全；只读取命令文本，绝不执行AST。
Register-ArgumentCompleter -Native -CommandName dnsx -ScriptBlock {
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
  '--type' { $candidates=@('A','AAAA','A,AAAA','MX','TXT','NS','CNAME','PTR','SOA'); break }
  '--jobs' { $candidates=@('1','2','4','8','16','32','64'); break }
  '--repeat' { $candidates=@('2','3','5','10'); break }
  { $_ -in '--timeout','-t' } { $candidates=@('100ms','500ms','1s','5s'); break }
  '--server' { return }
  default { if ($wordToComplete.StartsWith('-')) { $candidates=@(%s) }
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
