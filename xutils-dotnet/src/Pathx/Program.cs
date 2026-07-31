using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;

namespace Pathx;

/// <summary>
/// pathx 入口：System.CommandLine 装配（设计文档 §2）。
/// v0.1：normalize / absolute / relative / split 四个词法子命令；
/// v0.2：isabs / same / resolve / convert / uri / quote（§2.3）；
/// v0.3：basename / completion、relative --base、全局 -0/--zero（§2.4）；
/// v0.4：man、全局 --read0（§2.6）。
/// 全局 --as / --json / -q / -v / --no-color / -0 / --read0，stdin 批处理与双轨输出。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        RootCommand root = BuildRootCommand(out GlobalOptions globals);

        ParseResult parseResult = root.Parse(args);
        // --help / -V 即使伴随解析错误（如缺少必需参数）也应生效，
        // 与内置 HelpAction 的 ClearsParseErrors 语义一致（该属性对自定义动作不可设置，故在此手动短路）
        if (parseResult.Action is PathxHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0)
        {
            // 解析错误路径同样尊重 --no-color（颜色顺序：--no-color > NO_COLOR > 非 TTY，与运行期异常路径一致）
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            return ExitCodes.Usage;
        }
        // -0/--zero 与 --json 互斥：NUL 终止只作用于人类轨，在解析层统一校验（§2.1）
        if (parseResult.GetValue(globals.Zero) && parseResult.GetValue(globals.Json))
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} -0/--zero 与 --json 互斥（NUL 结尾仅作用于人类轨输出）");
            return ExitCodes.Usage;
        }
        // --read0 仅批处理合法：非批处理或不适用命令传入 → 2，不静默忽略（§2.6，同上在解析层统一校验）
        if (parseResult.GetValue(globals.Read0) && !Read0Applicable(parseResult))
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} --read0 仅在 stdin 批处理（路径参数为 -）时可用");
            return ExitCodes.Usage;
        }
        return parseResult.Invoke();
    }

    /// <summary>装配完整命令树（供 Main 与命令面守护测试 CompletionGuardTests 共用）。</summary>
    internal static RootCommand BuildRootCommand() => BuildRootCommand(out _);

    private static RootCommand BuildRootCommand(out GlobalOptions globals)
    {
        // ---- 全局选项（conventions §1.2 保留 flag；Recursive 使其对所有子命令生效） ----
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope；stdin 批处理时为 JSONL）",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身，抑制提示性信息",
            Recursive = true,
        };
        var verboseOption = new Option<bool>("--verbose", "-v")
        {
            Description = "详细模式（词法处理说明写 stderr）",
            Recursive = true,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };
        var asOption = new Option<string>("--as")
        {
            Description = "平台风格：输入解释规则 + 输出分隔符（auto=联合解析并跟随输入；windows=强制 \\；unix=POSIX 规则并强制 /）",
            DefaultValueFactory = _ => "auto",
            HelpName = "auto|windows|unix",
            Recursive = true,
        };
        asOption.AcceptOnlyFromAmong("auto", "windows", "unix"); // 非法取值 → 解析错误 → 退出码 2（§2.1）
        var zeroOption = new Option<bool>("--zero", "-0")
        {
            Description = "人类轨输出以 NUL（\\0）结尾代替换行（与 --json 互斥；含空格/换行的路径可安全喂给 xargs -0）",
            Recursive = true,
        };
        var read0Option = new Option<bool>("--read0")
        {
            // 仅长名：低频脚本向 flag，不占用短字母空间；与输出侧 -0 构成对称命名对（§2.6）
            Description = "stdin 批处理时以 NUL（\\0）为记录终止符读取（对接 find -print0；仅路径参数为 - 时可用）",
            Recursive = true,
        };

        var root = new RootCommand("pathx — 对路径字符串做纯词法的解释、比较与转换（默认不触碰文件系统）");
        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(asOption);
        root.Options.Add(zeroOption);
        root.Options.Add(read0Option);

        globals = new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, asOption, zeroOption, read0Option);
        root.Subcommands.Add(BuildNormalizeCommand(globals));
        root.Subcommands.Add(BuildAbsoluteCommand(globals));
        root.Subcommands.Add(BuildRelativeCommand(globals));
        root.Subcommands.Add(BuildSplitCommand(globals));
        root.Subcommands.Add(BuildIsAbsCommand(globals));
        root.Subcommands.Add(BuildSameCommand(globals));
        root.Subcommands.Add(BuildResolveCommand(globals));
        root.Subcommands.Add(BuildConvertCommand(globals));
        root.Subcommands.Add(BuildUriCommand(globals));
        root.Subcommands.Add(BuildQuoteCommand(globals));
        root.Subcommands.Add(BuildBasenameCommand(globals));
        root.Subcommands.Add(BuildCompletionCommand(globals));
        root.Subcommands.Add(BuildManCommand(globals));

        // -V/--version：输出 "pathx 0.4.0"（conventions §1.2：<tool> <semver>）
        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        // --help：默认帮助后追加示例与退出码表（conventions §1.3 / §2）
        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new PathxHelpAction((HelpAction)helpOption.Action!);

        // 裸调用（无子命令）视为用法错误 → 2
        root.SetAction(parseResult =>
        {
            Console.Error.WriteLine(
                "pathx: 缺少子命令（normalize / absolute / relative / split / isabs / same / resolve / convert / uri / quote / basename / completion / man），用 --help 查看用法");
            return ExitCodes.Usage;
        });

        return root;
    }

    /// <summary>全局选项集合，便于各子命令统一读取。</summary>
    private sealed record GlobalOptions(
        Option<bool> Json,
        Option<bool> Quiet,
        Option<bool> Verbose,
        Option<bool> NoColor,
        Option<string> As,
        Option<bool> Zero,
        Option<bool> Read0);

    /// <summary>单次调用的运行上下文（由全局选项解析而来）。</summary>
    private sealed record RunContext(bool Json, bool Quiet, bool Verbose, bool Color, PathStyle Style, bool Zero, bool Read0);

    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    private static RunContext Context(ParseResult parseResult, GlobalOptions globals)
    {
        bool noColor = parseResult.GetValue(globals.NoColor);
        return new RunContext(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StderrColorEnabled(noColor),
            Style: parseResult.GetValue(globals.As) switch
            {
                "windows" => PathStyle.Windows,
                "unix" => PathStyle.Unix,
                _ => PathStyle.Auto,
            },
            Zero: parseResult.GetValue(globals.Zero),
            Read0: parseResult.GetValue(globals.Read0));
    }

    // ---- normalize ----

    private static Command BuildNormalizeCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要规范化的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("normalize", "词法规范化：折叠 . 与 ..、合并重复分隔符（不触碰文件系统）");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = Context(parseResult, globals);
            return path == "-"
                ? RunStdinBatch(ctx, line =>
                {
                    char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, line);
                    return new NormalizeResult(line, PathLexical.Normalize(line, ctx.Style, sep));
                })
                : RunSingle("normalize", ctx, () =>
                {
                    char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, path);
                    VerboseNote(ctx, sep);
                    return new NormalizeResult(path, PathLexical.Normalize(path, ctx.Style, sep));
                });
        });
        return command;
    }

    // ---- absolute ----

    private static Command BuildAbsoluteCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要绝对化的路径；使用 - 从 stdin 逐行读入",
        };
        var baseOption = new Option<string?>("--base")
        {
            Description = "基准目录（默认当前工作目录）",
            HelpName = "dir",
        };
        var command = new Command("absolute", "词法绝对化：以 --base（默认 cwd）为基准拼接并规范化，不解析符号链接");
        command.Arguments.Add(pathArgument);
        command.Options.Add(baseOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string? explicitBase = parseResult.GetValue(baseOption);
            RunContext ctx = Context(parseResult, globals);
            // 显式 --base 按 --as 模式解释并参与 auto 判定；默认 cwd 始终按本机规则解析（§2.1）
            string basePath = explicitBase ?? Environment.CurrentDirectory;
            PathStyle baseStyle = explicitBase is null ? PathLexical.NativeStyle : ctx.Style;

            AbsoluteResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input, explicitBase);
                return new AbsoluteResult(input, basePath,
                    PathLexical.Absolute(input, ctx.Style, basePath, baseStyle, sep));
            }

            return path == "-"
                ? RunStdinBatch(ctx, Compute)
                : RunSingle("absolute", ctx, () => Compute(path));
        });
        return command;
    }

    // ---- relative ----

    private static Command BuildRelativeCommand(GlobalOptions globals)
    {
        var fromArgument = new Argument<string>("from") { Description = "起点路径" };
        var toArgument = new Argument<string>("to") { Description = "终点路径" };
        var baseOption = new Option<string?>("--base")
        {
            Description = "相对化回退阈：仅当 to 位于该目录之下才输出相对路径，否则回退为 to 的绝对路径（§2.4）",
            HelpName = "dir",
        };
        var command = new Command("relative", "词法相对化：计算从 from 到 to 的相对路径（两参数先各自绝对化再比较）");
        command.Arguments.Add(fromArgument);
        command.Arguments.Add(toArgument);
        command.Options.Add(baseOption);

        command.SetAction(parseResult =>
        {
            string from = parseResult.GetRequiredValue(fromArgument);
            string to = parseResult.GetRequiredValue(toArgument);
            string? thresholdBase = parseResult.GetValue(baseOption);
            RunContext ctx = Context(parseResult, globals);
            return RunSingle("relative", ctx, () =>
            {
                // auto 分隔符判定扫描顺序：from → to → 显式 --base（§2.1/§2.4）
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, from, to, thresholdBase);
                VerboseNote(ctx, sep);
                return PathLexical.RelativeWithBase(
                    from, to, thresholdBase, ctx.Style, Environment.CurrentDirectory, PathLexical.NativeStyle, sep);
            });
        });
        return command;
    }

    // ---- split ----

    private static Command BuildSplitCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要拆分的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("split", "结构拆分：kind / root / dir / components / file_name / stem / extension / extensions");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = Context(parseResult, globals);

            SplitResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input);
                return PathLexical.Split(input, ctx.Style, sep);
            }

            return path == "-"
                ? RunStdinBatch(ctx, Compute)
                : RunSingle("split", ctx, () => Compute(path));
        });
        return command;
    }

    // ---- isabs ----

    private static Command BuildIsAbsCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要判定的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("isabs", "绝对性判定：路径是否带根（纯词法；退出码 0=绝对，1=相对）");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = Context(parseResult, globals);
            return path == "-"
                ? RunStdinBatch(ctx, line => PathLexical.IsAbs(line, ctx.Style))
                : RunSingle("isabs", ctx, () => PathLexical.IsAbs(path, ctx.Style));
        });
        return command;
    }

    // ---- same ----

    private static Command BuildSameCommand(GlobalOptions globals)
    {
        var aArgument = new Argument<string>("a") { Description = "路径 A" };
        var bArgument = new Argument<string>("b") { Description = "路径 B" };
        var physicalOption = new Option<bool>("--physical")
        {
            Description = "物理模式：触碰文件系统，比较文件真实身份（硬链接判相同）",
        };
        var ciOption = new Option<bool>("--ci")
        {
            Description = "强制忽略大小写比较（仅词法模式有效；与 --physical 互斥）",
        };
        var command = new Command("same", "同一性判断：词法（默认）或 --physical 物理身份（退出码 0=相同，1=不同）");
        command.Arguments.Add(aArgument);
        command.Arguments.Add(bArgument);
        command.Options.Add(physicalOption);
        command.Options.Add(ciOption);

        command.SetAction(parseResult =>
        {
            string a = parseResult.GetRequiredValue(aArgument);
            string b = parseResult.GetRequiredValue(bArgument);
            bool physical = parseResult.GetValue(physicalOption);
            bool ci = parseResult.GetValue(ciOption);
            RunContext ctx = Context(parseResult, globals);
            if (physical && ci)
            {
                return UsageError(ctx, "same: --physical 与 --ci 互斥（物理模式比较文件身份，大小写选项无意义）");
            }
            if (physical && AsSpecified(parseResult))
            {
                return UsageError(ctx, "same: --physical 模式不接受 --as（物理路径属于当前平台）");
            }

            return RunSingle("same", ctx, () =>
            {
                if (physical)
                {
                    return PathPhysical.SamePhysical(a, b);
                }
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, a, b);
                VerboseNote(ctx, sep);
                return PathLexical.SameLexical(
                    a, b, ctx.Style, Environment.CurrentDirectory, PathLexical.NativeStyle, sep, ci);
            });
        });
        return command;
    }

    // ---- resolve ----

    private static Command BuildResolveCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要解析的路径（必须存在）；使用 - 从 stdin 逐行读入",
        };
        var physicalOption = new Option<bool>("--physical", "-P")
        {
            Description = "物理顺序（默认）：先逐组件解析符号链接，后折叠 ..",
        };
        var logicalOption = new Option<bool>("--logical", "-L")
        {
            Description = "逻辑顺序：先词法折叠 ..，后对结果整体解析符号链接",
        };
        var command = new Command("resolve", "物理解析：跟随符号链接与 junction，还原真实大小写并展开 8.3 短名（要求路径存在）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(physicalOption);
        command.Options.Add(logicalOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            bool physical = parseResult.GetValue(physicalOption);
            bool logical = parseResult.GetValue(logicalOption);
            RunContext ctx = Context(parseResult, globals);
            if (physical && logical)
            {
                // 不采纳 GNU realpath“后者覆盖前者”，显式报错（§2.3 resolve）
                return UsageError(ctx, "resolve: -P 与 -L 互斥，请只指定一种解析顺序");
            }
            if (AsSpecified(parseResult))
            {
                return UsageError(ctx, "resolve: 不接受 --as（物理路径属于当前平台，风格转换请用 convert）");
            }

            return path == "-"
                ? RunStdinBatch(ctx, line => PathPhysical.Resolve(line, logical))
                : RunSingle("resolve", ctx, () => PathPhysical.Resolve(path, logical));
        });
        return command;
    }

    // ---- convert ----

    private static Command BuildConvertCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要转换的路径；使用 - 从 stdin 逐行读入",
        };
        var toOption = new Option<string>("--to")
        {
            Description = "目标风格（必需）",
            HelpName = "windows|unix|wsl",
            Required = true,
        };
        toOption.AcceptOnlyFromAmong(
            PathConvert.ToWindowsStyle, PathConvert.ToUnixStyle, PathConvert.ToWslStyle);
        var preserveCaseOption = new Option<bool>("--preserve-case")
        {
            Description = "保留盘符原大小写（--to wsl 不转小写 / --to windows 不转大写；对 --to unix 无效果）",
        };
        var command = new Command("convert", "格式转换：windows / unix / wsl 三种风格互转（纯词法，先规范化再转换）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(toOption);
        command.Options.Add(preserveCaseOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string to = parseResult.GetRequiredValue(toOption);
            bool preserveCase = parseResult.GetValue(preserveCaseOption);
            RunContext ctx = Context(parseResult, globals);
            if (AsSpecified(parseResult))
            {
                return UsageError(ctx, "convert: 不接受 --as（目标风格由 --to 完全决定）");
            }

            return path == "-"
                ? RunStdinBatch(ctx, line => PathConvert.Convert(line, to, preserveCase))
                : RunSingle("convert", ctx, () => PathConvert.Convert(path, to, preserveCase));
        });
        return command;
    }

    // ---- uri ----

    private static Command BuildUriCommand(GlobalOptions globals)
    {
        var inputArgument = new Argument<string>("path-or-uri")
        {
            Description = "待转换的路径（默认方向）或 file URI（--decode）；使用 - 从 stdin 逐行读入",
        };
        var decodeOption = new Option<bool>("--decode")
        {
            Description = "反向：file URI → 路径（缺省为路径 → URI）",
        };
        var command = new Command("uri", "file URI 互转（RFC 8089 + RFC 3986；方向由 --decode 显式指定）");
        command.Arguments.Add(inputArgument);
        command.Options.Add(decodeOption);

        command.SetAction(parseResult =>
        {
            string input = parseResult.GetRequiredValue(inputArgument);
            bool decode = parseResult.GetValue(decodeOption);
            RunContext ctx = Context(parseResult, globals);
            if (AsSpecified(parseResult))
            {
                return UsageError(ctx, "uri: 不接受 --as（URI 形式由 RFC 固定）");
            }

            UriResult Compute(string value) => decode
                ? PathUri.Decode(value)
                : PathUri.Encode(value, Environment.CurrentDirectory, PathLexical.NativeStyle);

            return input == "-"
                ? RunStdinBatch(ctx, Compute)
                : RunSingle("uri", ctx, () => Compute(input));
        });
        return command;
    }

    // ---- quote ----

    private static Command BuildQuoteCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要引用的字符串；使用 - 从 stdin 逐行读入",
        };
        var shellOption = new Option<string>("--shell")
        {
            Description = "目标 shell（默认 auto：按 PSModulePath / SHELL 环境线索探测，再按平台回退）",
            DefaultValueFactory = _ => PathQuote.Auto,
            HelpName = "auto|bash|powershell|cmd",
        };
        shellOption.AcceptOnlyFromAmong(
            PathQuote.Auto, PathQuote.Bash, PathQuote.PowerShell, PathQuote.Cmd);
        var rawOption = new Option<bool>("--raw")
        {
            Description = "仅转义特殊字符、不加外层引号（bash / powershell 有效；cmd 下不支持）",
        };
        var command = new Command("quote", "shell 引用：输出可安全粘贴到目标 shell 的引用/转义形式（不修改路径内容）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(shellOption);
        command.Options.Add(rawOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string requested = parseResult.GetRequiredValue(shellOption);
            bool raw = parseResult.GetValue(rawOption);
            RunContext ctx = Context(parseResult, globals);
            if (AsSpecified(parseResult))
            {
                return UsageError(ctx, "quote: 不接受 --as（不解释路径结构，仅按字符转义）");
            }

            string shell = requested;
            if (requested == PathQuote.Auto)
            {
                shell = PathQuote.DetectShellFromEnvironment();
                if (ctx.Verbose && !ctx.Quiet)
                {
                    Console.Error.WriteLine($"pathx: --shell auto 探测结果 {shell}（依据：PSModulePath / SHELL / 平台回退）");
                }
            }
            if (shell == PathQuote.Cmd && raw)
            {
                // cmd 无通用逐字符转义机制，伪 raw 形式有安全隐患 → 显式拒绝（§2.3 quote）
                return UsageError(ctx, "quote: --shell cmd 不支持 --raw（cmd 无安全的逐字符转义机制）");
            }

            return path == "-"
                ? RunStdinBatch(ctx, line => PathQuote.Quote(line, shell, raw))
                : RunSingle("quote", ctx, () => PathQuote.Quote(path, shell, raw));
        });
        return command;
    }

    // ---- basename ----

    private static Command BuildBasenameCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要提取末组件的路径；使用 - 从 stdin 逐行读入",
        };
        var stripOption = new Option<string?>("--strip")
        {
            Description = "移除的尾部后缀（Ordinal 大小写敏感；整名相等或不匹配时原样返回，GNU basename -s 行为）",
            HelpName = "suffix",
        };
        var command = new Command("basename", "末组件提取：剥除尾部分隔符后取最后一个组件，可选移除后缀（纯词法，不做 .. 折叠）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(stripOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string? strip = parseResult.GetValue(stripOption);
            RunContext ctx = Context(parseResult, globals);
            if (strip is { Length: 0 })
            {
                // 空后缀既无意义也易由 shell 变量展开事故产生 → 显式用法错误（§2.4 basename）
                return UsageError(ctx, "basename: --strip 后缀不能为空");
            }

            BasenameResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input);
                return PathLexical.Basename(input, ctx.Style, sep, strip);
            }

            return path == "-"
                ? RunStdinBatch(ctx, Compute)
                : RunSingle("basename", ctx, () => Compute(path));
        });
        return command;
    }

    // ---- completion ----

    private static Command BuildCompletionCommand(GlobalOptions globals)
    {
        var shellArgument = new Argument<string>("shell")
        {
            Description = "目标 shell：bash / zsh / pwsh",
        };
        // 非法 shell（cmd / fish / powershell 等）→ 解析错误 → 退出码 2（§2.4 completion）
        shellArgument.AcceptOnlyFromAmong(
            CompletionScripts.ShellBash, CompletionScripts.ShellZsh, CompletionScripts.ShellPwsh);
        var command = new Command("completion", "补全脚本生成：输出静态补全模板到 stdout（source 或写入 shell profile 后生效）");
        command.Arguments.Add(shellArgument);

        command.SetAction(parseResult =>
        {
            string shell = parseResult.GetRequiredValue(shellArgument);
            RunContext ctx = Context(parseResult, globals);
            // 输出是脚本文本而非路径结果：--json / -0 / --as 显式传入一律用法错误（§2.4 适用矩阵）
            if (ctx.Json)
            {
                return UsageError(ctx, "completion: 不接受 --json（输出是脚本文本，无 JSON 形态）");
            }
            if (ctx.Zero)
            {
                return UsageError(ctx, "completion: 不接受 -0/--zero（输出是多行脚本，不是路径列表）");
            }
            if (AsSpecified(parseResult))
            {
                return UsageError(ctx, "completion: 不接受 --as（脚本内容与路径风格无关）");
            }
            Console.Write(CompletionScripts.For(shell));
            return ExitCodes.Ok;
        });
        return command;
    }

    // ---- man ----

    private static Command BuildManCommand(GlobalOptions globals)
    {
        // 无参数：13 命令单页形态；多余参数 → 解析错误 → 退出码 2（§2.6 man 签名）
        var command = new Command("man", "Man 手册页输出：输出内嵌 roff 模板（man 1 格式）到 stdout（重定向到 man 目录或管道预览）");

        command.SetAction(parseResult =>
        {
            RunContext ctx = Context(parseResult, globals);
            // 输出是文档工件而非路径数据：--json / -0 / --as 显式传入一律用法错误，
            // 不采纳静默降级（与 completion 既有裁决一致，§2.6）；--read0 由解析层统一拦截
            if (ctx.Json)
            {
                return UsageError(ctx, "man: 不接受 --json（输出是文档工件，无 JSON 形态）");
            }
            if (ctx.Zero)
            {
                return UsageError(ctx, "man: 不接受 -0/--zero（输出是多行文档，不是路径列表）");
            }
            if (AsSpecified(parseResult))
            {
                return UsageError(ctx, "man: 不接受 --as（文档内容与路径风格无关）");
            }
            Console.Write(ManPage.Text);
            return ExitCodes.Ok;
        });
        return command;
    }

    // ---- 运行骨架 ----

    /// <summary>
    /// --read0 是否可生效：命令支持 stdin 批处理且本次调用确以 - 触发（§2.6 适用矩阵）。
    /// relative / same（双路径）与 completion / man（工件输出）无批处理能力，传入即 2。
    /// </summary>
    private static bool Read0Applicable(ParseResult parseResult)
    {
        Command command = parseResult.CommandResult.Command;
        if (command.Name is not ("normalize" or "absolute" or "split" or "isabs"
            or "resolve" or "convert" or "uri" or "quote" or "basename"))
        {
            return false;
        }
        // 防御：白名单命令理论上都有 path 首参数，防御后续命令签名调整时越界/类型异常
        if (command.Arguments.Count == 0 || command.Arguments[0] is not Argument<string> pathArgument)
        {
            return false;
        }
        // 批处理触发条件与各命令 action 一致：首个位置参数字面为 -
        return parseResult.GetValue(pathArgument) == "-";
    }

    /// <summary>
    /// 是否显式传入了全局 --as。--as 有默认值 auto，只能从命令行 token 判断显式性；
    /// 适用矩阵（§2.3）中不适用的命令一律按用法错误（退出码 2）处理。
    /// </summary>
    private static bool AsSpecified(ParseResult parseResult)
    {
        foreach (Token token in parseResult.Tokens)
        {
            if (token.Value == "--as" || token.Value.StartsWith("--as=", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>用法错误：消息写 stderr（双轨一致，JSON 轨不产出 envelope），退出码 2（conventions §2）。</summary>
    private static int UsageError(RunContext ctx, string message)
    {
        Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {message}");
        return ExitCodes.Usage;
    }

    /// <summary>详细模式说明写 stderr（-q 时抑制，conventions §3.1）。</summary>
    private static void VerboseNote(RunContext ctx, char sep)
    {
        if (ctx.Verbose && !ctx.Quiet)
        {
            Console.Error.WriteLine($"pathx: 解释风格 --as {ctx.Style.ToString().ToLowerInvariant()}，输出分隔符 '{sep}'");
        }
    }

    /// <summary>
    /// 人类轨结果输出：默认换行结尾；-0/--zero 时以 NUL 结尾（单路径与批处理统一，§2.1）。
    /// stderr 的提示与错误不受 -0 影响，始终按行输出。
    /// </summary>
    private static void WriteHuman(RunContext ctx, string value)
    {
        if (ctx.Zero)
        {
            Console.Write(value);
            Console.Write('\0');
        }
        else
        {
            Console.WriteLine(value);
        }
    }

    /// <summary>单路径调用：人类轨输出结果，JSON 轨输出 envelope（conventions §3）。</summary>
    private static int RunSingle<T>(string commandName, RunContext ctx, Func<T> compute)
        where T : IHumanOutput
    {
        try
        {
            T result = compute();
            if (ctx.Json)
            {
                Console.WriteLine(JsonOut.Envelope(commandName, result));
            }
            else
            {
                WriteHuman(ctx, result.HumanValue);
            }
            // 判定类命令用退出码表达结果（isabs / same），其余命令成功即 0
            return result.ExitCode;
        }
        catch (PathxException e)
        {
            if (ctx.Json)
            {
                Console.WriteLine(JsonOut.Envelope(commandName, null, e));
            }
            else
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {e.Message}");
            }
            return e.ExitCode;
        }
    }

    /// <summary>
    /// stdin 批处理：逐记录处理（行协议默认 | NUL 协议 --read0，§2.5/§2.6）；
    /// 错误写 stderr（“记录内容: 消息”前缀）并继续；最终退出码取最大值。
    /// 空记录与单路径调用同语义：触发 invalid_path（退出码 3），不做静默跳过。
    /// </summary>
    private static int RunStdinBatch<T>(RunContext ctx, Func<string, T> compute)
        where T : IHumanOutput
    {
        int worst = ExitCodes.Ok;
        foreach (string record in ReadStdinRecords(ctx.Read0))
        {
            try
            {
                T result = compute(record);
                if (ctx.Json)
                {
                    Console.WriteLine(JsonOut.Line(result));
                }
                else
                {
                    WriteHuman(ctx, result.HumanValue); // 批处理逐条 NUL 结尾（-0 时，§2.1）
                }
                worst = Math.Max(worst, result.ExitCode); // 判定类命令的“结果为否”行同样计入（§2.4）
            }
            catch (PathxException e)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {record}: {e.Message}");
                worst = Math.Max(worst, e.ExitCode);
            }
        }
        return worst;
    }

    /// <summary>
    /// stdin 记录读取器：记录终止符参数化（行协议 | NUL 协议，与 v0.3 输出侧 -0 同构，§2.6）。
    /// NUL 协议逐字符读取、不经 ReadLine（无换行预切分、不剥尾随 CR，记录内容原样）；
    /// NUL 不出现在 UTF-8 多字节序列中，字符层按 '\0' 切分与字节层切分等价；
    /// NUL 是终止符而非分隔符：尾随 NUL 无幻影空记录，流末尾无 NUL 的残片容错为一条记录
    /// （对齐行协议末行无换行符）；空流 → 0 条记录。
    /// </summary>
    private static IEnumerable<string> ReadStdinRecords(bool read0)
    {
        if (!read0)
        {
            string? line;
            while ((line = Console.In.ReadLine()) is not null)
            {
                yield return line;
            }
            yield break;
        }
        var record = new StringBuilder();
        int c;
        while ((c = Console.In.Read()) != -1)
        {
            if (c == '\0')
            {
                yield return record.ToString(); // 空记录（连续 NUL）照常产出，由各命令既有空输入语义处理
                record.Clear();
            }
            else
            {
                record.Append((char)c);
            }
        }
        if (record.Length > 0)
        {
            yield return record.ToString();
        }
    }
}

/// <summary>颜色与终端检测（conventions §3.3：--no-color > NO_COLOR 环境变量 > 非 TTY）。</summary>
public static class ConsoleMode
{
    /// <summary>纯函数版颜色判定，便于单测：flag 优先，其次 NO_COLOR 非空即禁用，最后非 TTY 自动禁用。</summary>
    public static bool ShouldUseColor(bool noColorFlag, string? noColorEnv, bool isTty)
        => !noColorFlag && string.IsNullOrEmpty(noColorEnv) && isTty;

    /// <summary>stderr 是否启用颜色（颜色仅用于人类轨的错误前缀，无色时信息不丢失）。</summary>
    public static bool StderrColorEnabled(bool noColorFlag)
        => ShouldUseColor(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsErrorRedirected);

    /// <summary>错误前缀：启用颜色时以 ANSI 红色呈现（自实现转义，不引第三方库）。</summary>
    public static string ErrorPrefix(bool color) => color ? "\e[31mpathx:\e[0m" : "pathx:";
}

/// <summary>-V/--version 动作：输出 $"{JsonOut.ToolName} {JsonOut.ToolVersion}"（conventions §1.2）。</summary>
file sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>--help 动作：默认帮助后追加示例与退出码表（conventions §1.3：示例即契约）。</summary>
file sealed class PathxHelpAction(HelpAction inner) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        inner.Invoke(parseResult);
        Console.WriteLine(HelpText.ExtraFor(parseResult.CommandResult.Command.Name));
        return ExitCodes.Ok;
    }
}
