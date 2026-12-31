namespace Envx;

/// <summary>
/// 环境变量名校验（设计文档 §2.2）。纯函数，零 I/O。
/// </summary>
internal static class EnvName
{
    /// <summary>
    /// 校验名称本身。单独的 '-' 可以是配置键，由位置参数和名称清单分别处理歧义。
    /// </summary>
    internal static string? InvalidReason(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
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
