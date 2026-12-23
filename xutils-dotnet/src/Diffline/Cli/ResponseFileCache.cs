namespace Diffline;

internal sealed class ResponseFileCache() : XUtils.Cli.ResponseExpansion<DifflineException>(
    CommandRuntime.OpenResponseFile, DifflineException.Usage)
{
}
