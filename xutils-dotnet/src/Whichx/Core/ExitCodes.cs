namespace Whichx;

/// <summary>全局契约退出码（docs/conventions.md §2）。</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int ResultNo = 1;
    public const int Usage = 2;
    public const int InvalidInput = 3;
    public const int NotFound = 4;
    public const int PermissionDenied = 5;
    public const int Timeout = 124;
}
