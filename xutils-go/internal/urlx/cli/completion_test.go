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

func TestCompletionCLI(t *testing.T) {
	help, diag, status := runCLI("--help")
	if status != 0 || diag != "" || !strings.Contains(help, "\n  urlx --completion bash\n") {
		t.Fatal("缺少补全示例")
	}
	for shell, registration := range map[string]string{"bash": "complete -F _urlx urlx", "zsh": "compdef _urlx urlx", "pwsh": "Register-ArgumentCompleter -Native -CommandName urlx"} {
		r := &partialFailureReader{}
		script, diag, code := runCLIStdin(r, "--completion", shell)
		alt, diag2, code2 := runCLI("--completion=" + shell)
		if code != 0 || code2 != 0 || script != alt || diag != "" || diag2 != "" || r.sent || !strings.Contains(script, registration) || !strings.HasSuffix(script, "\n") || strings.Contains(script, "\r") {
			t.Fatalf("%s 生成错误 %d %d %q %q", shell, code, code2, diag, diag2)
		}
		for _, word := range []string{"encode", "decode", "join", "set", "--json", "--normalize", "--no-color", "--set", "--completion", "--quiet", "--verbose", "--help", "--version", "-q", "-v", "-h", "-V", "bash", "zsh", "pwsh"} {
			if !strings.Contains(script, word) {
				t.Errorf("%s 缺少 %q", shell, word)
			}
		}
	}
	const secret = "https://u:SYNTHETIC@example.invalid/?token=DO_NOT_PRINT"
	for _, args := range [][]string{
		{"--completion"}, {"--completion="}, {"--completion", "BASH"}, {"--completion", "pwsh", "--completion=zsh"},
		{"--json", "--completion", "bash"}, {"--completion", "bash", "--help"}, {"--version", "--completion", "zsh"},
		{"--completion", "bash", "--"}, {"--completion", "bash", "-"}, {"--completion", "bash", "--set", "k=v"},
		{"encode", "--completion", "bash"}, {"--completion", "pwsh", secret}, {"--completion", secret},
		{"--completion", "zsh", "--invalid=" + secret}, {"--invalid=" + secret, "--completion", "pwsh"},
	} {
		r := &partialFailureReader{}
		out, diag, code := runCLIStdin(r, args...)
		if code != 2 || out != "" || r.sent || !strings.Contains(diag, "--completion") || strings.Contains(diag, "SYNTHETIC") || strings.Contains(diag, "DO_NOT_PRINT") {
			t.Errorf("补全用法错误必须静默拒绝数据且不回显输入：%d %q %q", code, out, diag)
		}
	}
	for _, word := range []string{"--completion", "completion"} {
		if out, d, c := runCLI("encode", "--", word); c != 0 || d != "" || out != word+"\n" {
			t.Fatalf("字面量：%d %q %q", c, out, d)
		}
	}
}

// 普通测试从 CLI 直接取得脚本；产物验收明确传入优化二进制并校对字节。
func completionFixture(t *testing.T, shell string) string {
	t.Helper()
	dir := t.TempDir()
	script, diag, code := runCLI("--completion", shell)
	if code != 0 || diag != "" {
		t.Fatalf("脚本生成失败 %d %q", code, diag)
	}
	if binary := os.Getenv("URLX_TEST_BINARY"); binary != "" {
		ctx, cancel := context.WithTimeout(t.Context(), 10*time.Second)
		defer cancel()
		data, err := exec.CommandContext(ctx, binary, "--completion", shell).CombinedOutput()
		if err != nil || string(data) != script {
			t.Fatalf("实物 %s 补全与 CLI 不同：%v", shell, err)
		}
	}
	name, program := "urlx", "#!/bin/sh\n: > unexpected\n"
	if runtime.GOOS == "windows" {
		name, program = "urlx.cmd", "@echo off\r\ntype nul > unexpected\r\n"
	}
	for path, content := range map[string]string{name: program, "completion.ps1": script} {
		if err := os.WriteFile(filepath.Join(dir, path), []byte(content), 0700); err != nil {
			t.Fatal(err)
		}
	}
	t.Cleanup(func() {
		if _, err := os.Stat(filepath.Join(dir, "unexpected")); !os.IsNotExist(err) {
			t.Error("补全执行了命令或输入")
		}
	})
	return dir
}

func consumeCompletion(t *testing.T, dir, exe string, args ...string) {
	t.Helper()
	ctx, cancel := context.WithTimeout(t.Context(), 25*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, exe, args...)
	cmd.Dir = dir
	cmd.Env = append(os.Environ(), "PATH="+dir+string(os.PathListSeparator)+os.Getenv("PATH"))
	out, err := cmd.CombinedOutput()
	if strings.Contains(string(out), "SYNTHETIC") {
		t.Fatal("补全回显了敏感数据")
	}
	if err != nil || len(out) != 0 {
		t.Fatalf("%s 补全失败：%v %s", exe, err, out)
	}
}

