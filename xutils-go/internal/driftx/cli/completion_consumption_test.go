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

func completionFixture(t *testing.T, shell string) (string, string) {
	t.Helper()
	bin := acceptanceBinary(t)
	cmd := exec.Command(bin, "--completion", shell)
	out, err := cmd.Output()
	if err != nil {
		t.Fatalf("生成补全：%v", err)
	}
	dir := t.TempDir()
	extension := shell
	if shell == "pwsh" {
		extension = "ps1"
	}
	path := filepath.Join(dir, "completion."+extension)
	if err := os.WriteFile(path, out, 0600); err != nil {
		t.Fatal(err)
	}
	return path, dir
}

func TestCompletionBashConsumer(t *testing.T) {
	bash := os.Getenv("DRIFTX_BASH")
	if bash == "" {
		if runtime.GOOS == "windows" {
			if location, err := exec.Command("git", "--exec-path").Output(); err == nil {
				candidate := filepath.Join(strings.TrimSpace(string(location)), "..", "..", "..", "bin", "bash.exe")
				if _, err := os.Stat(candidate); err == nil {
					bash = candidate
				}
			}
		}
	}
	if bash == "" {
		var err error
		bash, err = exec.LookPath("bash")
		if err != nil {
			t.Skip("本平台无Bash，完整补全门禁在Linux实跑")
		}
	}
	if runtime.GOOS == "windows" && strings.Contains(strings.ToLower(bash), "system32") {
		t.Skip("Windows系统Bash入口不是本机shell；三shell门禁在Linux实跑")
	}
	path, dir := completionFixture(t, "bash")
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	script := `source "$1"
driftx() { printf 'unexpected' > "$DRIFTX_COMPLETION_CANARY"; }
COMP_WORDS=(driftx ver); COMP_CWORD=1; _driftx
[[ "${COMPREPLY[*]}" == verify ]] || exit 15
COMP_WORDS=(driftx verify --p); COMP_CWORD=2; _driftx
[[ "${COMPREPLY[*]}" == --probe-version ]] || exit 16
COMP_WORDS=(driftx verify --scope); COMP_CWORD=2; _driftx
[[ ${#COMPREPLY[@]} == 0 ]] || exit 17
COMP_WORDS=(driftx --co); COMP_CWORD=1; _driftx
[[ " ${COMPREPLY[*]} " == *' --completion '* ]] || exit 11
COMP_WORDS=(driftx --completion z); COMP_CWORD=2; _driftx
[[ "${COMPREPLY[*]}" == zsh ]] || exit 12
COMP_WORDS=(driftx check --use-s); COMP_CWORD=2; _driftx
[[ "${COMPREPLY[*]}" == --use-snapshot-scope ]] || exit 14
COMP_WORDS=(driftx -- helper --co); COMP_CWORD=3; _driftx
[[ ${#COMPREPLY[@]} == 0 ]] || exit 13
`
	driver := filepath.Join(dir, "consume.bash")
	if err := os.WriteFile(driver, []byte(script), 0600); err != nil {
		t.Fatal(err)
	}
	cmd := exec.CommandContext(ctx, bash, "--noprofile", "--norc", filepath.ToSlash(driver), filepath.ToSlash(path))
	marker := filepath.Join(dir, "unexpected-execution")
	cmd.Env = append(os.Environ(), "DRIFTX_COMPLETION_CANARY="+filepath.ToSlash(marker))
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("Bash真实消费失败：%v\n%s", err, out)
	}
	if _, err := os.Stat(marker); !os.IsNotExist(err) {
		t.Fatal("Bash补全执行了目标")
	}
}

func TestCompletionZshConsumer(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Zsh真实消费在Linux门禁执行")
	}
	zsh := os.Getenv("DRIFTX_ZSH")
	if zsh == "" {
		var err error
		zsh, err = exec.LookPath("zsh")
		if err != nil {
			t.Skip("设置DRIFTX_ZSH执行任务私有Zsh；三shell门禁不得跳过")
		}
	}
	python, err := exec.LookPath("python3")
	if err != nil {
		t.Fatal("Zsh真实PTY门禁需要python3")
	}
	path, dir := completionFixture(t, "zsh")
	helper := buildCompletionCanary(t)
	raw, err := os.ReadFile(helper)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "driftx"), raw, 0700); err != nil {
		t.Fatal(err)
	}
	marker := filepath.Join(dir, "unexpected-execution")
	driver, err := filepath.Abs(filepath.Join("..", "..", "..", "..", "scripts", "tests", "driftx-completion.py"))
	if err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, python, driver, "--zsh", zsh, "--prefix", os.Getenv("DRIFTX_ZSH_PREFIX"), "--completion", path)
	cmd.Env = append(os.Environ(), "PATH="+dir+string(os.PathListSeparator)+os.Getenv("PATH"), "DRIFTX_COMPLETION_CANARY="+marker)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("Zsh真实TAB消费失败：%v\n%s", err, out)
	} else {
		t.Logf("%s", out)
	}
	if _, err := os.Stat(marker); !os.IsNotExist(err) {
		t.Fatal("Zsh补全执行了目标")
	}
}

func TestCompletionPowerShellConsumer(t *testing.T) {
	pwsh := os.Getenv("DRIFTX_PWSH")
	var err error
	if pwsh == "" {
		pwsh, err = exec.LookPath("pwsh")
	}
	if err != nil {
		t.Fatal("必需PowerShell补全门禁缺少pwsh")
	}
	path, dir := completionFixture(t, "pwsh")
	helper := buildCompletionCanary(t)
	name := "driftx"
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	raw, err := os.ReadFile(helper)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, name), raw, 0700); err != nil {
		t.Fatal(err)
	}
	marker := filepath.Join(dir, "unexpected-execution")
	driver := filepath.Join(dir, "consume.ps1")
	script := `param([string]$Completion)
$ErrorActionPreference='Stop'
. $Completion
$query='driftx ver'
if((TabExpansion2 $query $query.Length).CompletionMatches.CompletionText -notcontains 'verify'){throw '未补出 verify'}
$query='driftx verify --p'
if((TabExpansion2 $query $query.Length).CompletionMatches.CompletionText -notcontains '--probe-version'){throw '未补出版本选项'}
$query='driftx --co'
$completionResult=TabExpansion2 $query $query.Length
$completedValues=@($completionResult.CompletionMatches | ForEach-Object { $_.CompletionText })
if($completedValues -notcontains '--completion'){throw "未补出选项：$completedValues；程序=$((Get-Command driftx).Source)；错误=$($Error[0])"}
$query='driftx check --use-s'
$completionResult=TabExpansion2 $query $query.Length
if($completionResult.CompletionMatches.CompletionText -notcontains '--use-snapshot-scope'){throw '未补出范围复用选项'}
$query='driftx --completion z'
$completionResult=TabExpansion2 $query $query.Length
$completedValues=@($completionResult.CompletionMatches | ForEach-Object { $_.CompletionText })
if($completedValues -notcontains 'zsh'){throw "未补出shell：$completedValues"}
`
	if err := os.WriteFile(driver, []byte(script), 0600); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, pwsh, "-NoProfile", "-NonInteractive", "-File", driver, path)
	cmd.Env = append(os.Environ(), "PATH="+dir+string(os.PathListSeparator)+os.Getenv("PATH"), "DRIFTX_COMPLETION_CANARY="+marker)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("PowerShell真实消费失败：exe=%s context=%v error=%v\n%s", pwsh, ctx.Err(), err, out)
	}
	if _, err := os.Stat(marker); !os.IsNotExist(err) {
		t.Fatal("补全执行了目标程序")
	}
}
