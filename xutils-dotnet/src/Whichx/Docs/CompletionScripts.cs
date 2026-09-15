namespace Whichx;

/// <summary>
/// completion 子命令的三份手写静态补全模板（设计文档 §2.6 completion）。
/// 生成方式裁决：静态模板脚本，不依赖 dotnet-suggest、不做每次 Tab 回调 whichx 的动态方案；
/// 脚本零运行时依赖、内容可审计、离线可用，漂移风险由命令面守护测试封堵（CompletionGuardTests）。
/// 维护约定：任何命令面变更（新增/改名子命令、选项、枚举值）必须同步更新三份模板，
/// 守护测试使漂移成为构建失败而非静默过期。
/// 三份脚本均不含机器特定路径（可提交进 dotfiles），假定 whichx 在 PATH 中。
/// </summary>
public static class CompletionScripts
{
    /// <summary>bash：complete -F 函数式补全，命令名位置由 -o default 回退默认文件名补全。</summary>
    public const string Bash = """
        # whichx bash 补全脚本（由 `whichx completion bash` 生成；假定 whichx 在 PATH 中）
        # 用法：whichx completion bash >> ~/.bashrc（或 source 本文件）
        _whichx_complete()
        {
            local cur prev subcmd
            cur="${COMP_WORDS[COMP_CWORD]}"
            prev="${COMP_WORDS[COMP_CWORD-1]}"

            local subcmds="resolve path completion man"
            local global_opts="--json --quiet -q --verbose -v --no-color --zero -0 --help -h --version -V"

            # 带值选项：上一个词为 --env 时回退文件名补全；
            # 用 mapfile 逐行读入，避免未加引号的命令替换按 IFS 二次拆分含空格文件名
            case "$prev" in
                --env)
                    mapfile -t COMPREPLY < <(compgen -f -- "$cur")
                    return
                    ;;
            esac

            # 探测子命令：遍历已输入词，跳过前置全局选项（-* 开头），取首个非选项词，
            # 支持 `whichx --json resolve <Tab>` 等前置全局选项写法；
            # whichx 全局选项均为布尔 flag（无带值全局选项），无需 skip_next
            subcmd=""
            local i
            for ((i = 1; i < COMP_CWORD; i++)); do
                case "${COMP_WORDS[i]}" in
                    -*)   ;;
                    *)    subcmd="${COMP_WORDS[i]}"; break ;;
                esac
            done

            # 尚无子命令：候选为子命令名 + 全局选项
            if [ -z "$subcmd" ]; then
                COMPREPLY=( $(compgen -W "$subcmds $global_opts" -- "$cur") )
                return
            fi

            local opts="$global_opts"
            case "$subcmd" in
                resolve)    opts="$opts --env --trace --probe-version --all -a --stat --hash --relative --why" ;;
                path)       opts="$opts --missing --duplicates --env" ;;
                completion)
                    COMPREPLY=( $(compgen -W "bash zsh pwsh" -- "$cur") )
                    return
                    ;;
                # man 为工件命令，不适用 --json 与 -0/--zero：候选为全局选项去除这三个
                man)        opts="--quiet -q --verbose -v --no-color --help -h --version -V" ;;
            esac

            case "$cur" in
                -*)
                    COMPREPLY=( $(compgen -W "$opts" -- "$cur") )
                    return
                    ;;
            esac
            # 命令名位置回退默认文件名补全（complete -o default）
        }
        complete -F _whichx_complete -o default whichx

        """;

    /// <summary>zsh：原生 compdef 函数（不经 bashcompinit），补全范围与 bash 版一致。</summary>
    public const string Zsh = """
        # whichx zsh 补全脚本（由 `whichx completion zsh` 生成；假定 whichx 在 PATH 中）
        # 用法：source 本文件，或放入 $fpath 目录后 autoload
        _whichx()
        {
            local -a subcmds global_opts opts
            subcmds=(
                'resolve:命令解析（PATH 搜索，输出 Selected / Candidates）'
                'path:PATH 诊断（缺失目录、重复目录）'
                'completion:补全脚本生成'
                'man:Man 手册页输出'
            )
            global_opts=(
                '--json[机器可读输出]'
                '(-q --quiet)'{-q,--quiet}'[只输出结果本身]'
                '(-v --verbose)'{-v,--verbose}'[详细模式]'
                '--no-color[禁用颜色]'
                '(-0 --zero)'{-0,--zero}'[NUL 结尾]'
                '(-h --help)'{-h,--help}'[帮助]'
                '(-V --version)'{-V,--version}'[版本]'
            )

            # 探测子命令：遍历已输入词，跳过前置全局选项（-* 开头），取首个非选项词；
            # whichx 全局选项均为布尔 flag（无带值全局选项），无需 skip_next
            local subcmd='' w
            integer i
            for (( i = 2; i < CURRENT; i++ )); do
                w="${words[i]}"
                case "$w" in
                    -*)   ;;
                    *)    subcmd="$w"; break ;;
                esac
            done

            # 尚无子命令：候选为子命令名 + 全局选项
            if [[ -z "$subcmd" ]]; then
                _describe 'whichx subcommand' subcmds
                _arguments $global_opts
                return
            fi

            opts=($global_opts)
            case "$subcmd" in
                resolve)    opts+=('--env[环境快照文件]:file:_files' '--trace[只读类型判定与转发链]' '--probe-version[只读探测文件版本]' '(-a --all)'{-a,--all}'[展示全部命中]' '--stat[文件元数据]' '--hash[内容指纹]' '--relative[相对路径]' '--why[explain selection]') ;;
                path)       opts+=('--missing[仅列不存在的目录]' '--duplicates[仅列重复目录]' '--env[环境快照文件]:file:_files') ;;
                completion) _values 'shell' bash zsh pwsh; return ;;
                # man 为工件命令，不适用 --json 与 -0/--zero：候选为全局选项去除这三个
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
            _arguments $opts '*:command:'
        }
        compdef _whichx whichx

        """;

