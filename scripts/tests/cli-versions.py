"""离线核对 Go、C++ 的本地提交与显式指定的产品实物。"""
import argparse
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
INDEX = runpy.run_path(str(ROOT / "scripts/version-index.py"))
GO = {p.name for p in (ROOT / "xutils-go/cmd").iterdir() if p.is_dir()}
CPP = {p.name for p in (ROOT / "xutils-cpp/apps").iterdir() if p.is_dir()}
TOOLS = GO | CPP


def git(repo, *args):
    result = subprocess.run(["git", "--no-optional-locks", "-C", str(repo), *args],
                            capture_output=True, timeout=20)
    if result.returncode:
        raise RuntimeError(result.stderr.decode("utf-8", "replace").strip())
    return result.stdout.decode("utf-8").strip()


def declarations(repo, commit, tool, source, version, issues):
    """Go 版本及重复声明由同一提交的索引核对，这里补查工具名、帮助和 C++ 宏。"""
    def unique(path, text, pattern, expected, key):
        values = re.findall(pattern, text, re.MULTILINE)
        if values != [expected]:
            issues.append(f"{path} 的 {key} 应唯一且为 {expected}，实际为 {values}")

    def read(path):
        return git(repo, "show", f"{commit}:{path.as_posix()}").removeprefix("\ufeff")

    text = read(source)
    if tool in GO:
        names = INDEX["go_string_values"](text, "ToolName")
        if names != [tool]:
            issues.append(f"{source} 的 ToolName 应唯一且为 {tool}，实际为 {names}")
        help_file = source.parent.parent / "cli/help.go"
        pairs = re.findall(r'"tool"\s*:\s*"([^"]+)"\s*,\s*"version"\s*:\s*"([^"]+)"', read(help_file))
        for name, number in pairs:
            if (name, number) != (tool, version):
                issues.append(f"{help_file} 的示例为 {name} {number}，预期 {tool} {version}")
        return help_file

    header = source.parent / "src/version.hpp"
    code = INDEX["without_comments"](read(header))
    macro = tool.upper() + "_VERSION"
    cmake = re.sub(r"#[^\n]*", "", text)
    unique(source, cmake, rf'^\s*set\(\s*{macro}_VALUE\s+"([^"]+)"\s*\)', version, macro + "_VALUE")
    targets = re.findall(rf"target_compile_definitions\(\s*{tool}_core\s+PUBLIC\s+([^)]*)\)", cmake)
    unique(source, "\n".join(targets), rf'\b{macro}="([^"]+)"', "${" + macro + "_VALUE}", macro)
    unique(header, code, r'\bkToolName\s*=\s*"([^"]+)"\s*;', tool, "kToolName")
    unique(header, code, r'\bkToolVersion\s*=\s*([^;\s]+)\s*;', macro, "kToolVersion")
    fallbacks = re.findall(rf'^[ \t]*#[ \t]*define[ \t]+{macro}\b([^\n]*)', code, re.MULTILINE)
    if fallbacks and [value.strip() for value in fallbacks] != [f'"{version}"']:
        issues.append(f"{header} 的备用版本应唯一且为 {version}，实际为 {fallbacks}")
    return header


def probe(command, tool, version, issues):
    checks = []
    for flag in ("-V", "--version"):
        check = {"flag": flag, "ok": False}
        checks.append(check)
        try:
            result = subprocess.run([*command, flag], stdin=subprocess.DEVNULL, capture_output=True, timeout=5)
        except (OSError, subprocess.TimeoutExpired) as error:
            issues.append(f"{flag} 执行失败，{error}")
            continue
        expected = f"{tool} {version}".encode("utf-8")
        check.update(exit=result.returncode, stdout=result.stdout[:160].decode("utf-8", "replace"),
                     stderrBytes=len(result.stderr))
        check["ok"] = (result.returncode == 0 and not result.stderr and
                       result.stdout in (expected + b"\n", expected + b"\r\n"))
        if not check["ok"]:
            issues.append(f"{flag} 应仅输出一行 {tool} {version}，实际退出 {result.returncode}，"
                          f"stdout={check['stdout']!r}，stderr 为 {len(result.stderr)} 字节")
    return checks


