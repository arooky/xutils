namespace Pathx;

/// <summary>
/// 平台风格选择（全局选项 --as，设计文档 §2.1）：
/// 同时决定输入解释规则与输出分隔符风格。
/// </summary>
public enum PathStyle
{
    /// <summary>联合解析：/ 与 \ 均为分隔符，识别盘符、UNC、\\?\ 前缀；输出跟随输入首个分隔符。</summary>
    Auto,

    /// <summary>输入解释与 Auto 相同（Windows 本身同时接受 / 与 \）；输出强制 \。</summary>
    Windows,

    /// <summary>POSIX 规则：仅 / 是分隔符，\ 是普通文件名字符，不识别盘符 / UNC / \\?\ 前缀；输出强制 /。</summary>
    Unix,
}

/// <summary>
/// 词法路径核心（设计文档 §2.2 / §5）。
/// 纯函数、零 I/O、不依赖 Path.GetFullPath 的平台相关行为：
/// 任意平台都能处理任意风格（Windows 盘符 / UNC / \\?\ 前缀 / Unix / 相对）的路径。
/// </summary>
public static class PathLexical
{
    /// <summary>当前平台本机分隔符（--as auto 全部显式输入均无分隔符时的回退风格，设计文档 §2.1）。</summary>
    public static char NativeSeparator => OperatingSystem.IsWindows() ? '\\' : '/';

    /// <summary>当前平台本机解释风格（默认 base/cwd 始终按本机规则解析，设计文档 §2.1）。</summary>
    public static PathStyle NativeStyle => OperatingSystem.IsWindows() ? PathStyle.Auto : PathStyle.Unix;

    /// <summary>
    /// 决定输出分隔符：windows 强制 \，unix 强制 /；
    /// auto 按参数顺序扫描各显式输入取首个出现的分隔符，全部无分隔符时回退 <paramref name="fallback"/>。
    /// </summary>
    public static char DetectSeparator(PathStyle style, char fallback, params ReadOnlySpan<string?> inputs)
    {
        if (style == PathStyle.Windows)
        {
            return '\\';
        }
        if (style == PathStyle.Unix)
        {
            return '/';
        }
        foreach (string? input in inputs)
        {
            if (input is null)
            {
                continue;
            }
            foreach (char c in input)
            {
                if (c is '/' or '\\')
                {
                    return c;
                }
            }
        }
        return fallback;
    }

    /// <summary>词法规范化（auto 风格便捷重载）：输出分隔符跟随输入首个分隔符。</summary>
    public static string Normalize(string input)
        => Normalize(input, PathStyle.Auto, DetectSeparator(PathStyle.Auto, '/', input));

