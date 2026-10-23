using System.Text;

namespace Linex;

/// <summary>把静态工件写成 UTF-8、无 BOM、LF 行尾。不读 stdin。</summary>
internal static class ArtifactText
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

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

    internal static void Write(string text)
    {
        string lf = Normalize(text);
        // SetOut(StringWriter) 会被包成同步 TextWriter，is StringWriter 判断不到。
        // StringWriter 的编码是 UTF-16；控制台和重定向流不是。测试捕获走文本，工件走原始字节。
        if (Console.Out.Encoding.CodePage == Encoding.Unicode.CodePage)
        {
            Console.Write(lf);
            return;
        }

        // Console.Out 在重定向时常常是同步包装，Console.Write 会按系统代码页编码。
        // 工件字节直接写入标准输出，避免中文 Windows 把脚本写成 GBK。
        try
        {
            Console.OutputEncoding = Utf8NoBom;
        }
        catch (IOException)
        {
        }

        Stream stream = Console.OpenStandardOutput();
        byte[] bytes = Utf8NoBom.GetBytes(lf);
        stream.Write(bytes);
        stream.Flush();
    }
}
