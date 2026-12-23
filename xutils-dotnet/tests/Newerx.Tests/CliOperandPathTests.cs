using System.Text.Json;
using Newerx;

namespace Newerx.Tests;

public partial class CliTests
{
    [Fact]
    public void OperandPath_TrailingSeparatorRequiresDirectory()
    {
        using var tmp = new TempDir();
        string file = tmp.Write("plain"), other = tmp.Write("folder/item");
        string dir = Path.GetDirectoryName(other)!;
        string invalid = file + Path.DirectorySeparatorChar;
        AssertPathFailure(Run("--json", invalid, other), 4, "not_found");
        AssertPathFailure(Run("--json", other, invalid), 4, "not_found");
        CliResult text = Run(invalid, other);
        Assert.Equal(4, text.Exit);
        Assert.Empty(text.StdOut);
        Assert.Contains(invalid, text.StdErr);
        Assert.Equal(1, Run(dir + Path.DirectorySeparatorChar, dir).Exit);
        Assert.Equal(1, Run("--recursive", dir + Path.DirectorySeparatorChar, dir).Exit);
        Assert.Equal(1, Run(Path.Combine(dir, "..", "plain"), file).Exit);
    }

    [RequiresCapability("linux")]
    public void OperandPath_RealDirectoryComesBeforeParentStep()
    {
        using var tmp = new TempDir();
        string actual = tmp.Write("real/tree/叶"), other = tmp.Write("other/item"), decoy = tmp.Write("tree/叶");
        Directory.CreateDirectory(Path.Combine(tmp.Root, "real/sub"));
        Directory.CreateSymbolicLink(Path.Combine(tmp.Root, "jump"), "real/sub");
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (string file in new[] { actual, other, decoy })
            SetUtc(Path.GetDirectoryName(file)!, old);
        SetUtc(actual, old.AddDays(2));
        SetUtc(other, old.AddDays(1));
        SetUtc(decoy, old);

        const string input = "jump/../tree/叶";
        Assert.Equal("first\n", RunInCwd(tmp.Root, "-q", input, "other/item").StdOut);
        Assert.Equal(1, RunInCwd(tmp.Root, "other/item", input).Exit);
        CliResult result = RunInCwd(tmp.Root, "--json", "--recursive", "jump/../tree", "other");
        Assert.Equal(0, result.Exit);
        JsonElement data = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal("jump/../tree", data.GetProperty("first").GetString());
        Assert.Equal(actual, data.GetProperty("first_evidence_path").GetString());
        Assert.Equal(other, data.GetProperty("second_evidence_path").GetString());
        Assert.Equal("first", data.GetProperty("newer").GetString());
    }

    [RequiresCapability("symlink")]
    public void OperandPath_TargetChangesAfterValidationCannotRedirectEitherScan()
    {
        using var tmp = new TempDir();
        string actual = tmp.Write("real/root/leaf"), alternate = tmp.Write("outside/root/leaf");
        string other = tmp.Write("second/item");
        string alias = Path.Combine(tmp.Root, "alias");
        Directory.CreateSymbolicLink(alias, Path.Combine(tmp.Root, "real"));
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (string file in new[] { actual, alternate, other })
            SetUtc(Path.GetDirectoryName(file)!, old);
        SetUtc(actual, old.AddDays(1));
        SetUtc(other, old.AddDays(2));
        SetUtc(alternate, old.AddDays(3));
        lock (TreeMtime.ScanGate)
        {
            bool changed = false;
            TreeMtime.BeforeEnumerate = _ =>
            {
                TreeMtime.BeforeEnumerate = null;
                Directory.Delete(alias);
                Directory.CreateSymbolicLink(alias, Path.Combine(tmp.Root, "outside"));
                changed = true;
            };
            try
            {
                CliResult result = RunInCwd(tmp.Root, "--json", "--recursive", "second", "alias/root");
                Assert.True(changed);
                Assert.Equal(0, result.Exit);
                string expected = OperatingSystem.IsLinux() ? actual : Path.Combine(alias, "root", "leaf");
                Assert.Equal(expected, Envelope(result.StdOut).GetProperty("result").GetProperty("second_evidence_path").GetString());
            }
            finally { TreeMtime.BeforeEnumerate = null; }
        }
    }

