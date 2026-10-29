using System.Diagnostics;

namespace Gitwhy.Tests;

/// <summary>
/// 测试里的 git 不继承用户的 HOME、配置、模板、hooks 和 GIT_DIR。
/// 只改子进程环境，不写用户的全局 Git 配置。
/// </summary>
internal static class GitTestIsolation
{
    internal const string AuthorName = "Tester";
    internal const string AuthorEmail = "tester@example.com";
    internal const string When = "2020-01-01T00:00:00+00:00";

    private static readonly string SharedHome = Directory.CreateTempSubdirectory("gitwhy-home-").FullName;
    private static readonly string SharedTemplate = Directory.CreateTempSubdirectory("gitwhy-template-").FullName;

    private static readonly string[] ExactLeaks =
    [
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_NAMESPACE",
        "GIT_COMMON_DIR",
        "GIT_CEILING_DIRECTORIES",
        "GIT_DISCOVERY_ACROSS_FILESYSTEM",
        "GIT_PREFIX",
        "GIT_CONFIG",
        "GIT_CONFIG_GLOBAL",
        "GIT_CONFIG_SYSTEM",
        "GIT_CONFIG_COUNT",
        "GIT_CONFIG_PARAMETERS",
        "GIT_CONFIG_NOSYSTEM",
        "GIT_AUTHOR_NAME",
        "GIT_AUTHOR_EMAIL",
        "GIT_AUTHOR_DATE",
        "GIT_COMMITTER_NAME",
        "GIT_COMMITTER_EMAIL",
        "GIT_COMMITTER_DATE",
        "GIT_TEMPLATE_DIR",
        "GIT_LITERAL_PATHSPECS",
        "GIT_GLOB_PATHSPECS",
        "GIT_NOGLOB_PATHSPECS",
        "GIT_ICASE_PATHSPECS",
        "GIT_OPTIONAL_LOCKS",
        "GIT_QUARANTINE_PATH",
        "GIT_EDITOR",
        "GIT_SEQUENCE_EDITOR",
        "GIT_PAGER",
        "GIT_EXTERNAL_DIFF",
        "GIT_DIFF_OPTS",
        "GIT_NOTES_REF",
        "GIT_REFLOG_ACTION",
        "GIT_INDEX_VERSION",
        "GIT_SSH_COMMAND",
        "GIT_ASKPASS",
        "EMAIL",
    ];

    /// <summary>查询子进程：空的全局配置，作者变量清掉，避免用户的 blame.blankBoundary 等生效。</summary>
    internal static void ApplyQuery(ProcessStartInfo psi)
        => Apply(psi, SharedHome, SharedTemplate, AuthorName, AuthorEmail, When);

    internal static void Apply(
        ProcessStartInfo psi,
        string home,
        string template,
        string authorName,
        string authorEmail,
        string when)
    {
        RemoveLeaks(psi);
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(template);
        string xdg = Path.Combine(home, "xdg");
        Directory.CreateDirectory(xdg);
        string globalConfig = Path.Combine(home, "global.gitconfig");
        string systemConfig = Path.Combine(home, "system.gitconfig");
        if (!File.Exists(globalConfig))
        {
            File.WriteAllText(globalConfig, "");
        }

        if (!File.Exists(systemConfig))
        {
            File.WriteAllText(systemConfig, "");
        }

        psi.Environment["HOME"] = home;
        psi.Environment["USERPROFILE"] = home;
        psi.Environment["XDG_CONFIG_HOME"] = xdg;
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = globalConfig;
        psi.Environment["GIT_CONFIG_SYSTEM"] = systemConfig;
        psi.Environment["GIT_TEMPLATE_DIR"] = template;
        psi.Environment["GIT_AUTHOR_NAME"] = authorName;
        psi.Environment["GIT_AUTHOR_EMAIL"] = authorEmail;
        psi.Environment["GIT_AUTHOR_DATE"] = when;
        psi.Environment["GIT_COMMITTER_NAME"] = authorName;
        psi.Environment["GIT_COMMITTER_EMAIL"] = authorEmail;
        psi.Environment["GIT_COMMITTER_DATE"] = when;
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
    }

    private static void RemoveLeaks(ProcessStartInfo psi)
    {
        var keys = new List<string>();
        foreach (KeyValuePair<string, string?> pair in psi.Environment)
        {
            if (IsLeak(pair.Key))
            {
                keys.Add(pair.Key);
            }
        }

        foreach (string key in keys)
        {
            psi.Environment.Remove(key);
        }
    }

    private static bool IsLeak(string key)
    {
        foreach (string name in ExactLeaks)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return key.StartsWith("GIT_CONFIG_KEY_", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("GIT_CONFIG_VALUE_", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("GIT_TRACE", StringComparison.OrdinalIgnoreCase);
    }
}