func TestCompletionBashConsumer(t *testing.T) {
	exe := os.Getenv("URLX_BASH")
	if exe == "" && runtime.GOOS == "windows" {
		location, err := exec.Command("git", "--exec-path").Output()
		if err != nil {
			t.Fatal(err)
		}
		exe = filepath.Join(strings.TrimSpace(string(location)), "..", "..", "..", "bin", "bash.exe")
	}
	if exe == "" {
		exe = "bash"
	}
	dir := completionFixture(t, "bash")
	const script = `urlx() { : > unexpected; }
source ./completion.ps1 || exit 10
[[ $(complete -p urlx) == *'-F _urlx urlx'* ]] || exit 11
check() {
  local expected="$1"; shift
  COMP_WORDS=(urlx "$@"); COMP_CWORD=$#
  _urlx || exit 12
  [[ "${COMPREPLY[*]}" == "$expected" ]] || { printf '用例 %d 候选不符\n' "$BASH_LINENO"; exit 13; }
}
check encode en
check decode --json de
check --normalize join --norm
check --normalize set --norm
check '' encode --norm
check '' decode --se
check '' set --se
check --set 'https://u:SYNTHETIC@h/' --se
check '' --set --se
check '' --set a=b en
check --set --set a=b --se
check '' -- --se
check '' --json --co
check --completion --co
check zsh --completion z
check pwsh --completion = p
check --completion=bash --completion=b
check --normalize=false --normalize=f
check false --normalize = f
check '' '$(touch unexpected)'
check '' 'https://u:SYNTHETIC@example.invalid/'
`
	consumeCompletion(t, dir, exe, "--noprofile", "--norc", "-c", script)
}

func TestCompletionPowerShellConsumer(t *testing.T) {
	exe := os.Getenv("URLX_PWSH")
	if exe == "" {
		exe = "pwsh"
	}
	dir := completionFixture(t, "pwsh")
	const script = `$ErrorActionPreference='Stop'
. ./completion.ps1
function Test-Completion([string]$query,[string]$expected) {
  $m = (TabExpansion2 $query $query.Length).CompletionMatches
  $values = @($m | ForEach-Object { $_.CompletionText }) -join ' '
  if ($values -cne $expected) { throw "用例 $($MyInvocation.ScriptLineNumber) 候选错误，期望 $expected，得到 $values" }
}
Test-Completion 'urlx en' 'encode'
Test-Completion 'urlx --json jo' 'join'
Test-Completion 'urlx join --norm' '--normalize'
Test-Completion 'urlx set --norm' '--normalize'
Test-Completion 'urlx encode --norm' ''
Test-Completion 'urlx decode --se' ''
Test-Completion 'urlx set --se' ''
Test-Completion 'urlx --set --se' ''
Test-Completion 'urlx --set a=b --se' '--set'
Test-Completion 'urlx --set a=b en' ''
Test-Completion 'urlx -- --se' ''
Test-Completion 'urlx --json --co' ''
Test-Completion 'urlx --co' '--completion'
Test-Completion 'urlx --completion p' 'pwsh'
Test-Completion 'urlx --completion=b' '--completion=bash'
Test-Completion 'urlx --normalize=f' '--normalize=false'
Test-Completion 'urlx "https://u:SYNTHETIC@h/" --se' '--set'
Test-Completion 'urlx $(New-Item unexpected) --se' '--set'
Test-Completion 'urlx https://u:SYNTHETIC@h/' ''
`
	if err := os.WriteFile(filepath.Join(dir, "check.ps1"), []byte(script), 0600); err != nil {
		t.Fatal(err)
	}
	consumeCompletion(t, dir, exe, "-NoLogo", "-NoProfile", "-NonInteractive", "-File", "./check.ps1")
}

func TestCompletionZshConsumer(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Zsh PTY 在 Linux 实跑")
	}
	exe := os.Getenv("URLX_ZSH")
	if exe == "" {
		var err error
		exe, err = exec.LookPath("zsh")
		if err != nil {
			t.Skip("缺少 Zsh，完整验收须设置 URLX_ZSH")
		}
	}
	driver, err := filepath.Abs("../../../../scripts/tests/urlx-completion.py")
	if err != nil {
		t.Fatal(err)
	}
	dir := completionFixture(t, "zsh")
	consumeCompletion(t, dir, "python3", driver, exe, os.Getenv("URLX_ZSH_PREFIX"))
}