    [RequiresCapability("linux")]
    public void OperandPath_OrdinaryFileOrMissingParentIsNotADirectory()
    {
        using var tmp = new TempDir();
        tmp.Write("plain");
        tmp.Write("tree/item");
        foreach (string invalid in new[] { "plain/../tree", "missing/../tree", "plain/.", "plain/./" })
        {
            AssertPathFailure(RunInCwd(tmp.Root, "--json", invalid, "tree"), 4, "not_found");
            AssertPathFailure(RunInCwd(tmp.Root, "--json", "--recursive", "tree", invalid), 4, "not_found");
        }
    }

    [Fact]
    public void OperandPath_RootEvidenceUsesTheEnumeratedHandle()
    {
        using var tmp = new TempDir();
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(tmp.Root, old);
        lock (TreeMtime.ScanGate)
        {
            TreeMtime.BeforeEnumerate = dir => SetUtc(dir, old.AddDays(1));
            try
            {
                EffectiveMtime observed = TreeMtime.ReadEffective(tmp.Root);
                Assert.Equal(old.AddDays(1), observed.MtimeUtc);
            }
            finally { TreeMtime.BeforeEnumerate = null; }
        }
    }

    [Fact]
    public void OperandPath_SubdirectoryEvidenceUsesTheEnumeratedHandle()
    {
        using var tmp = new TempDir();
        string branch = Directory.CreateDirectory(Path.Combine(tmp.Root, "branch")).FullName;
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(tmp.Root, old);
        SetUtc(branch, old);
        lock (TreeMtime.ScanGate)
        {
            TreeMtime.BeforeEnumerate = dir =>
            {
                if (dir == branch) SetUtc(branch, old.AddDays(1));
            };
            try
            {
                EffectiveMtime observed = TreeMtime.ReadEffective(tmp.Root);
                Assert.Equal(branch, observed.EvidencePath);
                Assert.Equal(old.AddDays(1), observed.MtimeUtc);
            }
            finally { TreeMtime.BeforeEnumerate = null; }
        }
    }

    [RequiresCapability("symlink")]
    public void OperandPath_DirectoryReplacedWithLinkCannotBecomeEvidence()
    {
        using var tmp = new TempDir();
        string root = Directory.CreateDirectory(Path.Combine(tmp.Root, "root")).FullName;
        string branch = Directory.CreateDirectory(Path.Combine(root, "branch")).FullName;
        string outside = tmp.Write("outside/item");
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(root, old);
        SetUtc(branch, old.AddDays(1));
        SetUtc(outside, old.AddDays(2));
        lock (TreeMtime.ScanGate)
        {
            bool changed = false;
            TreeMtime.BeforeEnumerate = dir =>
            {
                if (dir != branch) return;
                Directory.Delete(branch);
                Directory.CreateSymbolicLink(branch, Path.GetDirectoryName(outside)!);
                changed = true;
            };
            try
            {
                EffectiveMtime observed = TreeMtime.ReadEffective(root);
                Assert.True(changed);
                Assert.Equal(root, observed.EvidencePath);
                Assert.Equal(old, observed.MtimeUtc);
            }
            finally { TreeMtime.BeforeEnumerate = null; }
        }
    }

    [RequiresCapability("symlink")]
    public void OperandPath_SlashAndDotCannotBypassRootLinkRejection()
    {
        using var tmp = new TempDir();
        string real = Directory.CreateDirectory(Path.Combine(tmp.Root, "dir")).FullName;
        string link = Path.Combine(tmp.Root, "link");
        Directory.CreateSymbolicLink(link, real);
        foreach (string invalid in new[] { link + "/", link + "//.", link + "/././" })
        {
            AssertPathFailure(Run("--json", invalid, real), 3, "not_a_file");
            AssertPathFailure(Run("--json", "--recursive", real, invalid), 3, "not_a_file");
        }
    }

    private static void AssertPathFailure(CliResult result, int exit, string code)
    {
        Assert.Equal(exit, result.Exit);
        Assert.Empty(result.StdErr);
        JsonElement payload = Envelope(result.StdOut);
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("result").ValueKind);
        Assert.Equal(code, payload.GetProperty("error").GetProperty("code").GetString());
    }
}
