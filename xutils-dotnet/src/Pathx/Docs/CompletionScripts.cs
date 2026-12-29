namespace Pathx;

/// <summary>
/// completion 子命令的三份手写静态补全模板（设计文档 §2.4 completion）。
/// 生成方式裁决：静态模板脚本，不依赖 dotnet-suggest、不做每次 Tab 回调 pathx 的动态方案；
/// 脚本零运行时依赖、内容可审计、离线可用，漂移风险由命令面守护测试封堵（CompletionGuardTests）。
/// 维护约定：任何命令面变更（新增/改名子命令、选项、枚举值）必须同步更新三份模板，
/// 守护测试使漂移成为构建失败而非静默过期。
/// 三份脚本均不含机器特定路径（可提交进 dotfiles），假定 pathx 在 PATH 中。
/// </summary>
public static class CompletionScripts
{
    /// <summary>bash：complete -F 函数式补全，路径位置由 -o default 回退默认文件名补全。</summary>
    public const string Bash = """
        # pathx bash 补全脚本（由 `pathx completion bash` 生成；假定 pathx 在 PATH 中）
        # 用法：pathx completion bash >> ~/.bashrc（或 source 本文件）
        _pathx_complete()
        {
            COMPREPLY=()
            local cur prev subcmd
            cur="${COMP_WORDS[COMP_CWORD]}"
            prev="${COMP_WORDS[COMP_CWORD-1]}"

            local subcmds="normalize absolute relative split isabs same resolve convert uri quote basename join dirname is-under commonpath change-extension completion man"
            local global_opts="--json --quiet -q --verbose -v --no-color --as --zero -0 --read0 --help -h --version -V"

            # 探测子命令：遍历已输入词，跳过前置全局选项（-* 开头），取首个非选项词，
            # 支持 `pathx --as unix normalize <Tab>` 等前置全局选项写法；
            # 带值全局选项（--as）的值 token 不以 - 开头，显式跳过其下一个词以免误判为子命令。
            # 先于枚举补全执行，以便 change-extension 的 --to（自由扩展名）不套用 convert 的风格枚举。
            subcmd=""
            local i skip_next=0
            for ((i = 1; i < COMP_CWORD; i++)); do
                if [ "$skip_next" -eq 1 ]; then
                    skip_next=0
                    continue
                fi
                case "${COMP_WORDS[i]}" in
                    --as) skip_next=1 ;;
                    -*)   ;;
                    *)    subcmd="${COMP_WORDS[i]}"; break ;;
                esac
            done

            # 枚举值选项：上一个词决定候选集
            case "$prev" in
                --as)
                    COMPREPLY=( $(compgen -W "auto windows unix" -- "$cur") )
                    return
                    ;;
                --to)
                    # change-extension 的 --to 是不带点的自由扩展名，空串表示删除，没有枚举
                    if [ "$subcmd" = "change-extension" ]; then
                        return
                    fi
                    COMPREPLY=( $(compgen -W "windows unix wsl" -- "$cur") )
                    return
                    ;;
                --shell)
                    COMPREPLY=( $(compgen -W "auto bash powershell cmd" -- "$cur") )
                    return
                    ;;
            esac

            # 尚无子命令：候选为子命令名 + 全局选项
            if [ -z "$subcmd" ]; then
                COMPREPLY=( $(compgen -W "$subcmds $global_opts" -- "$cur") )
                return
            fi

            local opts="$global_opts"
            case "$subcmd" in
                resolve|convert|uri|quote) opts="${opts/--as /}" ;;
            esac
            case "$subcmd" in
                relative|same|join) opts="${opts/--read0 /}" ;;
                man) opts="--help -h" ;;
            esac
            case "$subcmd" in
                absolute)   opts="$opts --base" ;;
                relative)   opts="$opts --base" ;;
                same)       opts="$opts --physical --ci" ;;
                resolve)    opts="$opts --physical -P --logical -L" ;;
                convert)    opts="$opts --to --preserve-case" ;;
                uri)        opts="$opts --decode" ;;
                quote)      opts="$opts --shell --raw" ;;
                basename)   opts="$opts --strip" ;;
                dirname)    ;; # dirname 无专属选项
                is-under)   opts="$opts --base --or-self" ;;
                commonpath) ;; # commonpath 无专属选项（可变路径参数）
                change-extension) opts="$opts --to" ;;
                completion)
                    if [[ "$cur" == -* ]] || (( COMP_CWORD > i + 1 )); then
                        COMPREPLY=( $(compgen -W "--help -h" -- "$cur") )
                    elif (( COMP_CWORD == i + 1 )); then
                        COMPREPLY=( $(compgen -W "bash zsh pwsh" -- "$cur") )
                    fi
                    return
                    ;;
                # join（可变段参数）与 man（无参数）均无专属选项：候选仅全局选项（沿用 opts 默认值）
            esac

            case "$cur" in
                -*)
                    COMPREPLY=( $(compgen -W "$opts" -- "$cur") )
                    return
                    ;;
            esac
            # 路径位置回退默认文件名补全（complete -o default）
        }
        complete -F _pathx_complete -o default pathx

        """;

