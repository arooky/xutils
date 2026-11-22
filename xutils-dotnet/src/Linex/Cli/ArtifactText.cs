namespace Linex;

/// <summary>把静态工件写成 UTF-8、无 BOM、LF 行尾。不读 stdin。</summary>
internal static class ArtifactText
{
    internal static string Normalize(string text)
    {
        string lf = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        if (lf.Length > 0 && lf[0] == '\uFEFF')
        {
            lf = lf[1..];
        }

        if (lf.Length == 0 || lf[^1] != '\n')
        {
            lf += "\n";
        }

        return lf;
    }

    internal static void Write(string text) => Console.Write(Normalize(text));
}
