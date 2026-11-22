using System.Text;

namespace Pathx;

/// <summary>
/// shell 引用/转义（设计文档 §2.3 quote）。纯词法：不验证存在性、不规范化、不换分隔符，
/// 只按目标 shell 的规则包裹或逐字符转义。auto 探测只用低成本环境线索（不探测父进程）。
/// </summary>
public static class PathQuote
{
    public const string Auto = "auto";
    public const string Bash = "bash";
    public const string PowerShell = "powershell";
    public const string Cmd = "cmd";

    /// <summary>SHELL 环境变量文件名匹配的已知 POSIX shell（均映射为 bash 规则）。</summary>
    private static readonly string[] KnownPosixShells = ["bash", "zsh", "dash", "sh"];

    /// <summary>
    /// auto 探测（纯函数版，便于单测）：
    /// 1) PSModulePath 非空且平台为 Windows → powershell；
    /// 2) SHELL 非空且其文件名为已知 POSIX shell（bash/zsh/sh/dash）→ bash；
    /// 3) 回退：Windows → powershell，其他平台 → bash。
    /// 第 2 步按文件名整体匹配已知 POSIX shell 清单（与文档 §2.3 一致）——安全理由：
    /// 尾部匹配会把 fish（以 sh 结尾但转义规则不同）误判为 bash，产生不安全的引用形式。
    /// </summary>
    public static string DetectShell(string? psModulePath, string? shellEnv, bool isWindows)
    {
        if (isWindows && !string.IsNullOrEmpty(psModulePath))
        {
            return PowerShell;
        }
        if (!string.IsNullOrEmpty(shellEnv))
        {
            string name = shellEnv[(shellEnv.LastIndexOfAny(['/', '\\']) + 1)..];
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^4];
            }
            foreach (string known in KnownPosixShells)
            {
                if (name.Equals(known, StringComparison.OrdinalIgnoreCase))
                {
                    return Bash; // zsh/sh/dash 的单引号规则与 bash 兼容
                }
            }
        }
        return isWindows ? PowerShell : Bash;
    }

    /// <summary>auto 探测（读环境变量的包装；探测依据由调用方按 -v 写 stderr）。</summary>
    public static string DetectShellFromEnvironment()
        => DetectShell(
            Environment.GetEnvironmentVariable("PSModulePath"),
            Environment.GetEnvironmentVariable("SHELL"),
            OperatingSystem.IsWindows());

    /// <summary>
    /// 按 §2.3 转义规则表引用；<paramref name="shell"/> 必须是已探测后的具体 shell（不接受 auto）。
    /// cmd + --raw 属用法错误（退出码 2），由 CLI 层拦截，不进入本方法。
    /// </summary>
    public static QuoteResult Quote(string input, string shell, bool raw)
    {
        string quoted = shell switch
        {
            Bash => raw ? BashRaw(input) : BashQuoted(input),
            PowerShell => raw ? PowerShellRaw(input) : PowerShellQuoted(input),
            Cmd => CmdQuoted(input),
            _ => throw PathxException.Unquotable($"unknown shell '{shell}'"),
        };
        return new QuoteResult(input, shell, raw, quoted);
    }

    // ---- bash ----

    /// <summary>bash 无需转义的字符集（对齐 printf %q 惯例）：[A-Za-z0-9_./:=@%+-]。</summary>
    private static bool BashSafe(char c)
        => char.IsAsciiLetterOrDigit(c)
            || c is '_' or '.' or '/' or ':' or '=' or '@' or '%' or '+' or '-';

    /// <summary>bash 默认：单引号包裹，内嵌 ' → '\''；无需引用的路径原样输出；空输入 → ''。</summary>
    private static string BashQuoted(string input)
    {
        if (input.Length > 0 && input.All(BashSafe))
        {
            return input;
        }
        return $"'{input.Replace("'", @"'\''")}'";
    }

    /// <summary>
    /// bash --raw：仅对非安全字符逐个前置 \；空输入输出空行。
    /// 含换行/回车 → unquotable（退出码 3）：反斜杠前置换行是 bash 续行符（换行被吞掉），
    /// raw 模式无法安全逐字符转义（与 cmd + 换行同一错误码，§2.3）。
    /// </summary>
    private static string BashRaw(string input)
    {
        if (input.Contains('\n') || input.Contains('\r'))
        {
            throw PathxException.Unquotable(
                "bash raw mode cannot safely escape a newline (backslash-newline is a line continuation)");
        }
        var sb = new StringBuilder(input.Length);
        // 每个 Unicode 标量只加一个反斜杠，不能在 UTF-16 代理对之间插入字符。
        foreach (Rune rune in input.EnumerateRunes())
        {
            if (!rune.IsAscii || !BashSafe((char)rune.Value)) sb.Append('\\');
            sb.Append(rune.ToString());
        }
        return sb.ToString();
    }

    // ---- powershell ----

    /// <summary>
    /// PowerShell 元字符（§2.3 规则表），含管道/重定向/通配符五字符（评审修复：
    /// 缺失时形如 "a.txt|Get-Process" 的输入会原样输出，粘贴即执行注入）；
    /// 控制字符（含换行/制表）同样需要引号包裹才安全。
    /// </summary>
    private static bool PowerShellMeta(char c)
        => c is ' ' or '\'' or '"' or '`' or '$' or '(' or ')' or '{' or '}'
            or ';' or ',' or '@' or '&' or '#' or '[' or ']'
            or '|' or '<' or '>' or '*' or '?'
            || char.IsWhiteSpace(c) || c < ' ' || c is '\u2018' or '\u2019' or '\u201c' or '\u201d';

    /// <summary>PowerShell 默认：单引号包裹，内嵌 ' 双写；无需引用的路径原样输出；空输入 → ''。</summary>
    private static string PowerShellQuoted(string input)
    {
        if (input.Length > 0 && !input.Any(PowerShellMeta))
        {
            return input;
        }
        var text = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            text.Append(c);
            if (c is '\'' or '\u2018' or '\u2019') text.Append(c);
        }
        return $"'{text}'";
    }

    /// <summary>
    /// PowerShell --raw：对元字符逐个前置反引号；空输入输出空行。
    /// 含换行/回车 → unquotable（退出码 3）：反引号前置换行同样是 PowerShell 续行符，
    /// 与 bash --raw 同规则（§2.3）。
    /// </summary>
    private static string PowerShellRaw(string input)
    {
        if (input.Contains('\n') || input.Contains('\r'))
        {
            throw PathxException.Unquotable(
                "powershell raw mode cannot safely escape a newline (backtick-newline is a line continuation)");
        }
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (PowerShellMeta(c) && (c >= ' ' || char.IsWhiteSpace(c)))
            {
                sb.Append('`'); // 制表符与 Unicode 空白同样必须转义，防止参数被拆分
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ---- cmd ----

    /// <summary>cmd 的分隔/元字符需要双引号；此路径仅用于直接调用原生程序。</summary>
    private static bool CmdNeedsQuoting(char c)
        => c is ' ' or '&' or '|' or '<' or '>' or '^' or '(' or ')' || c < ' ';

    /// <summary>0.8.1 用户批准的有限 cmd 支持；不支持变量展开字符、双引号、NUL、CR/LF。</summary>
    private static string CmdQuoted(string input)
    {
        if (input.IndexOfAny(['%', '!', '"', '\0', '\r', '\n']) >= 0)
        {
            throw PathxException.Unquotable(
                "cmd cannot safely represent %, !, quotes, NUL or a newline across invocation contexts");
        }
        if (input.Length > 0 && !input.Any(CmdNeedsQuoting)) return input;
        int trailing = 0;
        for (int i = input.Length - 1; i >= 0 && input[i] == '\\'; i--) trailing++;
        // Windows argv 规则：结束双引号前的反斜杠须加倍，否则会吞掉结束引号。
        return "\"" + input + new string('\\', trailing) + "\"";
    }
}
