namespace Timex;

/// <summary>timex 退出码（conventions §2；无工具自定义码段）。</summary>
internal static class ExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int InvalidInput = 3;
    public const int Timeout = 124;
}
