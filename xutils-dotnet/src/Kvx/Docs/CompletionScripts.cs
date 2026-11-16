namespace Kvx;

/// <summary>
/// completion 子命令的三份手写静态补全模板（设计文档 §2.7）。
/// 生成方式裁决：静态模板脚本，不依赖 dotnet-suggest、不做每次 Tab 回调 kvx 的动态方案。
/// 脚本零运行时依赖、内容可审计、离线可用；漂移由 CompletionGuardTests 封堵。
/// 维护约定：任何命令面变更（新增/改名子命令、选项、枚举值）必须同步更新三份模板。
/// 三份脚本均不含机器特定路径，假定 kvx 在 PATH 中。本工具不把脚本写入 shell profile。
/// </summary>
internal static class CompletionScripts
{
    /// <summary>bash：complete -F 函数式补全，命令名位置由 -o default 回退默认文件名补全。</summary>
    public const string Bash = """
        # kvx bash 补全脚本（由 `kvx completion bash` 生成；假定 kvx 在 PATH 中）
        # 用法：kvx completion bash >> ~/.bashrc（或 source 本文件）
        _kvx_complete()
        {
            local cur prev subcmd
            cur="${COMP_WORDS[COMP_CWORD]}"
            prev="${COMP_WORDS[COMP_CWORD-1]}"

            local subcmds="inspect get diff completion man"
            local global_opts="--json --quiet -q --verbose -v --no-color --reveal --format --help -h --version -V"

            # 探测子命令：遍历已输入词，跳过前置选项（-* 开头）。
            # --format / --section 还要跳过紧随的值，保证 `kvx --format toml inspect <Tab>`
            # 不会把 toml 当成子命令。
            subcmd=""
            local i skip_next=0
            for ((i = 1; i < COMP_CWORD; i++)); do
                if [ "$skip_next" -eq 1 ]; then
                    skip_next=0
                    continue
                fi
                case "${COMP_WORDS[i]}" in
                    --format|--section) skip_next=1 ;;
                    -*)   ;;
                    *)    subcmd="${COMP_WORDS[i]}"; break ;;
                esac
            done

            # --format 的取值只有 toml / auto / yaml，且只给数据命令；工件命令不注册 --format。
            # --section 是自由节名，不按文件名补全。
            # 位置参数的路径交给 complete -o default，避免 IFS 把含空格的文件名再拆开。
            case "$prev" in
                --format)
                    case "$subcmd" in
                        completion|man) ;;
                        *) COMPREPLY=( $(compgen -W "toml auto yaml" -- "$cur") ) ;;
                    esac
                    return
                    ;;
                --section)
                    return
                    ;;
            esac

            if [ -z "$subcmd" ]; then
                COMPREPLY=( $(compgen -W "$subcmds $global_opts" -- "$cur") )
                return
            fi

            local opts="$global_opts"
            case "$subcmd" in
                inspect|diff) ;;
                get)        opts="$opts --section" ;;
                completion)
                    COMPREPLY=( $(compgen -W "bash zsh pwsh" -- "$cur") )
                    return
                    ;;
                # 工件命令不提供 --json / --format / --reveal
                man)        opts="--quiet -q --verbose -v --no-color --help -h --version -V" ;;
            esac

            case "$cur" in
                -*)
                    COMPREPLY=( $(compgen -W "$opts" -- "$cur") )
                    return
                    ;;
            esac
        }
        complete -F _kvx_complete -o default kvx

        """;

    /// <summary>zsh：原生 compdef 函数（不经 bashcompinit），补全范围与 bash 版一致。</summary>
    public const string Zsh = """
        # kvx zsh 补全脚本（由 `kvx completion zsh` 生成；假定 kvx 在 PATH 中）
        # 用法：source 本文件，或放入 $fpath 目录后 autoload
        _kvx()
        {
            local -a subcmds global_opts opts
            subcmds=(
                'inspect:列出键'
                'get:读取一个键'
                'diff:只读比较两份映射，最多一侧为 stdin'
                'completion:补全脚本生成'
                'man:Man 手册页输出'
            )
            global_opts=(
                '--json[机器可读输出]'
                '(-q --quiet)'{-q,--quiet}'[只输出结果本身]'
                '(-v --verbose)'{-v,--verbose}'[详细模式]'
                '--no-color[禁用颜色]'
                '--reveal[人类轨打印完整值]'
                '--format[输入方言]:dialect:(toml auto yaml)'
                '(-h --help)'{-h,--help}'[帮助]'
                '(-V --version)'{-V,--version}'[版本]'
            )

            # 探测子命令：遍历已输入词，跳过前置选项；--format / --section 跳过下一个词
            local subcmd='' w skip_next=0
            integer i
            for (( i = 2; i < CURRENT; i++ )); do
                if (( skip_next )); then
                    skip_next=0
                    continue
                fi
                w="${words[i]}"
                case "$w" in
                    --format|--section) skip_next=1 ;;
                    -*)   ;;
                    *)    subcmd="$w"; break ;;
                esac
            done

            if [[ -z "$subcmd" ]]; then
                _describe 'kvx subcommand' subcmds
                _arguments $global_opts
                return
            fi

            opts=($global_opts)
            case "$subcmd" in
                inspect|diff) ;;
                get)        opts+=('--section[节名]') ;;
                completion) _values 'shell' bash zsh pwsh; return ;;
                man)
                    local -a man_opts
                    man_opts=(
                        '(-q --quiet)'{-q,--quiet}'[只输出结果本身]'
                        '(-v --verbose)'{-v,--verbose}'[详细模式]'
                        '--no-color[禁用颜色]'
                        '(-h --help)'{-h,--help}'[帮助]'
                        '(-V --version)'{-V,--version}'[版本]'
                    )
                    _arguments $man_opts; return
                    ;;
            esac
            _arguments $opts '*:file:_files'
        }
        compdef _kvx kvx

        """;