def audit(repo, tools, binaries):
    if Path(git(repo, "rev-parse", "--show-toplevel")).resolve() != repo:
        raise ValueError("--repo 需指向工作树根目录")
    snapshot = INDEX["audit"](repo, scope="source")
    commit = snapshot["commit"]
    # 按工具采用源码诊断。全仓库索引的工具总数、交付和标签关系均不在此次范围内。
    rows = {row["tool"]: row for row in snapshot["tools"]}
    report = {"commit": commit, "scope": "source+binary" if binaries else "source", "tools": [], "issues": []}
    for tool in sorted(tools):
        row = rows.get(tool)
        stack = "go" if tool in GO else "cpp"
        issues = []
        item = {"tool": tool, "stack": stack, "issues": issues}
        report["tools"].append(item)
        if row is None:
            issues.append(f"未找到 docs/tools/{tool}.md 对应的版本行")
        else:
            issues.extend(row["sourceIssues"])
            version = row["effectiveVersion"]
            item.update(version=version, sources=row["versionSources"], design=row["designVersion"])
            if row["stack"] != stack or not row["effectiveSource"]:
                issues.append(f"缺少 {stack} 的有效构建版本来源")
            elif not version or not re.fullmatch(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}", version):
                issues.append(f"构建声明应为三段数字版本，实际为 {version!r}")
            else:
                source = Path(row["effectiveSource"])
                try:
                    other = declarations(repo, commit, tool, source, version, issues)
                    item["files"] = [row["designPath"], source.as_posix(), other.as_posix()]
                except (OSError, UnicodeError, RuntimeError) as error:
                    issues.append(f"版本来源读取失败，{error}")
                if tool in binaries:
                    path = binaries[tool]
                    item["binary"] = str(path)
                    if not path.is_file() or (os.name == "nt" and path.suffix.lower() != ".exe"):
                        issues.append(f"请指定已有的本机可执行文件：{path}")
                    else:
                        item["checks"] = probe([str(path)], tool, version, issues)
        report["issues"].extend(f"{tool}：{msg}" for msg in issues)
    report["ok"] = not report["issues"]
    return report


