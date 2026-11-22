using System.Text;

namespace Whichx;

/// <summary>标准流显式使用无 BOM UTF-8；不切换宿主控制台代码页。</summary>
internal static class Utf8StandardStreams
{
    internal static int Run(Func<int> action)
    {
        TextReader oldIn = Console.In;
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var input = new StreamReader(Console.OpenStandardInput(), encoding, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        using var output = new StreamWriter(Console.OpenStandardOutput(), encoding, leaveOpen: true) { AutoFlush = true };
        using var error = new StreamWriter(Console.OpenStandardError(), encoding, leaveOpen: true) { AutoFlush = true };
        try
        {
            Console.SetIn(input);
            Console.SetOut(output);
            Console.SetError(error);
            return action();
        }
        finally
        {
            Console.SetIn(oldIn);
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }
}
