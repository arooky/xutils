namespace Envx;

/// <summary>
/// <c>--target</c> 取值（设计文档 §2.2）。<see cref="Parse"/> 为纯函数，零 I/O；
/// <see cref="EnsureSupported"/> 只读 OS 身份，不读环境块。
/// </summary>
internal static class EnvTarget
{
    internal const string Process = "process";
    internal const string User = "user";
    internal const string Machine = "machine";

    /// <summary>
    /// 合法则返回规范化词；否则返回 null。只接受小写 <c>process|user|machine</c>。
    /// </summary>
    internal static string? Parse(string? raw)
    {
        if (raw is Process or User or Machine)
        {
            return raw;
        }

        return null;
    }

    /// <summary>把已校验的词映射为 BCL 目标。调用前必须先 <see cref="Parse"/>。</summary>
    internal static EnvironmentVariableTarget ToBcl(string token) => token switch
    {
        Process => EnvironmentVariableTarget.Process,
        User => EnvironmentVariableTarget.User,
        Machine => EnvironmentVariableTarget.Machine,
        _ => throw new ArgumentOutOfRangeException(nameof(token), token, "target was not parsed"),
    };

    /// <summary>
    /// <c>process</c> 任意平台；<c>user</c>/<c>machine</c> 仅 Windows。
    /// 非 Windows 抛 <c>unsupported_target</c>，不把 Unix 假装成注册表。
    /// </summary>
    internal static void EnsureSupported(string token)
    {
        if (token == Process)
        {
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw EnvxException.UnsupportedTarget($"target '{token}' is not supported on this OS");
        }
    }
}
