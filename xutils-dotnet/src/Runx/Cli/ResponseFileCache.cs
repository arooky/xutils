namespace Runx;

internal sealed class ResponseFileCache() : XUtils.Cli.ResponseExpansion<RunxException>(
    ResponseFileInput.Open, RunxException.Usage)
{
}
