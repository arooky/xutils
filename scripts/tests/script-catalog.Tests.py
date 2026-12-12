"""只读核对 scripts 用途清单覆盖及关键调用关系，不判定弃用或远端通过。"""
from pathlib import Path
import re
import subprocess


ROOT = Path(__file__).resolve().parents[2]
BASELINE = "65874dfc5893b0f090286cf4ec021c953c9528dc"


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, text=True).splitlines()


def main():
    text = (ROOT / "scripts/README.md").read_text(encoding="utf-8")
    listed = re.findall(r"^\| `([^`]+)` \|", text, re.M)
    assert len(listed) == len(set(listed)), "清单中有重复路径"
    # 开发树中也检查尚未提交的新脚本；不枚举忽略的报告、缓存或临时夹具。
    paths = git("ls-files", "--cached", "--others", "--exclude-standard", "scripts")
    scripts = {p.removeprefix("scripts/") for p in paths if p != "scripts/README.md"}
    assert set(listed) == scripts, dict(missing=sorted(scripts - set(listed)), stale=sorted(set(listed) - scripts))
    original = set(git("ls-tree", "-r", "--name-only", BASELINE, "scripts"))
    assert len(original) == 75 and sum("/tests/" in p for p in original) == 53
    assert original <= {"scripts/" + p for p in scripts}, "本任务不能移除未经证明废弃的既有文件"
    for relative in listed:
        assert (ROOT / "scripts" / relative).is_file(), relative
    # 只守护有源码证据的链；人工/历史条目继续按表中明确边界阅读。
    calls = {
        "scripts/agent-workflow.ps1": ["agent-workflow-closeout.ps1"],
        "scripts/version-index.py": ["agent-workflow.ps1", "Inspect"],
        "scripts/installed-status.py": ["version-index.py"],
        "scripts/delivery-evidence.py": ["installed-status.py"],
        "scripts/f11-manifest.py": ["delivery-evidence.py"],
        ".github/workflows/packages.yml": ["scripts/publish-packages.py", "--publish"],
        "scripts/install.ps1": ["win-x64.tsv"],
        "scripts/install.sh": ["linux-x64.tsv"],
        "scripts/ci.py": ["scripts/smoke.ps1", "smoke-report.json", "release-package.Tests.py"],
        ".github/workflows/ci.yml": ["scripts/regression.py", "ci-contract", "scripts/ci.py"],
        "scripts/tests/encx-acceptance.py": ["encx-completion.ps1"],
        "scripts/tests/gitrecent-aot.py": ["gitrecent-boundary-helper.cs"],
        "scripts/tests/gitwhy-aot.py": ["gitwhy-boundary-helper.cs"],
        "scripts/regression-checks.json": ["scripts/tests/dotnet-build.Tests.py", "dotnet-checkout", "dotnet-build", "--sdk-only"],
        "xutils-dotnet/tests/Newerx.Tests/console_failure_acceptance.py": ["console-render-probe.py"],
    }
    for tool in ("Diffline", "Gitrecent", "Gitwhy", "Newerx", "Timex"):
        calls[f"xutils-dotnet/tests/{tool}.Tests/WindowsUtf8OutputTests.cs"] = [f"{tool.lower()}-utf8.Tests.ps1"]
    for source, tokens in calls.items():
        source_text = (ROOT / source).read_text(encoding="utf-8-sig")
        for token in tokens:
            assert token in source_text, (source, token)
    print(f"清单覆盖 {len(scripts)} 个脚本/夹具（保留基线75个）；关键调用链 {len(calls)} 组有源码证据。")


if __name__ == "__main__":
    main()