    /// <summary>
    /// 词法规范化：折叠 . 与 ..、合并重复分隔符、去除尾部分隔符（根除外）。
    /// 无分隔符（按 <paramref name="style"/> 解释）的输入原样输出（设计文档 §2.1/§2.2）。
    /// </summary>
    public static string Normalize(string input, PathStyle style, char sep)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        bool posix = style == PathStyle.Unix;
        if (!HasSeparator(input, posix))
        {
            return input; // 无分隔符输入原样输出的既有规则（§2.1）
        }
        var (root, rest) = SplitRoot(input, posix);
        List<string> parts = CollapseSegments(rest, root is not null, posix);
        return Render(root, parts, sep);
    }

    /// <summary>
    /// 词法拼接（设计文档 §2.7 join，v0.5；对标 Node path.join / Go filepath.Join）。
    /// **结构化组合**而非裸字符串拼接：只对第一段 <see cref="SplitRoot(string, bool)"/> 一次取出根，
    /// 根一经确定就**不再参与后续词法解析**（§2.7「结果的根来自第一个段」）；第一段的余部与其后
    /// 各段一律按组件语义折叠进同一组件列表——后段的前导分隔符自然成为空组件被吸收，因此
    /// **不会重置**整条路径（显式区别于 Python os.path.join，§2.7 裁决）；`.`/`..` 折叠与
    /// 根之上 `..` 的吸收复用 normalize / absolute 同一套原语（CollapseSegments / FoldInto / Render），
    /// 不另造第二份规则，规范化语义与 normalize 完全相同（§2.2）。
    /// 为什么不能「插入分隔符后整体 Normalize」：当首段是以分隔符结尾的纯根（`/`、`//`、`\\?\`）时，
    /// 插入的分隔符会与根尾分隔符相邻形成双前导分隔符而被**重新拆根**——`/` + `a` 得 `//a`，
    /// windows 风格下甚至被误拆成 UNC（server=a）——既违反根归属，也背离 Node
    /// （`path.posix.join('/','a') === '/a'`）与 Go（`filepath.Join("/","a") == "/a"`）。
    /// 空段 → 抛 invalid_path（可区分信号，由命令层映射退出码 3）；
    /// “至少 2 段”属用法约束，由 CLI 层拦截为退出码 2，本纯函数不校验段数。
    /// </summary>
    public static string Join(IReadOnlyList<string> segments, PathStyle style, char sep)
    {
        foreach (string segment in segments)
        {
            if (string.IsNullOrEmpty(segment))
            {
                throw PathxException.InvalidPath("path segment is empty");
            }
        }
        if (segments.Count == 0)
        {
            // 防御：CLI 层已把「少于 2 段」拦为用法错误（退出码 2），纯函数对空段列表仍给出
            // 可区分信号而非裸越界（与 Normalize 的空输入语义一致，§3 退出码宪法）
            throw PathxException.InvalidPath("path is empty");
        }
        // style/sep 不变式：windows ⇒ '\'、unix ⇒ '/'，仅 auto 跟随调用方给定的 sep
        // （与 DetectSeparator 的裁决同源）——把不一致组合挡在入口，不让它静默传播到渲染层
        char outSep = style switch
        {
            PathStyle.Windows => '\\',
            PathStyle.Unix => '/',
            _ => sep,
        };
        bool posix = style == PathStyle.Unix;

        // 根只从第一段拆一次，此后固定不变（后续段永不触发拆根）
        var (root, rest) = SplitRoot(segments[0], posix);
        List<string> parts = CollapseSegments(rest, root is not null, posix);
        for (int i = 1; i < segments.Count; i++)
        {
            FoldInto(parts, segments[i], root is not null, posix);
        }
        return Render(root, parts, outSep);
    }

    /// <summary>
    /// 词法绝对化（设计文档 §2.2 absolute）：path 已带根则仅规范化；
    /// 否则以 base 为基准词法拼接并规范化。base 与 path 可用不同解释风格
    /// （默认 cwd 始终按本机规则解析，不受 --as 约束，§2.1）。
    /// </summary>
    public static string Absolute(string path, PathStyle style, string basePath, PathStyle baseStyle, char sep)
    {
        var (root, parts) = AbsoluteParts(path, style, basePath, baseStyle);
        return Render(root, parts, sep);
    }

    /// <summary>
    /// 词法相对化（设计文档 §2.2 relative）：from 与 to 先各自绝对化再词法比较。
    /// 跨盘符 / 不同 UNC 根之间不存在相对路径 → 抛 no_relative_path（退出码 1）。
    /// Windows 风格根（盘符 / UNC）按忽略大小写比较，Unix 根按大小写敏感比较。
    /// </summary>
    public static string Relative(string from, string to, PathStyle style, string basePath, PathStyle baseStyle, char sep)
    {
        var (rootFrom, partsFrom) = AbsoluteParts(from, style, basePath, baseStyle);
        var (rootTo, partsTo) = AbsoluteParts(to, style, basePath, baseStyle);
        if (!RootsEqual(rootFrom, rootTo))
        {
            throw PathxException.NoRelativePath(rootFrom ?? "(relative)", rootTo ?? "(relative)");
        }

        // Windows 风格根下组件按忽略大小写比较（与平台文件系统语义一致），其余按 ordinal
        StringComparison comparison = IsWindowsStyleRoot(rootFrom)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        int common = 0;
        while (common < partsFrom.Count && common < partsTo.Count
            && string.Equals(partsFrom[common], partsTo[common], comparison))
        {
            common++;
        }

        List<string> result = [];
        for (int i = common; i < partsFrom.Count; i++)
        {
            result.Add("..");
        }
        result.AddRange(partsTo.GetRange(common, partsTo.Count - common));
        return result.Count == 0 ? "." : string.Join(sep, result);
    }

    /// <summary>
    /// 相对化回退阈（设计文档 §2.4 relative --base，v0.3）：
    /// thresholdBase 为 null 时行为与 v0.1 契约逐字一致；否则仅当 to 位于 base 之下（逐组件前缀比较，
    /// 含 to 等于 base 自身）时输出常规相对路径，否则回退输出 to 的绝对化+规范化形态（退出码 0）。
    /// 大小写策略与 relative 既有比较原语完全一致；from 与 to 跨根且 to 在 base 下时仍抛 no_relative_path。
    /// </summary>
    public static RelativeResult RelativeWithBase(
        string from, string to, string? thresholdBase, PathStyle style, string basePath, PathStyle baseStyle, char sep)
    {
        if (thresholdBase is null)
        {
            // --base 缺省：v0.1 行为与 schema 新字段均为 null（§2.4）
            return new RelativeResult(from, to, Relative(from, to, style, basePath, baseStyle, sep));
        }
        if (thresholdBase.Length == 0)
        {
            throw PathxException.InvalidPath("base path is empty"); // 空 base 与空路径语义一致（退出码 3）
        }
        var (rootBase, partsBase) = AbsoluteParts(thresholdBase, style, basePath, baseStyle);
        var (rootTo, partsTo) = AbsoluteParts(to, style, basePath, baseStyle);
        string baseOut = Render(rootBase, partsBase, sep);

        // “to 位于 base 之下”：同根且 base 各组件是 to 的前缀（逐组件比较，非字符串前缀）
        bool under = RootsEqual(rootBase, rootTo) && partsBase.Count <= partsTo.Count;
        if (under)
        {
            StringComparison comparison = IsWindowsStyleRoot(rootBase)
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            for (int i = 0; under && i < partsBase.Count; i++)
            {
                under = string.Equals(partsBase[i], partsTo[i], comparison);
            }
        }
        if (under)
        {
            // 既有算法不变；from/to 跨根时由 Relative 抛 no_relative_path（--base 不改变该错误契约）
            return new RelativeResult(from, to, Relative(from, to, style, basePath, baseStyle, sep), baseOut, false);
        }
        // 不在 base 下 → 回退输出 to 的绝对形态（合法结果非错误，退出码 0）；from 仅做合法性校验
        _ = AbsoluteParts(from, style, basePath, baseStyle);
        return new RelativeResult(from, to, Render(rootTo, partsTo, sep), baseOut, true);
    }

    /// <summary>
    /// 末组件提取与后缀移除（设计文档 §2.4 basename，对标 GNU basename -s）：
    /// 剥离尾部分隔符后取最后一个组件，不做规范化（a/b/.. → ..）；
    /// 根路径输出根本身且 --strip 不生效；后缀匹配固定 Ordinal，整名相等不移除（GNU 行为）。
    /// </summary>
        public static BasenameResult Basename(string input, PathStyle style, char sep, string? strip)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        if (strip is { Length: 0 })
        {
            // CLI 层已将空 --strip 拦为用法错误（退出码 2，§2.4）；纯函数再防御一次：
            // 空后缀会命中 EndsWith("") 产生 Stripped=true 但名字不变的混淆状态，内部误用直接拒绝
            throw PathxException.InvalidPath("strip suffix is empty");
        }
        bool posix = style == PathStyle.Unix;
        var (root, rest) = SplitRoot(input, posix);

        // 剥离尾部分隔符（按解释风格：posix 下 \ 是普通字符）
        int end = rest.Length;
        while (end > 0 && (posix ? rest[end - 1] == '/' : IsSep(rest[end - 1])))
        {
            end--;
        }
        string trimmed = rest[..end];

        if (trimmed.Length == 0)
        {
            // 根路径（无组件）：输出根本身（/ → /；C:\ → C:\），仅此处输出跟随风格；
            // 联合解析下非空输入剥尾后为空必带根（分隔符开头即拆出根），防御性回退原样
            string rootOut = root is null ? input : NormalizeRootSeparators(root, sep);
            return new BasenameResult(input, rootOut, strip, strip is null ? null : false);
        }

        // 取最后一个组件（纯字面，不折叠 . / ..）
        int lastSep = -1;
        for (int i = trimmed.Length - 1; i >= 0; i--)
        {
            if (posix ? trimmed[i] == '/' : IsSep(trimmed[i]))
            {
                lastSep = i;
                break;
            }
        }
        string name = trimmed[(lastSep + 1)..];

        if (strip is null)
        {
            return new BasenameResult(input, name, null, null);
        }
        // 仅当以 suffix 结尾且不等于整个末组件时移除（Ordinal 字节精确，不随平台变化）；
        // suffix 含分隔符时末组件必不以其结尾，EndsWith 自然不匹配 → 原样返回（非错误）
        bool stripped = name.Length > strip.Length && name.EndsWith(strip, StringComparison.Ordinal);
        return new BasenameResult(input, stripped ? name[..^strip.Length] : name, strip, stripped);
    }

    /// <summary>
    /// 结构拆分（设计文档 §2.2 split）：先做与 normalize 相同的词法折叠，再拆出结构成分。
    /// kind 描述解释后的输入结构，不受输出分隔符影响（§2.1）。
    /// </summary>
    public static SplitResult Split(string input, PathStyle style, char sep)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        bool posix = style == PathStyle.Unix;
        var (root, rest) = SplitRoot(input, posix);
        List<string> parts = CollapseSegments(rest, root is not null, posix);

        string kind = ClassifyKind(root, posix);
        string? rootOut = root is null ? null : NormalizeRootSeparators(root, sep);
        string? fileName = parts.Count > 0 ? parts[^1] : null;
        // dir = file_name 的父目录；无父目录（纯根 / 单一相对组件）时为 null
        string? dir = parts.Count switch
        {
            0 => null,
            1 => rootOut,
            _ => Render(root, parts.GetRange(0, parts.Count - 1), sep),
        };
        var (stem, extension, extensions) = SplitExtensions(fileName);
        return new SplitResult(input, kind, rootOut, dir, [.. parts], fileName, stem, extension, extensions);
    }

    /// <summary>
    /// 扩展名切分（设计文档 §2.2 扩展名规则，对标 Python pathlib 的 .suffixes，均不带点）：
    /// file_name 以 . 结尾 → 整体无扩展名；否则剥离全部前导 .（隐藏文件语义）后按 . 分段，
    /// 首段计入 stem，其余各段按原顺序构成 extensions；extension 恒为 extensions 末项。
    /// </summary>
    internal static (string? Stem, string? Extension, string[]? Extensions) SplitExtensions(string? fileName)
    {
        if (fileName is null)
        {
            return (null, null, null); // 不适用字段为 null（如根路径）
        }
        if (fileName.EndsWith('.'))
        {
            return (fileName, null, []); // 以 . 结尾：整体无扩展名
        }
        string core = fileName.TrimStart('.');
        string[] segments = core.Split('.');
        if (segments.Length <= 1)
        {
            return (fileName, null, []); // 无扩展名（含 Makefile、.gitignore）
        }
        string[] extensions = segments[1..];
        string extension = extensions[^1];
        // stem = file_name 去掉最后一个扩展名及其点
        string stem = fileName[..^(extension.Length + 1)];
        return (stem, extension, extensions);
    }

    /// <summary>
    /// 绝对性判定（设计文档 §2.3 isabs）：与 split 的 root != null 等价，kind 同 split。
    /// 盘符相对形式 C:foo 判为绝对（词法核心把 C: 解释为根 C:\，有意区别于 Node.js）。
    /// </summary>
    public static IsAbsResult IsAbs(string input, PathStyle style)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        bool posix = style == PathStyle.Unix;
        var (root, _) = SplitRoot(input, posix);
        return new IsAbsResult(input, root is not null, ClassifyKind(root, posix));
    }

    /// <summary>
    /// 词法同一性比较（设计文档 §2.3 same 词法模式）：两路径各自绝对化 + 规范化后逐组件比较。
    /// 大小写策略与 relative 完全一致（同一比较原语）：Windows 风格根 → OrdinalIgnoreCase，
    /// Unix 根 → Ordinal；<paramref name="forceIgnoreCase"/>（--ci）强制全部 OrdinalIgnoreCase。
    /// </summary>
    public static SameResult SameLexical(
        string a, string b, PathStyle style, string basePath, PathStyle baseStyle, char sep, bool forceIgnoreCase)
    {
        var (rootA, partsA) = AbsoluteParts(a, style, basePath, baseStyle);
        var (rootB, partsB) = AbsoluteParts(b, style, basePath, baseStyle);

        // 两侧均为 Windows 风格根时默认忽略大小写；风格不同的根本身已不等价（合法判定为“不同”）
        bool ignoreCase = forceIgnoreCase || (IsWindowsStyleRoot(rootA) && IsWindowsStyleRoot(rootB));
        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        bool same = RootsEqual(rootA, rootB) && partsA.Count == partsB.Count;
        for (int i = 0; same && i < partsA.Count; i++)
        {
            same = string.Equals(partsA[i], partsB[i], comparison);
        }
        return new SameResult(a, b, "lexical", ignoreCase, same,
            Render(rootA, partsA, sep), Render(rootB, partsB, sep));
    }

    /// <summary>按解释风格判断输入是否含分隔符（posix 下 \ 是普通字符）。</summary>
    private static bool HasSeparator(string input, bool posix)
        => posix ? input.Contains('/') : input.AsSpan().IndexOfAny('/', '\\') >= 0;

    /// <summary>绝对化为结构化 (root, parts)，供 absolute 与 relative 共用。</summary>
    internal static (string? Root, List<string> Parts) AbsoluteParts(
        string path, PathStyle style, string basePath, PathStyle baseStyle)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        if (string.IsNullOrEmpty(basePath))
        {
            throw PathxException.InvalidPath("base path is empty");
        }
        bool posix = style == PathStyle.Unix;
        var (root, rest) = SplitRoot(path, posix);
        if (root is not null)
        {
            return (root, CollapseSegments(rest, rooted: true, posix));
        }
        bool basePosix = baseStyle == PathStyle.Unix;
        var (baseRoot, baseRest) = SplitRoot(basePath, basePosix);
        List<string> parts = CollapseSegments(baseRest, baseRoot is not null, basePosix);
        FoldInto(parts, rest, baseRoot is not null, posix);
        return (baseRoot, parts);
    }

    /// <summary>拆出根前缀（联合解析便捷重载，供既有测试使用）。</summary>
    internal static (string? Root, string Remainder) SplitRoot(string input) => SplitRoot(input, posix: false);

    /// <summary>
    /// 拆出根前缀（若为绝对/带根路径）。返回 (root, 其余部分)；相对路径 root 为 null。
    /// 联合解析支持：盘符 C:\ 与 C:、UNC \\server\share、长路径前缀 \\?\、Unix /；
    /// posix 解析仅识别 /（恰好两个前导 / 为 POSIX 实现定义根，保留）。
    /// 空串守卫：退化输入（如裸 `\\?\` 前缀）会递归到空串，无守卫则下方 input[0] 越界抛
    /// IndexOutOfRangeException——它不是 PathxException，会逃出 CommandRuntime 的错误通道，
    /// 变成裸 .NET 栈写 stderr + 退出码 1（违反 §3 退出码宪法），故此处一律返回确定的 (null, "")。
    /// </summary>
    internal static (string? Root, string Remainder) SplitRoot(string input, bool posix)
    {
        if (input.Length == 0)
        {
            return (null, input); // 空输入无根：调用方各自负责空值语义（normalize/split/isabs/basename 已先抛 invalid_path）
        }
        if (posix)
        {
            if (input[0] != '/')
            {
                return (null, input);
            }
            int slashes = 0;
            while (slashes < input.Length && input[slashes] == '/')
            {
                slashes++;
            }
            // POSIX：恰好两个前导 / 为实现定义根；一个或三个以上折叠为单根
            return slashes == 2 ? ("//", input[2..]) : ("/", input[slashes..]);
        }

        // 长路径前缀 \\?\（原样保留，含 \\?\C:\ 与 \\?\UNC\server\share）
        if (input.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            string after = input[4..];
            if (after.StartsWith("UNC", StringComparison.OrdinalIgnoreCase)
                && (after.Length == 3 || after[3] is '\\' or '/'))
            {
                var (uncRoot, uncRest) = SplitUncRoot(after.Length > 3 ? after[4..] : "");
                return (@"\\?\" + after[..3] + @"\" + uncRoot, uncRest);
            }
            var (innerRoot, innerRest) = SplitRoot(after);
            return (@"\\?\" + (innerRoot ?? ""), innerRoot is null ? after : innerRest);
        }

        // UNC \\server\share（恰好两个前导分隔符 + 非分隔符；POSIX 惯例：三个及以上折叠为单根）
        if (input.Length >= 3 && IsSep(input[0]) && IsSep(input[1]) && !IsSep(input[2]))
        {
            var (uncRoot, uncRest) = SplitUncRoot(input[2..]);
            return (input[..2] + uncRoot, uncRest);
        }

        // 盘符 C:\ 或 C:
        if (input.Length >= 2 && char.IsAsciiLetter(input[0]) && input[1] == ':')
        {
            bool hasSep = input.Length >= 3 && IsSep(input[2]);
            return hasSep ? (input[..3], input[3..]) : (input[..2] + '\\', input[2..]);
        }

        // Unix 根 /
        if (IsSep(input[0]))
        {
            return (input[..1], input[1..]);
        }

        return (null, input);
    }

    /// <summary>从 "server\share\x" 形式拆出 "server\share" 根。</summary>
    private static (string Root, string Remainder) SplitUncRoot(string s)
    {
        int firstSep = IndexOfSep(s, 0);
        if (firstSep < 0)
        {
            return (s, ""); // 只有 server，share 缺失——按原样作根
        }
        int secondSep = IndexOfSep(s, firstSep + 1);
        return secondSep < 0
            ? (s, "")
            : (s[..secondSep], s[(secondSep + 1)..]);
    }

    /// <summary>折叠段序列（联合解析便捷重载，供既有测试使用）。</summary>
    internal static List<string> CollapseSegments(string rest, bool rooted)
        => CollapseSegments(rest, rooted, posix: false);

    /// <summary>折叠段序列：去掉 . 与空段；.. 弹出前段；带根时根之上的 .. 吸收，相对路径保留前导 ..。</summary>
    internal static List<string> CollapseSegments(string rest, bool rooted, bool posix)
    {
        List<string> parts = [];
        FoldInto(parts, rest, rooted, posix);
        return parts;
    }

    /// <summary>把 rest 的各段折叠进已有段列表（absolute 的词法拼接复用同一折叠规则）。</summary>
    private static void FoldInto(List<string> parts, string rest, bool rooted, bool posix)
    {
        string[] segments = posix ? rest.Split('/') : rest.Split('/', '\\');
        foreach (string seg in segments)
        {
            switch (seg)
            {
                case "" or ".":
                    continue;
                case "..":
                    if (parts.Count > 0 && parts[^1] != "..")
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                    else if (!rooted)
                    {
                        parts.Add(".."); // 前导 .. 无法折叠时保留
                    }
                    // rooted 时根之上的 .. 直接吸收
                    continue;
                default:
                    parts.Add(seg);
                    continue;
            }
        }
    }

    /// <summary>把 (root, parts) 渲染为路径字符串；无根且无段时为 "."。</summary>
    internal static string Render(string? root, List<string> parts, char sep)
    {
        if (root is null)
        {
            return parts.Count == 0 ? "." : string.Join(sep, parts);
        }
        string rootOut = NormalizeRootSeparators(root, sep);
        if (parts.Count == 0)
        {
            return rootOut;
        }
        // 根已带结尾分隔符（如 C:\、/、\\server\share\）则直接拼接
        return EndsWithSeparator(rootOut)
            ? rootOut + string.Join(sep, parts)
            : rootOut + sep + string.Join(sep, parts);
    }

    /// <summary>根前缀内部分隔符统一为输出风格（\\?\ 前缀除外，必须保持反斜杠）。</summary>
    internal static string NormalizeRootSeparators(string root, char sep)
    {
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return root; // 长路径前缀语法固定使用反斜杠，原样保留
        }
        if (root.Length >= 2 && IsSep(root[0]) && IsSep(root[1]))
        {
            // UNC：统一为输出分隔符风格
            return string.Create(root.Length, (root, sep), static (span, state) =>
            {
                for (int i = 0; i < state.root.Length; i++)
                {
                    span[i] = IsSep(state.root[i]) ? state.sep : state.root[i];
                }
            });
        }
        if (root.Length == 3 && root[1] == ':')
        {
            return $"{root[0]}:{sep}"; // 盘符根跟随输出风格
        }
        if (root.Length == 1 && IsSep(root[0]))
        {
            return sep.ToString();
        }
        return root;
    }

    /// <summary>split.kind 判定：windows（盘符）、unc、unix（/ 开头）、relative（§2.2）。</summary>
    internal static string ClassifyKind(string? root, bool posix)
    {
        if (root is null)
        {
            return "relative";
        }
        if (posix)
        {
            return "unix"; // posix 解释下带根只可能是 / 开头
        }
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return root[4..].StartsWith("UNC", StringComparison.OrdinalIgnoreCase) ? "unc" : "windows";
        }
        if (root.Length >= 2 && root[1] == ':')
        {
            return "windows";
        }
        if (root.Length >= 2 && IsSep(root[0]) && IsSep(root[1]))
        {
            return "unc";
        }
        return "unix";
    }

    /// <summary>根等价判断：分隔符风格无关；Windows 风格根（盘符 / UNC）忽略大小写。</summary>
    internal static bool RootsEqual(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }
        string ka = CanonicalRootKey(a);
        string kb = CanonicalRootKey(b);
        return string.Equals(ka, kb, StringComparison.Ordinal);
    }

    /// <summary>
    /// 根的规范比较键：分隔符统一为 /；Windows 风格根转小写（忽略大小写语义）；
    /// **裸** server-only UNC 根（双前导分隔符 + 恰一个非分隔符组件 + 可选尾分隔符）剥尾分隔符，
    /// 使 \\server 与 \\server\ 同键（设计文档 §2.3 v0.5 裁决）。
    /// 排除项（§2.3 裁决边界）：任何 `\\?\` 长路径前缀形态（结构性前缀，与拆根同源）——既含退化的 `\\?\` 本身，
    /// 也含 `\\?\UNC\<server>` / `\\?\UNC\<server>\`——一律**不参与**尾分隔符归一，原样返回键；
    /// 否则 `\\?\`（键 `//?/`）会被剥成 `//?` 而与 UNC 根 `\\?`（server="?"）撞键，
    /// 把 same/relative 的判定从 v0.4 的 different 静默翻成 same——超出「server-only UNC」承诺的未文档化扩张。
    /// 正斜杠拼写的裸 server-only UNC 根（如 `//?`、`//?\`）不以 `\\?\` 开头，不受排除波及。
    /// </summary>
    private static string CanonicalRootKey(string root)
    {
        string key = root.Replace('\\', '/');
        if (IsWindowsStyleRoot(root))
        {
            key = key.ToLowerInvariant();
        }
        // `\\?\` 长路径前缀根排除在尾分隔符归一之外（§2.3 v0.5 裁决边界）。
        // 判据基于未规范化 root 的结构性前缀，与 SplitRoot(L441)/NormalizeRootSeparators/ClassifyKind 同源：
        // 正斜杠拼写的裸 server-only UNC 根（如 `//?`、`//?\`）不以 `\\?\` 开头，不会被误排除。
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return key;
        }
        // 仅命中裸 server-only UNC 根形态 "//server/"：剥尾分隔符后与 "//server" 同键。
        // POSIX 实现定义根 "//"（无组件）、Unix 根 "/"、盘符根 "c:/" 均不满足前两字符皆分隔符；
        // 带 share 的 UNC "//server/share" 的首个内部分隔符不是尾字符——三者都不会被误剥。
        if (key.Length > 3 && IsSep(key[0]) && IsSep(key[1]) && key[^1] == '/')
        {
            int lastSep = key.Length - 1;
            if (key.IndexOf('/', 2, lastSep - 2) < 0)
            {
                key = key[..^1];
            }
        }
        return key;
    }

    /// <summary>
    /// 是否 Windows 风格根（盘符 / UNC / \\?\ 前缀）——决定比较是否忽略大小写。
    /// POSIX 实现定义根恰好为两个分隔符（<c>//</c>，无 server 组件）是 Unix 根，必须大小写敏感（§2.3）；
    /// 它只在 <c>--as unix</c> 的拆根结果里出现。联合解析下的 UNC 根至少含 server，长度大于 2。
    /// </summary>
    internal static bool IsWindowsStyleRoot(string? root)
    {
        if (root is null)
        {
            return false;
        }
        if (root.Length >= 2 && root[1] == ':')
        {
            return true; // 盘符根 C:\ / 拆根后补上的 C:\
        }
        // 双前导分隔符且后面还有内容：UNC（//server、\\server\share）或 \\?\ 前缀。
        // 长度恰好为 2 的 "//" 不是 UNC，排除在 Windows 风格之外。
        return root.Length > 2 && IsSep(root[0]) && IsSep(root[1]);
    }

    /// <summary>
    /// 父目录提取（设计文档 §2.8 dirname）：拆根 + 折叠组件 + 去掉最后一个组件 + 渲染输出。
    /// 与 split 的 dir 计算同源；无组件时输出根或 "."（GNU dirname 行为）。
    /// </summary>
    public static DirnameResult Dirname(string input, PathStyle style, char sep)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        bool posix = style == PathStyle.Unix;
        var (root, rest) = SplitRoot(input, posix);
        List<string> parts = CollapseSegments(rest, root is not null, posix);
        // 去掉最后一个组件即为父目录；无组件时 parent 为空列表
        List<string> parent = parts.Count == 0 ? [] : parts.GetRange(0, parts.Count - 1);
        return new DirnameResult(input, Render(root, parent, sep));
    }

    /// <summary>
    /// 路径包含判定（设计文档 §2.8 is-under）：对 base 和 target 各自绝对化 + 规范化后逐组件前缀比较。
    /// 默认严格子目录语义（自身不算 under），orSelf=true 时含自身。
    /// 大小写策略与 same 一致：Windows 风格根 OrdinalIgnoreCase，Unix 根 Ordinal。
    /// </summary>
    public static IsUnderResult IsUnder(
        string target, string basePath, bool orSelf, PathStyle style, string cwd, PathStyle nativeStyle, char sep)
    {
        if (string.IsNullOrEmpty(basePath))
        {
            throw PathxException.InvalidPath("base path is empty");
        }
        if (string.IsNullOrEmpty(target))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        var (rootBase, partsBase) = AbsoluteParts(basePath, style, cwd, nativeStyle);
        var (rootTarget, partsTarget) = AbsoluteParts(target, style, cwd, nativeStyle);

        // 同根且 base 组件数 ≤ target 组件数，再逐组件前缀比较
        bool under = RootsEqual(rootBase, rootTarget) && partsBase.Count <= partsTarget.Count;
        if (under)
        {
            StringComparison comparison = IsWindowsStyleRoot(rootBase)
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            for (int i = 0; under && i < partsBase.Count; i++)
            {
                under = string.Equals(partsBase[i], partsTarget[i], comparison);
            }
        }
        // 严格子目录语义：自身不算 under，除非显式 --or-self
        if (under && !orSelf)
        {
            under = partsTarget.Count > partsBase.Count;
        }
        return new IsUnderResult(
            target, basePath, orSelf, under,
            Render(rootTarget, partsTarget, sep),
            Render(rootBase, partsBase, sep));
    }

    /// <summary>
    /// 最长公共目录（设计文档 §2.9 commonpath，v0.7）：对每条路径拆根 + 折叠组件后取公共前缀。
    /// 不读 cwd、不碰文件系统。混用绝对/相对 → invalid_path；跨根或相对路径无公共组件 → no_common_path。
    /// 比较策略与 is-under / same 一致（Windows 风格根 OrdinalIgnoreCase，其余 Ordinal）；
    /// 输出拼写取第一条路径的根与公共组件（大小写以首条为准）。
    /// “至少 2 条”属用法约束，由 CLI 层拦截为退出码 2；本纯函数允许 ≥1 条以便单测边界。
    /// </summary>
    public static CommonPathResult CommonPath(IReadOnlyList<string> paths, PathStyle style, char sep)
    {
        if (paths.Count == 0)
        {
            throw PathxException.InvalidPath("path is empty");
        }
        foreach (string path in paths)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw PathxException.InvalidPath("path is empty");
            }
        }

        char outSep = style switch
        {
            PathStyle.Windows => '\\',
            PathStyle.Unix => '/',
            _ => sep,
        };
        bool posix = style == PathStyle.Unix;

        var parsed = new (string? Root, List<string> Parts)[paths.Count];
        bool anyRooted = false;
        bool anyUnrooted = false;
        for (int i = 0; i < paths.Count; i++)
        {
            var (root, rest) = SplitRoot(paths[i], posix);
            parsed[i] = (root, CollapseSegments(rest, root is not null, posix));
            if (root is null)
            {
                anyUnrooted = true;
            }
            else
            {
                anyRooted = true;
            }
        }
        if (anyRooted && anyUnrooted)
        {
            throw PathxException.InvalidPath("cannot mix absolute and relative paths");
        }

        string? firstRoot = parsed[0].Root;
        for (int i = 1; i < parsed.Length; i++)
        {
            if (!RootsEqual(firstRoot, parsed[i].Root))
            {
                throw PathxException.NoCommonPath();
            }
        }

        StringComparison comparison = IsWindowsStyleRoot(firstRoot)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        List<string> common = [.. parsed[0].Parts];
        for (int i = 1; i < parsed.Length; i++)
        {
            List<string> parts = parsed[i].Parts;
            int n = 0;
            while (n < common.Count && n < parts.Count
                && string.Equals(common[n], parts[n], comparison))
            {
                n++;
            }
            if (n < common.Count)
            {
                common.RemoveRange(n, common.Count - n);
            }
        }

        if (firstRoot is null && common.Count == 0)
        {
            bool allEmpty = true;
            foreach ((string? _, List<string> parts) in parsed)
            {
                if (parts.Count != 0)
                {
                    allEmpty = false;
                    break;
                }
            }
            if (!allEmpty)
            {
                throw PathxException.NoCommonPath();
            }
        }

        string[] originals = new string[paths.Count];
        for (int i = 0; i < paths.Count; i++)
        {
            originals[i] = paths[i];
        }
        return new CommonPathResult(originals, Render(firstRoot, common, outSep));
    }

    /// <summary>
    /// 非空扩展名合法：不得含 '.'、'/'、'\'。空字符串合法，表示删除最后一个扩展名（§2.10）。
    /// 不 Trim：空白是扩展名内容，不是“空”。
    /// </summary>
    internal static bool IsLegalExtension(string? extension)
    {
        if (extension is null)
        {
            return false;
        }
        foreach (char c in extension)
        {
            if (c is '.' or '/' or '\\')
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 替换或删除最后一个扩展名（设计文档 §2.10 change-extension，v0.8）。
    /// 纯词法、零 I/O。只改末组件：非根先剥尾部分隔符；纯根与末组件恰好为 "." / ".." 时不追加。
    /// 扩展名切分复用 <see cref="SplitExtensions"/>（以 '.' 结尾视为无扩展名，故 a. 添加得到 a..txt）。
    /// 不调用 Normalize / Split / CollapseSegments，因此前缀中的 "."、".." 与重复分隔符原样保留，只按 --as 替换分隔符字符。
    /// 根边界仍用 SplitRoot 定位（盘符 / UNC / POSIX //），根记号按 NormalizeRootSeparators 渲染。
    /// </summary>
    public static ChangeExtensionResult ChangeExtension(string input, string extension, PathStyle style, char sep)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        if (!IsLegalExtension(extension))
        {
            throw PathxException.InvalidExtension(extension);
        }

        bool posix = style == PathStyle.Unix;
        var (root, rest) = SplitRoot(input, posix);

        int end = rest.Length;
        while (end > 0 && IsStyleSep(rest[end - 1], posix))
        {
            end--;
        }
        string trimmed = rest[..end];
        if (trimmed.Length == 0)
        {
            // 纯根：不追加扩展。无根的防御回退原样（非空输入剥尾后为空时联合解析必已拆出根）。
            string rootOut = root is null ? input : NormalizeRootSeparators(root, sep);
            return new ChangeExtensionResult(input, rootOut);
        }

        int lastSep = LastStyleSep(trimmed, posix);
        string name = trimmed[(lastSep + 1)..];
        string prefix = trimmed[..(lastSep + 1)];
        // 末组件恰好是 . 或 ..：不追加扩展（删除本就无扩展名，结果同样不变）。
        string newName = name is "." or ".." ? name : ReplaceLastExtension(name, extension);
        return new ChangeExtensionResult(input, RenderPreservedPrefix(root, prefix, newName, posix, sep));
    }

    /// <summary>按 SplitExtensions 替换或删除末组件的最后一个扩展名。调用方已排除 "." / ".."。</summary>
    private static string ReplaceLastExtension(string fileName, string extension)
    {
        var (stem, ext, _) = SplitExtensions(fileName);
        if (ext is null)
        {
            // 无扩展名：删除不变；添加是原名 + '.' + 新扩展（a. → a..txt，不消除尾点）。
            return extension.Length == 0 ? fileName : fileName + "." + extension;
        }
        string stemText = stem ?? fileName;
        return extension.Length == 0 ? stemText : stemText + "." + extension;
    }

    /// <summary>
    /// 拼接根与未折叠的前缀。前缀里的分隔符换成输出分隔符，其余字符（含 posix 下的 '\'、'.'、'..'）不动。
    /// 根不含尾分隔符且前缀也不以分隔符开头时，补一个输出分隔符（UNC share 与文件名之间的那一个）。
    /// </summary>
    private static string RenderPreservedPrefix(string? root, string prefix, string name, bool posix, char sep)
    {
        string prefixOut = ConvertStyleSeparators(prefix, posix, sep);
        if (root is null)
        {
            return prefixOut + name;
        }
        string rootOut = NormalizeRootSeparators(root, sep);
        if (prefixOut.Length == 0)
        {
            return EndsWithSeparator(rootOut) ? rootOut + name : rootOut + sep + name;
        }
        if (EndsWithSeparator(rootOut) || prefixOut[0] == sep)
        {
            return rootOut + prefixOut + name;
        }
        return rootOut + sep + prefixOut + name;
    }

    private static string ConvertStyleSeparators(string text, bool posix, char sep)
    {
        if (text.Length == 0)
        {
            return text;
        }
        return string.Create(text.Length, (text, posix, sep), static (span, state) =>
        {
            for (int i = 0; i < state.text.Length; i++)
            {
                char c = state.text[i];
                span[i] = IsStyleSep(c, state.posix) ? state.sep : c;
            }
        });
    }

    private static int LastStyleSep(string text, bool posix)
    {
        for (int i = text.Length - 1; i >= 0; i--)
        {
            if (IsStyleSep(text[i], posix))
            {
                return i;
            }
        }
        return -1;
    }

    private static bool IsStyleSep(char c, bool posix) => posix ? c == '/' : IsSep(c);

    private static bool EndsWithSeparator(string s) => s.Length > 0 && IsSep(s[^1]);

    internal static bool IsSep(char c) => c is '/' or '\\';

    private static int IndexOfSep(string s, int start)
    {
        for (int i = start; i < s.Length; i++)
        {
            if (IsSep(s[i]))
            {
                return i;
            }
        }
        return -1;
    }
}
