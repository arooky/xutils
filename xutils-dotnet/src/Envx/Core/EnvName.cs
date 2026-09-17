namespace Envx;

/// <summary>
/// 环境变量名校验（设计文档 §2.2）。纯函数，零 I/O。
/// </summary>
internal static class EnvName
{
    /// <summary>
    /// 合法则返回 null；否则返回人类可读原因（空名称 / 单独 '-' / 含 '=' 或 NUL）。
    /// </summary>
    internal static string? InvalidReason(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "-")
        {
            return "name is empty";
        }

        if (name.Contains('='))
        {
            return "name contains '='";
        }

        if (name.Contains('\0'))
        {
            return "name contains NUL";
        }

        return null;
    }
}
