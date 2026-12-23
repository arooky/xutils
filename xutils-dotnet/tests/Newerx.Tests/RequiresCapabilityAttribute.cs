namespace Newerx.Tests;

/// <summary>
/// 发现期探测平台能力。做不到时把原因写入 Skip，测试不计为通过。
/// </summary>
public sealed class RequiresCapabilityAttribute : FactAttribute
{
    public RequiresCapabilityAttribute(string capability)
    {
        try
        {
            string? reason = Probe(capability);
            if (!string.IsNullOrEmpty(reason))
            {
                Skip = reason;
            }
        }
        catch (Exception ex)
        {
            Skip = "能力探测失败：" + ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static string? Probe(string capability)
    {
        string root = Directory.CreateTempSubdirectory("newerx-cap-").FullName;
        try
        {
            return capability switch
            {
                "symlink" => ProbeDirLink(root, CliTests.DirLinkKind.Symlink),
                "linux" => OperatingSystem.IsLinux() ? null : "仅 Linux 的原始路径解析",
                "junction" => ProbeDirLink(root, CliTests.DirLinkKind.Junction),
                "deny-list" => ProbeDenyList(root),
                "content-block" => ProbeContentBlock(root),
                _ => "未知能力：" + capability,
            };
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string? ProbeDirLink(string root, CliTests.DirLinkKind kind)
    {
        string target = Path.Combine(root, "target");
        string link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        if (CliTests.TryCreateDirLink(kind, link, target, out string reason))
        {
            return null;
        }

        return reason;
    }

    private static string? ProbeDenyList(string root)
    {
        string dir = Path.Combine(root, "secret");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
        if (CliTests.TryDenyList(dir, out string reason))
        {
            CliTests.TryAllowList(dir);
            return null;
        }

        return reason;
    }

    private static string? ProbeContentBlock(string root)
    {
        string path = Path.Combine(root, "special");
        if (CliTests.TryCreateContentBlocked(path, out string reason))
        {
            CliTests.TryRestoreContent(path);
            return null;
        }

        return reason;
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return;
            }

            foreach (string child in Directory.EnumerateFileSystemEntries(root))
            {
                FileAttributes attr = File.GetAttributes(child);
                if ((attr & FileAttributes.ReparsePoint) != 0)
                {
                    if ((attr & FileAttributes.Directory) != 0)
                    {
                        Directory.Delete(child, recursive: false);
                    }
                    else
                    {
                        File.Delete(child);
                    }
                }
            }

            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
