namespace Jsoncheck;

internal sealed class ResponseFileCache() : XUtils.Cli.ResponseExpansion<JsoncheckException>(
    ResponseFileInput.Open, JsoncheckException.Usage)
{
}
