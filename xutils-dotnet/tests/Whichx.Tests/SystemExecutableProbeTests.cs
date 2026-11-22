using System.Net.Sockets;
using System.Runtime.InteropServices;
using Whichx;

namespace Whichx.Tests;

public sealed class SystemExecutableProbeTests
{
    [DllImport("libc", SetLastError = true)]
    private static extern int mkfifo(string pathname, uint mode);

    [UnixOnlyFact]
    public void Unix_SpecialFilesAndTheirLinks_AreNeverExecutableCandidates()
    {
        if (OperatingSystem.IsWindows()) return; // 与发现期跳过一致，供平台分析器识别。
        using var temp = new TempPath();
        string fifo = Path.Combine(temp.Root, "fifo");
        Assert.Equal(0, mkfifo(fifo, 0x1ED)); // 0755：x位不能把FIFO变成普通文件。
        string socketPath = Path.Combine(temp.Root, "socket");
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(socketPath));
        File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var probe = new SystemExecutableProbe();
        foreach (string target in new[] { fifo, socketPath, "/dev/null" })
        {
            Assert.False(probe.IsExecutableFile(target));
            string link = Path.Combine(temp.Root, Path.GetFileName(target) + "-link");
            File.CreateSymbolicLink(link, target);
            Assert.False(probe.IsExecutableFile(link));
        }
        string regular = TempPath.Exe(temp.Root, "regular");
        Assert.True(probe.IsExecutableFile(regular));
        string regularLink = Path.Combine(temp.Root, "regular-link");
        File.CreateSymbolicLink(regularLink, regular);
        Assert.True(probe.IsExecutableFile(regularLink));
        File.SetUnixFileMode(regular, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.False(probe.IsExecutableFile(regular));
        Assert.False(probe.IsExecutableFile(regularLink));
    }
}
