using System.Security.Cryptography;

namespace Runx;

internal sealed record CaptureDigests(string Stdout, string Stderr)
{
    internal static string Compute(Stream stream)
    {
        Stream file = stream is TeeStream tee ? tee.Capture : stream;
        file.Position = 0;
        string digest = Convert.ToHexStringLower(SHA256.HashData(file));
        file.Position = 0;
        return digest;
    }
}
