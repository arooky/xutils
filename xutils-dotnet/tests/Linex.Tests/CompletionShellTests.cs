using System.Diagnostics;
using System.Text;
using Linex;

namespace Linex.Tests;

/// <summary>
/// 在临时 shell 里加载补全，检查候选和参数边界。不修改 profile。
/// 本机没有对应 shell 时跳过，不把缺失当成通过以外的门禁。
/// </summary>
public class CompletionShellTests
{
    private static readonly string[] Files =
    [
        "plain.txt",
        "a b.txt",
        "semi;.txt",
        "dol$lar.txt",
        "tick`x.txt",
        "par(en).txt",
        "quo'te.txt",
        "smart\u2018left\u2019right.txt",
        "中文-\U0001F680.txt",
    ];

    [ToolFact("pwsh")]
    public void Pwsh_LoadsCandidatesAndBoundaries()
    {
        string output = RunShell(ToolLocator.Find("pwsh")!, CompletionScripts.For("pwsh"), "pwsh.ps1", PwshDriver, ["-NoProfile", "-NonInteractive", "-File"]);
        AssertCases(output, quotedPaths: true, nativeFallback: true);
    }

    [ToolFact("bash")]
    public void Bash_LoadsCandidatesAndBoundaries()
    {
        string output = RunShell(ToolLocator.Find("bash")!, CompletionScripts.For("bash"), "bash.sh", BashDriver, ["--noprofile", "--norc"]);
        AssertCases(output, quotedPaths: true);
        Assert.Contains("_linex_complete", output, StringComparison.Ordinal);
    }

    [ToolFact("zsh")]
    public void Zsh_LoadsCandidatesAndBoundaries()
    {
        string output = RunShell(ToolLocator.Find("zsh")!, CompletionScripts.For("zsh"), "zsh.zsh", ZshDriver, ["-f"]);
        AssertCases(output, quotedPaths: true);
        Assert.Contains("_linex", output, StringComparison.Ordinal);
    }

    private static string RunShell(string shell, string scriptBody, string driverName, string driverBody, IReadOnlyList<string> prefix)
    {
        using var dir = new FixtureDir();
        string script = Path.Combine(dir.Root, "linex-completion.ps1");
        string driver = Path.Combine(dir.Root, driverName);
        File.WriteAllText(driver, driverBody.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), new UTF8Encoding(false));
        File.WriteAllText(script, scriptBody, new UTF8Encoding(false));