    /// <summary>pwsh：Register-ArgumentCompleter -Native（面向 PowerShell 7+）。</summary>
    public const string Pwsh = """
        # kvx PowerShell 补全脚本（由 `kvx completion pwsh` 生成；面向 PowerShell 7+，假定 kvx 在 PATH 中）
        # 用法：kvx completion pwsh >> $PROFILE（或直接点源本文件）
        Register-ArgumentCompleter -Native -CommandName kvx -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)

            $subcommands = @('inspect', 'get', 'diff', 'completion', 'man')
            $globalOptions = @('--json', '--quiet', '-q', '--verbose', '-v', '--no-color', '--reveal', '--format', '--help', '-h', '--version', '-V')
            $commandOptions = @{
                'get' = @('--section')
            }

            $tokens = @($commandAst.CommandElements | ForEach-Object { $_.Extent.Text } | Select-Object -Skip 1)
            if ($wordToComplete -and $tokens.Count -gt 0 -and $tokens[-1] -eq $wordToComplete) {
                $tokens = @($tokens | Select-Object -SkipLast 1)
            }

            # 按序扫描 token，跳过前置选项。--format / --section 用 $skipNext 跳过值 token，
            # 避免把 toml 或节名误判为子命令。
            $subcommand = $null
            $skipNext = $false
            foreach ($token in $tokens) {
                if ($skipNext) { $skipNext = $false; continue }
                if ($token -eq '--format' -or $token -eq '--section') { $skipNext = $true; continue }
                if ($token.StartsWith('-')) { continue }
                if ($subcommands -contains $token) { $subcommand = $token }
                break
            }

            $artifactOptions = @('--quiet', '-q', '--verbose', '-v', '--no-color', '--help', '-h', '--version', '-V')
            $lastToken = if ($tokens.Count -gt 0) { $tokens[-1] } else { $null }
            # --format 的取值只有 toml / auto / yaml，且只给数据命令；--section 是自由节名，不给候选。
            $candidates =
                if ($lastToken -eq '--section') { @() }
                elseif ($lastToken -eq '--format') {
                    if ($subcommand -eq 'completion' -or $subcommand -eq 'man') { @() } else { @('toml', 'auto', 'yaml') }
                }
                elseif ($subcommand -eq 'completion') { @('bash', 'zsh', 'pwsh') }
                elseif ($subcommand -eq 'man') { $artifactOptions }
                elseif (-not $subcommand) { $subcommands + $globalOptions }
                elseif ($commandOptions.ContainsKey($subcommand)) { $globalOptions + $commandOptions[$subcommand] }
                else { $globalOptions }

            $candidates | Where-Object { $_ -like "$wordToComplete*" } | ForEach-Object {
                [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
            }
        }

        """;

    public const string ShellBash = "bash";
    public const string ShellZsh = "zsh";
    public const string ShellPwsh = "pwsh";

    /// <summary>
    /// 按 shell 名取模板（取值已由解析层 AcceptOnlyFromAmong 约束）。
    /// 行尾归一为 LF：原始字符串字面量携带源文件行尾（本仓库为 CRLF），
    /// 而 bash/zsh 脚本的消费端是 Unix shell，CR 会在 source 时产生 $'\r' 伪影。
    /// </summary>
    public static string For(string shell) => shell switch
    {
        ShellBash => Bash.ReplaceLineEndings("\n"),
        ShellZsh => Zsh.ReplaceLineEndings("\n"),
        ShellPwsh => Pwsh.ReplaceLineEndings("\n"),
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "unsupported completion shell"),
    };
}
