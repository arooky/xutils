using System.Net.Sockets;
using System.Runtime.InteropServices;
using Whichx;

namespace Whichx.Tests;

public sealed class SystemExecutableProbeTests
{
    [DllImport("libc", SetLastError = true)]
    private static extern int mkfifo(string pathname, uint mode);

    [DllImport("libc")]
    private static extern uint getuid();

    [UnixOnlyFact]
    public void Unix_OwnerWithoutExecute_DoesNotShadowLaterFile()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temp = new TempPath();
        string first = temp.Dir("first"), second = temp.Dir("second");
        string target = TempPath.Exe(first, "demo");
        string fallback = TempPath.Exe(second, "demo");
        string path = CliRunner.JoinPath(first, second);
        File.CreateSymbolicLink(Path.Combine(first, "alias"), target);
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite
            | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);

        // Linux 的 root 只要目标有任一执行位即可通过 X_OK。普通用户另由 AOT 专项强制实跑。
        bool privileged = getuid() == 0;
        var probe = new SystemExecutableProbe();
        Assert.Equal(privileged, probe.IsExecutableFile(target));
        Assert.Equal(privileged, probe.IsExecutableFile(Path.Combine(first, "alias")));
        CliResult found = CliRunner.Run(null, path, null, "demo");
        Assert.Equal(0, found.Exit);
        Assert.Empty(found.StdErr);
        Assert.Equal((privileged ? target : fallback) + "\n", found.StdOut);

        File.SetUnixFileMode(target, UnixFileMode.UserExecute);
        Assert.True(probe.IsExecutableFile(target));
        Assert.True(probe.IsExecutableFile(Path.Combine(first, "alias")));
        Assert.Equal(target + "\n" + fallback + "\n", CliRunner.Run(null, path, null, "-a", "demo").StdOut);
    }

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
