using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal static partial class NativeOutput
{
    internal static void Error(string text)
    {
        using FileStream stream = OpenError();
        stream.Write(Encoding.UTF8.GetBytes(text));
    }

    internal static FileStream OpenError()
    {
        nint value = OperatingSystem.IsWindows() ? GetStdHandle(-12) : 2;
        return new FileStream(new SafeFileHandle(value, ownsHandle: false), FileAccess.Write, bufferSize: 0);
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int standardHandle);
}