    /// <summary>zsh：原生 compdef 函数（不经 bashcompinit），补全范围与 bash 版一致。</summary>
    public const string Zsh = """
        # pathx zsh 补全脚本（由 `pathx completion zsh` 生成；假定 pathx 在 PATH 中）
        # 用法：source 本文件，或放入 $fpath 目录后 autoload
        _pathx()
        {
            local -a subcmds global_opts opts
            subcmds=(
                'normalize:只整理路径文字，无需文件存在'
                'absolute:把相对路径转为绝对路径'
                'relative:计算两条路径之间的相对路径'
                'split:拆出目录、文件名和扩展名'
                'isabs:判断是否为绝对路径'
                'same:默认比较写法，same --physical 比较文件身份'
                'resolve:找到路径实际指向的位置'
                'convert:转换 Windows、Unix 或 WSL 路径'
                'uri:在路径与 file URI 之间转换'
                'quote:为 shell 命令引用路径'
                'basename:提取文件名，可移除后缀'
                'join:把多段路径拼成一条'
                'dirname:提取父目录'
                'is-under:判断路径是否位于指定目录下'
                'commonpath:找出多条路径的公共目录'
                'change-extension:替换或删除扩展名'
                'completion:生成 shell 补全脚本'
                'man:查看完整手册'
            )
            global_opts=(
                '--json[输出 JSON]'
                '(-q --quiet)'{-q,--quiet}'[只输出结果本身]'
                '(-v --verbose)'{-v,--verbose}'[详细模式]'
                '--no-color[禁用颜色]'
                '--as[平台风格]:style:(auto windows unix)'
                '(-0 --zero)'{-0,--zero}'[结果以 NUL 结尾]'
                '--read0[stdin 批处理以 NUL 为记录终止符读取]'
                '(-h --help)'{-h,--help}'[帮助]'
                '(-V --version)'{-V,--version}'[版本]'
            )

            # 探测子命令：遍历已输入词，跳过前置全局选项（-* 开头），取首个非选项词；
            # 带值全局选项（--as）的值 token 不以 - 开头，显式跳过其下一个词以免误判为子命令
            local subcmd='' w
            integer i skip_next=0
            for (( i = 2; i < CURRENT; i++ )); do
                w="${words[i]}"
                if (( skip_next )); then
                    skip_next=0
                    continue
                fi
                case "$w" in
                    --as) skip_next=1 ;;
                    -*)   ;;
                    *)    subcmd="$w"; break ;;
                esac
            done

            # 尚无子命令：候选为子命令名 + 全局选项
            if [[ -z "$subcmd" ]]; then
                _describe 'pathx subcommand' subcmds
                _arguments $global_opts
                return
            fi

            opts=($global_opts)
            case "$subcmd" in
                resolve|convert|uri|quote) opts=("${(@)opts:#--as*}") ;;
            esac
            case "$subcmd" in
                relative|same|join) opts=("${(@)opts:#--read0*}") ;;
            esac
            case "$subcmd" in
                absolute)   opts+=('--base[基准目录]:dir:_files -/') ;;
                relative)   opts+=('--base[选择相对或绝对路径的基准目录]:dir:_files -/') ;;
                same)       opts+=('--physical[物理模式]' '--ci[强制忽略大小写]') ;;
                resolve)    opts+=('(-P --physical)'{-P,--physical}'[物理顺序]' '(-L --logical)'{-L,--logical}'[逻辑顺序]') ;;
                convert)    opts+=('--to[目标风格]:style:(windows unix wsl)' '--preserve-case[保留盘符大小写]') ;;
                uri)        opts+=('--decode[file URI 转路径]') ;;
                quote)      opts+=('--shell[目标 shell]:shell:(auto bash powershell cmd)' '--raw[仅转义不加引号]') ;;
                basename)   opts+=('--strip[移除的后缀]:suffix:') ;;
                dirname)    ;; # dirname 无专属选项
                is-under)   opts+=('--base[基准路径]:dir:_files -/' '--or-self[含自身]') ;;
                commonpath) ;; # commonpath 无专属选项
                change-extension) opts+=('--to[新扩展名，不带点；空字符串表示删除]:ext:') ;;
                # join 无专属选项：可变段位置参数由末行 '*:path:_files' 补全
                completion)
                    if [[ "${words[CURRENT]}" == -* ]] || (( CURRENT > i + 1 )); then
                        compadd -- --help -h
                    elif (( CURRENT == i + 1 )); then
                        _values 'shell' bash zsh pwsh
                    fi
                    return ;;
                man)        compadd -- --help -h; return ;;
            esac
            _arguments $opts '*:path:_files'
        }
        compdef _pathx pathx

        """;

