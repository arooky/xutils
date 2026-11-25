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
	bin := buildDnsx(t)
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
	bash := os.Getenv("DNSX_BASH")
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
dnsx() { printf 'unexpected' > "$DNSX_COMPLETION_CANARY"; }
COMP_WORDS=(dnsx --co); COMP_CWORD=1; _dnsx
[[ " ${COMPREPLY[*]} " == *' --completion '* ]] || exit 11
COMP_WORDS=(dnsx --completion z); COMP_CWORD=2; _dnsx
[[ "${COMPREPLY[*]}" == zsh ]] || exit 12
COMP_WORDS=(dnsx --type SO); COMP_CWORD=2; _dnsx
[[ "${COMPREPLY[*]}" == SOA ]] || exit 14
COMP_WORDS=(dnsx --jobs 6); COMP_CWORD=2; _dnsx
[[ "${COMPREPLY[*]}" == 64 ]] || exit 15
COMP_WORDS=(dnsx -- helper --co); COMP_CWORD=3; _dnsx
[[ ${#COMPREPLY[@]} == 0 ]] || exit 13
`
	driver := filepath.Join(dir, "consume.bash")
	if err := os.WriteFile(driver, []byte(script), 0600); err != nil {
		t.Fatal(err)
	}
	cmd := exec.CommandContext(ctx, bash, "--noprofile", "--norc", filepath.ToSlash(driver), filepath.ToSlash(path))
	marker := filepath.Join(dir, "unexpected-execution")
	cmd.Env = append(os.Environ(), "DNSX_COMPLETION_CANARY="+filepath.ToSlash(marker))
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
	zsh := os.Getenv("DNSX_ZSH")
	if zsh == "" {
		var err error
		zsh, err = exec.LookPath("zsh")
		if err != nil {
			t.Skip("设置DNSX_ZSH执行任务私有Zsh；三shell门禁不得跳过")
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
	if err := os.WriteFile(filepath.Join(dir, "dnsx"), raw, 0700); err != nil {
		t.Fatal(err)
	}
	marker := filepath.Join(dir, "unexpected-execution")
	driver, err := filepath.Abs(filepath.Join("..", "..", "..", "..", "scripts", "tests", "dnsx-completion.py"))
	if err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, python, driver, "--zsh", zsh, "--prefix", os.Getenv("DNSX_ZSH_PREFIX"), "--completion", path)
	cmd.Env = append(os.Environ(), "PATH="+dir+string(os.PathListSeparator)+os.Getenv("PATH"), "DNSX_COMPLETION_CANARY="+marker)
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
	pwsh := os.Getenv("DNSX_PWSH")
	var err error
	if pwsh == "" {
		pwsh, err = exec.LookPath("pwsh")
	}
	if err != nil {
		t.Fatal("必需PowerShell补全门禁缺少pwsh")
	}
	path, dir := completionFixture(t, "pwsh")
	helper := buildCompletionCanary(t)
	name := "dnsx"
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
$query='dnsx --co'
$completionResult=TabExpansion2 $query $query.Length
$completedValues=@($completionResult.CompletionMatches | ForEach-Object { $_.CompletionText })
if($completedValues -notcontains '--completion'){throw "未补出选项：$completedValues；程序=$((Get-Command dnsx).Source)；错误=$($Error[0])"}
$query='dnsx --completion z'
$completionResult=TabExpansion2 $query $query.Length
$completedValues=@($completionResult.CompletionMatches | ForEach-Object { $_.CompletionText })
if($completedValues -notcontains 'zsh'){throw "未补出shell：$completedValues"}
$query='dnsx --type SO'
$completionResult=TabExpansion2 $query $query.Length
if(@($completionResult.CompletionMatches.CompletionText) -notcontains 'SOA'){throw "未补出查询类型"}
`
	if err := os.WriteFile(driver, []byte(script), 0600); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, pwsh, "-NoProfile", "-NonInteractive", "-File", driver, path)
	cmd.Env = append(os.Environ(), "PATH="+dir+string(os.PathListSeparator)+os.Getenv("PATH"), "DNSX_COMPLETION_CANARY="+marker)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("PowerShell真实消费失败：exe=%s context=%v error=%v\n%s", pwsh, ctx.Err(), err, out)
	}
	if _, err := os.Stat(marker); !os.IsNotExist(err) {
		t.Fatal("补全执行了目标程序")
	}
}