    /// <summary>pwsh：Register-ArgumentCompleter -Native（面向 PowerShell 7+）。</summary>
    public const string Pwsh = """
        # whichx PowerShell 补全脚本（由 `whichx completion pwsh` 生成；面向 PowerShell 7+，假定 whichx 在 PATH 中）
        # 用法：whichx completion pwsh >> $PROFILE（或直接点源本文件）
        Register-ArgumentCompleter -Native -CommandName whichx -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)

            $subcommands = @('resolve', 'path', 'completion', 'man')
            $globalOptions = @('--json', '--quiet', '-q', '--verbose', '-v', '--no-color', '--zero', '-0', '--help', '-h', '--version', '-V')
            $commandOptions = @{
                'resolve' = @('--env', '--trace', '--probe-version', '--all', '-a', '--stat', '--hash', '--relative', '--why')
                'path'    = @('--missing', '--duplicates', '--env')
            }

            # 已输入的参数序列（去掉命令名与正在输入的词）
            $tokens = @($commandAst.CommandElements | ForEach-Object { $_.Extent.Text } | Select-Object -Skip 1)
            if ($wordToComplete -and $tokens.Count -gt 0 -and $tokens[-1] -eq $wordToComplete) {
                $tokens = @($tokens | Select-Object -SkipLast 1)
            }

            # 探测子命令：按序扫描 token，跳过前置全局选项（- 开头），取首个非选项词；
            # whichx 全局选项均为布尔 flag（无带值全局选项），仅需对带值子命令选项 --env
            # 用 $skipNext 跳过其值 token，避免把 --env 的文件参数误判为子命令
            $subcommand = $null
            $skipNext = $false
            foreach ($token in $tokens) {
                if ($skipNext) { $skipNext = $false; continue }
                if ($token -eq '--env') { $skipNext = $true; continue }
                if ($token.StartsWith('-')) { continue }
                if ($subcommands -contains $token) { $subcommand = $token }
                break
            }

            # man / completion 为工件命令，不适用 --json 与 -0/--zero：候选排除这三个
            $candidates =
                if ($subcommand -eq 'completion') { @('bash', 'zsh', 'pwsh') }
                elseif ($subcommand -eq 'man') { $globalOptions | Where-Object { $_ -notin @('--json', '--zero', '-0') } }
                elseif (-not $subcommand) { $subcommands + $globalOptions }
                elseif ($commandOptions.ContainsKey($subcommand)) { $globalOptions + $commandOptions[$subcommand] }
                else { $globalOptions }

            $candidates | Where-Object { $_ -like "$wordToComplete*" } | ForEach-Object {
                [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
            }
        }

        """;

    /// <summary>合法 shell 取值（对齐 shell 可执行文件名，§2.6）。</summary>
    public const string ShellBash = "bash";
    public const string ShellZsh = "zsh";
    public const string ShellPwsh = "pwsh";

    /// <summary>
    /// 按 shell 名取模板（取值已由解析层 AcceptOnlyFromAmong 约束）。
    /// 行尾归一为 LF：原始字符串字面量携带源文件行尾（本仓库为 CRLF），
    /// 而 bash/zsh 脚本的消费端是 Unix shell，CR 会在 source 时产生 $'\r' 伪影；
    /// 与 ManPage.Text 同源处理，输出不随源文件行尾漂移。
    /// </summary>
    public static string For(string shell) => shell switch
    {
        ShellBash => Bash.ReplaceLineEndings("\n"),
        ShellZsh => Zsh.ReplaceLineEndings("\n"),
        ShellPwsh => Pwsh.ReplaceLineEndings("\n"),
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "unsupported completion shell"),
    };
}
