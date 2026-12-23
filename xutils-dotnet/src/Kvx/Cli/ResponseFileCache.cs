namespace Kvx;

internal sealed class ResponseFileCache() : XUtils.Cli.ResponseExpansion<KvxException>(
    ResponseFileInput.Open, KvxException.Usage)
{
}
