namespace Kvx;

/// <summary>解析后的真实输入方言。</summary>
internal enum KvDialect
{
    EnvIni,
    Toml,
    Yaml,
}

/// <summary>
/// --format 取值到方言的决策（设计文档 §2.4.2）。纯函数、零 I/O：只看 flag 与参数 token 的字符串。
/// auto 只按文件名后缀白名单推断，不嗅探内容，不猜测、不回退。
/// </summary>
internal static class InputFormat
{
    internal const string Toml = "toml";
    internal const string Yaml = "yaml";
    internal const string Auto = "auto";

    internal static bool IsAuto(string? flag) => string.Equals(flag, Auto, StringComparison.Ordinal);

    /// <summary>
    /// 缺省 → env/INI（不看文件名）；toml → TOML（不看后缀）；auto → 按后缀推断。
    /// auto 遇到精确 <c>-</c> 是用法错误；未列入白名单的后缀是 <c>unsupported_format</c>。
    /// </summary>
    internal static KvDialect Resolve(string? flag, string source)
    {
        if (string.IsNullOrEmpty(flag))
        {
            return KvDialect.EnvIni;
        }

        if (string.Equals(flag, Toml, StringComparison.Ordinal))
        {
            return KvDialect.Toml;
        }

        if (string.Equals(flag, Yaml, StringComparison.Ordinal))
        {
            return KvDialect.Yaml;
        }

        if (IsAuto(flag))
        {
            if (source == "-")
            {
                throw StdinRejected();
            }

            return FromSuffix(source);
        }

        throw KvxException.Usage($"unknown --format '{flag}'");
    }

    internal static KvxException StdinRejected()
        => KvxException.Usage("--format auto cannot infer a dialect from stdin '-'");

    /// <summary>
    /// 白名单：.toml → TOML；.env / .ini → env/INI（OrdinalIgnoreCase）。
    /// 文件名恰为 .env 时扩展名就是 .env；.env.local、无后缀与其他后缀一律拒绝。
    /// </summary>
    private static KvDialect FromSuffix(string source)
    {
        string extension = Path.GetExtension(Path.GetFileName(source));
        if (extension.Equals(".toml", StringComparison.OrdinalIgnoreCase))
        {
            return KvDialect.Toml;
        }

        if (extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".yml", StringComparison.OrdinalIgnoreCase))
        {
            return KvDialect.Yaml;
        }

        if (extension.Equals(".env", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".ini", StringComparison.OrdinalIgnoreCase))
        {
            return KvDialect.EnvIni;
        }

        throw KvxException.UnsupportedFormat(source);
    }
}