def self_test():
    """临时 Git 夹具只保留测试需要的文件，不读取产品实物或安装目录。"""
    checks = []

    def check(name, passed):
        if not passed:
            raise ValueError(f"离线回归未通过：{name}")
        checks.append(name)

    with tempfile.TemporaryDirectory(prefix="xutils-versions-") as folder:
        repo = Path(folder).resolve()
        git(repo, "init", "-b", "test", "--template=")

        def write(path, text):
            file = repo / path
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_text(text, encoding="utf-8")

        def save():
            git(repo, "add", "--", "docs/tools", "xutils-go", "xutils-cpp")
            git(repo, "-c", "user.name=版本回归", "-c", "user.email=test@example.invalid",
                "-c", "core.hooksPath=.git/empty-hooks", "commit", "--no-gpg-sign", "-m", "本地夹具")

        go = "xutils-go/internal/core/report.go"
        help_file = "xutils-go/internal/cli/help.go"
        cmake = "xutils-cpp/apps/hashx/CMakeLists.txt"
        header = "xutils-cpp/apps/hashx/src/version.hpp"
        report = 'const (\n ToolName = "sizex"\n Version = "1.2.3"\n)\n'
        macro = 'set(HASHX_VERSION_VALUE "1.2.3")\n' \
                'target_compile_definitions(hashx_core PUBLIC HASHX_VERSION="${HASHX_VERSION_VALUE}")\n'
        definition = '#define HASHX_VERSION "1.2.3"\ninline constexpr auto kToolName = "hashx";\n' \
                     'inline constexpr auto kToolVersion = HASHX_VERSION;\n'
        names = {"sizex", "hashx"}
        for name in names:
            write(f"docs/tools/{name}.md", "> 状态：v1.2.3 · 版本目标：1.2.3\n\n## 历史\n版本：0.0.1\n")
        write(go, report)
        write(help_file, '{"tool":"sizex","version":"1.2.3"}')
        write(cmake, macro)
        write(header, definition)
        save()
        good = audit(repo, names, {})
        check("只凭当前提交核对版本，无需首页、主分支或标签", good["ok"] and len(good["tools"]) == 2)
        write(go, report.replace("1.2.3", "1.2.4"))
        committed = audit(repo, {"sizex"}, {})
        check("未提交的 Go 版本只影响工作树读取", committed["ok"] and committed["tools"][0]["version"] == "1.2.3"
              and INDEX["source_version"]("sizex", repo) == "1.2.4")

        for label, declaration in [
            ("独立常量", 'const (\n ToolName = "sizex"\n)\nconst Version = "1.2.3"'),
            ("显式字符串常量", 'const ToolName = "sizex"\nconst Version string = "1.2.3"'),
            ("分组显式字符串常量", 'const (\n ToolName string = "sizex"\n Version string = "1.2.3"\n)'),
        ]:
            write(go, '// const Version = "9.9.9"\n/*\n ToolName = "other"\n*/\n' + declaration + "\n")
            save()
            current = audit(repo, {"sizex"}, {})
            check(f"Go {label}忽略注释中的旧声明", current["ok"] and current["tools"][0]["version"] == "1.2.3")

        for label, declaration, marker in [
            ("计算表达式", report.replace('"1.2.3"', '"1.2.3" + "-preview"'), "无法确定构建版本"),
            ("无效重复版本", report + 'const Version string = computedVersion\n', "版本声明重复"),
            ("重复工具名", report + 'const ToolName string = "sizex"\n', "ToolName 应唯一"),
            ("错误工具名", report.replace("sizex", "other"), "ToolName 应唯一"),
        ]:
            write(go, declaration)
            save()
            current = audit(repo, {"sizex"}, {})
            check(f"Go 拒绝{label}", not current["ok"] and any(marker in msg for msg in current["issues"]))

        write(go, report + 'Version = "1.0.0"\n')
        write(help_file, '{"tool":"sizex","version":"1.0.0"}')
        write("docs/tools/hashx.md", "> 状态：v1.2.3 · 版本目标：1.0.0\n")
        write(header, definition.replace("1.2.3", "0.1.0").replace("= HASHX_VERSION;", '= "1.2.3";'))
        write(cmake, macro.replace("hashx_core", "other_core"))
        save()
        bad = audit(repo, names, {})
        check("源码冲突应拒绝", not bad["ok"])
        for marker in ("sizex：版本声明重复", "示例为", "设计", "备用版本", "kToolVersion", "HASHX_VERSION 应唯一"):
            check(marker, any(marker in issue for issue in bad["issues"]))

    for name, code, expected in [
        ("版本正确", "print('sizex 1.2.3')", [True, True]),
        ("长参数不符", "import sys; print('sizex 1.2.3' if sys.argv[1]=='-V' else 'sizex 1.2.4')", [True, False]),
        ("工具错误", "print('hashx 1.2.3')", [False, False]),
        ("额外行", "print('sizex 1.2.3\\n')", [False, False]),
        ("错误流非空", "import sys; print('sizex 1.2.3'); print('x', file=sys.stderr)", [False, False]),
        ("退出非零", "print('sizex 1.2.3'); raise SystemExit(1)", [False, False]),
    ]:
        issues = []
        results = probe([sys.executable, "-I", "-c", code], "sizex", "1.2.3", issues)
        check(name, [r["ok"] for r in results] == expected and len(issues) == expected.count(False))
    return {"scope": "self-test", "checks": checks, "ok": True}


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--repo", type=Path, help="本地工作树根目录，默认脚本所在仓库")
    parser.add_argument("--tool", action="append", default=[], choices=sorted(TOOLS), help="只检查此工具，可重复")
    parser.add_argument("--binary", action="append", default=[], metavar="工具=路径", help="实物映射，可重复")
    parser.add_argument("--self-test", action="store_true", help="使用独立夹具核对正负例")
    args = parser.parse_args()
    if args.self_test and (args.tool or args.binary or args.repo):
        parser.error("--self-test 不接受仓库、工具或实物")
    tools = set(args.tool)
    if len(tools) != len(args.tool):
        parser.error("--tool 不能重复指定同一个工具")
    binaries = {}
    for pair in args.binary:
        name, _, path = pair.partition("=")
        if not path or name not in TOOLS or name in binaries:
            parser.error("--binary 须为已知工具名=实物路径，同一工具只能指定一次")
        binaries[name] = Path(path).resolve()
    if tools and binaries and tools != set(binaries):
        parser.error("--tool 与 --binary 的工具范围必须一致")
    try:
        if args.self_test:
            result = self_test()
        else:
            result = audit((args.repo or ROOT).resolve(), tools or set(binaries) or TOOLS, binaries)
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as error:
        result = {"ok": False, "issues": [str(error)]}
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
