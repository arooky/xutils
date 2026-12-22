package cli

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"
)

// LOGX_BIN 可指定优化实物。普通测试自行编译，以同一入口生成三种脚本。
func TestLogxCompletionConsumers(t *testing.T) {
	bin := os.Getenv("LOGX_BIN")
	if bin == "" {
		bin = filepath.Join(t.TempDir(), "logx")
		if runtime.GOOS == "windows" {
			bin += ".exe"
		}
		if out, err := exec.Command("go", "build", "-o", bin, "../../../cmd/logx").CombinedOutput(); err != nil {
			t.Fatalf("构建 Logx 失败：%v %s", err, out)
		}
	}
	dir := t.TempDir()
	name := "logx"
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	// PATH 首位放入同名探针，补全过程一旦运行目标就留下证据。
	if out, err := exec.Command("go", "build", "-o", filepath.Join(dir, name), "./testdata/completioncanary").CombinedOutput(); err != nil {
		t.Fatalf("构建补全探针失败：%v %s", err, out)
	}
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		t.Run(shell, func(t *testing.T) {
			exe := os.Getenv("LOGX_" + strings.ToUpper(shell))
			if shell == "zsh" && runtime.GOOS == "windows" {
				t.Skip("Zsh PTY 在 Linux 原生验收")
			}
			if shell == "bash" && runtime.GOOS == "windows" && exe == "" {
				if path, e := exec.Command("git", "--exec-path").Output(); e == nil {
					gitBash := filepath.Join(strings.TrimSpace(string(path)), "..", "..", "..", "bin", "bash.exe")
					if _, e := os.Stat(gitBash); e == nil {
						exe = gitBash
					}
				}
			}
			if exe == "" {
				var err error
				exe, err = exec.LookPath(shell)
				if err != nil || shell == "bash" && runtime.GOOS == "windows" && strings.Contains(strings.ToLower(exe), "system32") {
					if shell != "pwsh" && os.Getenv("LOGX_BIN") == "" {
						t.Skipf("本地无 %s，优化实物验收必须提供", shell)
					}
					t.Fatalf("请设置 LOGX_%s 指向原生 Shell", strings.ToUpper(shell))
				}
			}
			ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
			defer cancel()
			data, err := exec.CommandContext(ctx, bin, "--completion", shell).Output()
			if err != nil {
				t.Fatal(err)
			}
			save := func(file, content string) string {
				path := filepath.Join(dir, file)
				if err := os.WriteFile(path, []byte(content), 0600); err != nil {
					t.Fatal(err)
				}
				return filepath.ToSlash(path)
			}
			var cmd *exec.Cmd
			switch shell {
			case "bash":
				cmd = exec.CommandContext(ctx, exe, "--noprofile", "--norc", save("probe.bash", bashProbe), save("completion.bash", string(data)))
			case "pwsh":
				cmd = exec.CommandContext(ctx, exe, "-NoProfile", "-NonInteractive", "-File", save("probe.ps1", pwshProbe), save("completion.ps1", string(data)))
			case "zsh":
				script, err := filepath.Abs("testdata/completion-zsh.py")
				if err != nil {
					t.Fatal(err)
				}
				cmd = exec.CommandContext(ctx, "python3", script, exe, save("completion.zsh", string(data)))
			}
			marker := filepath.Join(dir, "unexpected-"+shell)
			cmd.Dir = dir
			cmd.Env = append(os.Environ(), "PATH="+dir+string(os.PathListSeparator)+os.Getenv("PATH"), "LOGX_COMPLETION_CANARY="+marker)
			if out, err := cmd.CombinedOutput(); err != nil {
				t.Fatalf("%s 实际加载补全失败：%v %s", exe, err, out)
			}
			if _, err := os.Stat(marker); !os.IsNotExist(err) {
				t.Fatal("补全时运行了 logx")
			}
		})
	}
}

const bashProbe = `source "$1" || exit 10
complete -p logx | grep -q -- '-F _logx' || exit 11
COMP_WORDS=(logx --complet); COMP_CWORD=1; _logx
[[ "${COMPREPLY[*]}" == --completion ]] || exit 12
COMP_WORDS=(logx --group-b); COMP_CWORD=1; _logx
[[ "${COMPREPLY[*]}" == --group-by ]] || exit 17
COMP_WORDS=(logx --group-w); COMP_CWORD=1; _logx
[[ "${COMPREPLY[*]}" == --group-with ]] || exit 21
COMP_WORDS=(logx --ratio-f); COMP_CWORD=1; _logx
[[ "${COMPREPLY[*]}" == --ratio-field ]] || exit 22
COMP_WORDS=(logx --ratio-field --lev); COMP_CWORD=2; _logx
[[ ${#COMPREPLY[@]} == 0 ]] || exit 23
COMP_WORDS=(logx --buck); COMP_CWORD=1; _logx
[[ "${COMPREPLY[*]}" == --bucket ]] || exit 19
COMP_WORDS=(logx --compare-w); COMP_CWORD=1; _logx
[[ "${COMPREPLY[*]}" == --compare-window ]] || exit 20
COMP_WORDS=(logx --top); COMP_CWORD=1; _logx
[[ "${COMPREPLY[*]}" == --top ]] || exit 18
COMP_WORDS=(logx --completion z); COMP_CWORD=2; _logx
[[ "${COMPREPLY[*]}" == zsh ]] || exit 13
COMP_WORDS=(logx --input-format j); COMP_CWORD=2; _logx
[[ "${COMPREPLY[*]}" == jsonl ]] || exit 14
COMP_WORDS=(logx --level er); COMP_CWORD=2; _logx
[[ "${COMPREPLY[*]}" == error ]] || exit 16
COMP_WORDS=(logx -- --complet); COMP_CWORD=2; _logx
[[ ${#COMPREPLY[@]} == 0 ]] || exit 15
`

const pwshProbe = `param([string]$Script)
$ErrorActionPreference='Stop'
. $Script
function Test-Candidate([string]$query,[string]$candidate,[bool]$expected){
  $result=TabExpansion2 $query $query.Length
  $items=@($result.CompletionMatches | ForEach-Object { $_.CompletionText })
  if (($items -ccontains $candidate) -ne $expected) { throw "$query 补全异常 $items" }
}
Test-Candidate 'logx --complet' '--completion' $true
Test-Candidate 'logx --group-b' '--group-by' $true
Test-Candidate 'logx --group-w' '--group-with' $true
Test-Candidate 'logx --ratio-f' '--ratio-field' $true
Test-Candidate 'logx --ratio-field --lev' '--level' $false
Test-Candidate 'logx --buck' '--bucket' $true
Test-Candidate 'logx --compare-w' '--compare-window' $true
Test-Candidate 'logx --top' '--top' $true
Test-Candidate 'logx --completion z' 'zsh' $true
Test-Candidate 'logx --input-format j' 'jsonl' $true
Test-Candidate 'logx --level er' 'error' $true
Test-Candidate 'logx -- --complet' '--completion' $false
`