    /// <summary>pwsh：Register-ArgumentCompleter -Native（面向 PowerShell 7+）。</summary>
    public const string Pwsh = """
        # pathx PowerShell 补全脚本（由 `pathx completion pwsh` 生成；面向 PowerShell 7+，假定 pathx 在 PATH 中）
        # 用法：pathx completion pwsh >> $PROFILE（或直接点源本文件）
        Register-ArgumentCompleter -Native -CommandName pathx -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)

            $subcommands = @('normalize', 'absolute', 'relative', 'split', 'isabs', 'same', 'resolve', 'convert', 'uri', 'quote', 'basename', 'join', 'dirname', 'is-under', 'commonpath', 'change-extension', 'completion', 'man')
            $globalOptions = @('--json', '--quiet', '-q', '--verbose', '-v', '--no-color', '--as', '--zero', '-0', '--read0', '--help', '-h', '--version', '-V')
            $commandOptions = @{
                'absolute' = @('--base')
                'relative' = @('--base')
                'same'     = @('--physical', '--ci')
                'resolve'  = @('--physical', '-P', '--logical', '-L')
                'convert'  = @('--to', '--preserve-case')
                'uri'      = @('--decode')
                'quote'    = @('--shell', '--raw')
                'basename' = @('--strip')
                # dirname 无专属选项（单路径参数 + 全局选项），故不在 $commandOptions 中登记
                'is-under' = @('--base', '--or-self')
                'change-extension' = @('--to')
                # commonpath / join 无专属选项（可变段参数 + 全局选项），故不在 $commandOptions 中登记
            }
            $optionValues = @{
                '--as'    = @('auto', 'windows', 'unix')
                '--to'    = @('windows', 'unix', 'wsl')
                '--shell' = @('auto', 'bash', 'powershell', 'cmd')
            }

            # 已输入的参数序列（去掉命令名与正在输入的词）
            $tokens = @($commandAst.CommandElements | ForEach-Object { $_.Extent.Text } | Select-Object -Skip 1)
            if ($wordToComplete -and $tokens.Count -gt 0 -and $tokens[-1] -eq $wordToComplete) {
                $tokens = @($tokens | Select-Object -SkipLast 1)
            }
            $prev = if ($tokens.Count -gt 0) { $tokens[-1] } else { $null }

            # 探测子命令：按序扫描 token，跳过前置全局选项（- 开头），取首个非选项词；
            # 带值全局选项（--as）的值 token 不以 - 开头，显式跳过其下一个 token 以免误判为子命令
            $subcommand = $null
            $skipNext = $false
            foreach ($token in $tokens) {
                if ($skipNext) { $skipNext = $false; continue }
                if ($token -eq '--as') { $skipNext = $true; continue }
                if ($token.StartsWith('-')) { continue }
                if ($subcommands -contains $token) { $subcommand = $token }
                break
            }

            # 与帮助的适用矩阵一致：不建议会被本命令拒绝的全局选项。
            $globalOptions = @($globalOptions | Where-Object {
                -not ($_ -eq '--as' -and $subcommand -in @('resolve','convert','uri','quote')) -and
                -not ($_ -eq '--read0' -and $subcommand -in @('relative','same','join'))
            })
            if ($subcommand -in @('completion','man')) { $globalOptions = @('--help','-h') }

            $candidates =
                if ($prev -eq '--to' -and $subcommand -eq 'change-extension') { @() }
                elseif ($prev -and $optionValues.ContainsKey($prev) -and ($globalOptions -contains $prev -or $commandOptions[$subcommand] -contains $prev)) { $optionValues[$prev] }
                elseif ($subcommand -eq 'completion') { if ($wordToComplete.StartsWith('-')) { $globalOptions } elseif ($tokens.Count -eq ([Array]::IndexOf($tokens, 'completion') + 1)) { @('bash', 'zsh', 'pwsh') } else { $globalOptions } }
                elseif (-not $subcommand) { $subcommands + $globalOptions }
                elseif ($commandOptions.ContainsKey($subcommand)) { $globalOptions + $commandOptions[$subcommand] }
                else { $globalOptions }

            $candidates | Where-Object { $_ -like "$wordToComplete*" } | ForEach-Object {
                [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
            }
        }

        """;

    /// <summary>合法 shell 取值（对齐 shell 可执行文件名，与 quote --shell 的转义方言名不互认，§2.4）。</summary>
    public const string ShellBash = "bash";
    public const string ShellZsh = "zsh";
    public const string ShellPwsh = "pwsh";

    /// <summary>按 shell 名取模板（取值已由解析层 AcceptOnlyFromAmong 约束）。</summary>
    public static string For(string shell) => (shell switch
    {
        ShellBash => Bash,
        ShellZsh => Zsh,
        ShellPwsh => Pwsh,
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "unsupported completion shell"),
    }).ReplaceLineEndings("\n");
}