        var start = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in prefix)
        {
            start.ArgumentList.Add(arg);
        }

        start.ArgumentList.Add(driverName);
        start.ArgumentList.Add("linex-completion.ps1");
        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"无法启动 {shell}");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), stderr);
        Assert.True(process.ExitCode == 0, $"{shell} 退出 {process.ExitCode}\n{stderr}\n{stdout}");
        return stdout;
    }

    private static void AssertCases(string output, bool quotedPaths, bool nativeFallback = false)
    {
        Dictionary<string, List<(string Raw, string Value)>> cases = Parse(output);
        List<(string Raw, string Value)> root = cases["root"];
        foreach (string file in Files)
        {
            (string Raw, string Value) hit = Assert.Single(root, item => Bare(item.Value) == file);
            if (quotedPaths)
            {
                Assert.StartsWith("'", hit.Raw, StringComparison.Ordinal);
            }
        }

        Assert.Contains(root, item => item.Value is "./man" or ".\\man");
        Assert.Contains(root, item => item.Value is "./completion" or ".\\completion");
        Assert.Contains(root, item => item.Raw == "completion" && item.Value == "completion");
        Assert.Contains(root, item => item.Raw == "man" && item.Value == "man");
        Assert.DoesNotContain(root, item => item.Raw == "semi;.txt" || item.Raw == "dol$lar.txt" || item.Raw == "par(en).txt");

        foreach (string blocked in new[] { "longer", "ext", "extensions" })
        {
            if (nativeFallback)
            {
                Assert.Empty(cases["callback-" + blocked]);
                Assert.All(cases[blocked], item => Assert.True(item.Value.StartsWith("./", StringComparison.Ordinal) || item.Value.StartsWith(@".\", StringComparison.Ordinal), item.Raw));
            }
            else Assert.DoesNotContain(cases[blocked], item => Files.Contains(Bare(item.Value)) || Bare(item.Value) is "man" or "completion");
        }

        Assert.Contains(cases["after"], item => Bare(item.Value) == "plain.txt");
        Assert.Contains(cases["histogram"], item => Bare(item.Value) == "plain.txt");
        Assert.Equal(["bash", "pwsh", "zsh"], cases["shells"].Select(item => item.Value).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["bash"], cases["shellprefix"].Select(item => item.Value).ToArray());
        foreach (string name in new[] { "shelldone", "man" })
        {
            if (nativeFallback)
            {
                Assert.Empty(cases["callback-" + name]);
                Assert.All(cases[name], item => Assert.True(item.Value.StartsWith("./", StringComparison.Ordinal) || item.Value.StartsWith(@".\", StringComparison.Ordinal), item.Raw));
            }
            else AssertNoPaths(cases[name]);
        }
    }

    private static void AssertNoPaths(List<(string Raw, string Value)> items)
    {
        Assert.DoesNotContain(
            items,
            item => Files.Contains(Bare(item.Value))
                || Bare(item.Value) is "man" or "completion"
                || item.Value is "./man" or ".\\man" or "./completion" or ".\\completion");
    }

    private static Dictionary<string, List<(string Raw, string Value)>> Parse(string output)
    {
        var cases = new Dictionary<string, List<(string Raw, string Value)>>(StringComparer.Ordinal);
        List<(string Raw, string Value)>? current = null;
        foreach (string line in output.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith("CASE ", StringComparison.Ordinal))
            {
                current = [];
                cases[line[5..]] = current;
                continue;
            }

            if (line == "END")
            {
                current = null;
                continue;
            }

            if (current is null || !line.StartsWith("ITEM ", StringComparison.Ordinal))
            {
                continue;
            }

            string rest = line["ITEM ".Length..];
            int space = rest.IndexOf(' ');
            Assert.True(space > 0, line);
            string raw = Encoding.UTF8.GetString(Convert.FromBase64String(rest[..space]));
            string encodedValue = rest[(space + 1)..];
            string value = encodedValue.Length == 0
                ? ""
                : Encoding.UTF8.GetString(Convert.FromBase64String(encodedValue));
            current.Add((raw, value));
        }

        return cases;
    }

    private static string Bare(string value)
    {
        if (value.StartsWith("./", StringComparison.Ordinal) || value.StartsWith(".\\", StringComparison.Ordinal))
        {
            return value[2..];
        }

        return value;
    }

    private sealed class FixtureDir : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("linex-complete-").FullName;

        public FixtureDir()
        {
            foreach (string name in Files)
            {
                File.WriteAllText(Path.Combine(Root, name), "a\n", new UTF8Encoding(false));
            }

            File.WriteAllText(Path.Combine(Root, "man"), "hello\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(Root, "completion"), "abc\n", new UTF8Encoding(false));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private const string BashDriver = """
        source "$1"
        printf 'REG %s\n' "$(complete -p linex)"
        run() {
            local name="$1"
            shift
            COMP_WORDS=("$@")
            COMP_CWORD=$((${#COMP_WORDS[@]} - 1))
            COMPREPLY=()
            _linex_complete
            printf 'CASE %s\n' "$name"
            local item raw val
            for item in "${COMPREPLY[@]}"; do
                raw=$(printf '%s' "$item" | base64 | tr -d '\n\r')
                eval "set -- $item"
                val=$(printf '%s' "$1" | base64 | tr -d '\n\r')
                printf 'ITEM %s %s\n' "$raw" "$val"
            done
            printf 'END\n'
        }
        run root linex ""
        run longer linex --longer-than ""
        run ext linex -e ""
        run extensions linex --extensions ""
        run after linex --longer-than 3 ""
        run shells linex completion ""
        run shellprefix linex completion b
        run shelldone linex completion bash ""
        run man linex man ""
        run histogram linex --histogram ""
        """;

    private const string ZshDriver = """
        autoload -U compinit
        compinit -u
        source "$1"
        print -r -- "REG ${_comps[linex]-missing}"
        run() {
            local name="$1"
            shift
            words=("$@")
            CURRENT=$#words
            reply=()
            _linex_collect
            print -r -- "CASE $name"
            local item raw val
            for item in "${reply[@]}"; do
                raw=$(printf '%s' "$item" | base64 | tr -d '\n\r')
                eval "set -- $item"
                val=$(printf '%s' "$1" | base64 | tr -d '\n\r')
                print -r -- "ITEM $raw $val"
            done
            print -r -- END
        }
        run root linex ""
        run longer linex --longer-than ""
        run ext linex -e ""
        run extensions linex --extensions ""
        run after linex --longer-than 3 ""
        run shells linex completion ""
        run shellprefix linex completion b
        run shelldone linex completion bash ""
        run man linex man ""
        run histogram linex --histogram ""
        """;

    private const string PwshDriver = """
        param([string]$ScriptPath)
        # 私有spy仍调用真实公开注册cmdlet；同时保留实际callback，以区分零候选与宿主文件回退。
        $script:RegistrationCmdlet=Get-Command Register-ArgumentCompleter -CommandType Cmdlet
        function Register-ArgumentCompleter {
            param([switch]$Native,[string[]]$CommandName,[scriptblock]$ScriptBlock)
            $script:LinexCallback=$ScriptBlock
            & $script:RegistrationCmdlet @PSBoundParameters
        }
        . (Join-Path $PSScriptRoot $ScriptPath)
        Remove-Item Function:Register-ArgumentCompleter
        function Show-Case([string]$name, [string]$line, [bool]$Direct=$false) {
            if($Direct){
                $tokens=$null;$errors=$null
                $ast=[System.Management.Automation.Language.Parser]::ParseInput($line,[ref]$tokens,[ref]$errors)
                $command=$ast.EndBlock.Statements[0].PipelineElements[0]
                $matches=@(& $script:LinexCallback '' $command $line.Length)
            }else{
                $result = [System.Management.Automation.CommandCompletion]::CompleteInput($line, $line.Length, $null)
                $matches=@($result.CompletionMatches)
            }
            Write-Output "CASE $name"
            foreach ($match in $matches) {
                $text = [string]$match.CompletionText
                $raw = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text))
                $valueText = ''
                $tokens = $null
                $errors = $null
                $ast = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
                if (-not $errors -or @($errors).Count -eq 0) {
                    $statements = @($ast.EndBlock.Statements)
                    if ($statements.Count -eq 1 -and $statements[0] -is [System.Management.Automation.Language.PipelineAst]) {
                        $element = $statements[0].PipelineElements[0]
                        if ($element -is [System.Management.Automation.Language.CommandExpressionAst] -and
                            $element.Expression -is [System.Management.Automation.Language.StringConstantExpressionAst]) {
                            $valueText = $element.Expression.Value
                        }
                        elseif ($element -is [System.Management.Automation.Language.CommandAst]) {
                            $valueText = $element.GetCommandName()
                        }
                    }
                }
                $value = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($valueText))
                Write-Output "ITEM $raw $value"
            }
            Write-Output 'END'
        }
        Show-Case 'root' 'linex '
        Show-Case 'longer' 'linex --longer-than '
        Show-Case 'ext' 'linex -e '
        Show-Case 'extensions' 'linex --extensions '
        Show-Case 'after' 'linex --longer-than 3 '
        Show-Case 'shells' 'linex completion '
        Show-Case 'shellprefix' 'linex completion b'
        Show-Case 'shelldone' 'linex completion bash '
        Show-Case 'man' 'linex man '
        Show-Case 'histogram' 'linex --histogram '
        Show-Case 'callback-longer' 'linex --longer-than ' $true
        Show-Case 'callback-ext' 'linex -e ' $true
        Show-Case 'callback-extensions' 'linex --extensions ' $true
        Show-Case 'callback-shelldone' 'linex completion bash ' $true
        Show-Case 'callback-man' 'linex man ' $true
        """;
}
