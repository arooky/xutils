"""按登记表串行运行本地检查，保存可核对的子进程证据。"""
import argparse
import collections
import contextlib
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import signal
import subprocess
import sys
import time
from datetime import datetime, timezone

ROOT = Path(__file__).resolve().parents[1]
CATALOG = ROOT / "scripts/regression-checks.json"
ID = re.compile(r"[a-z][a-z0-9]*(?:-[a-z0-9]+)*\Z")
STATES = ("passed", "failed", "timeout", "missing", "inapplicable", "not-run")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"重复 JSON 字段 {key}")
        result[key] = value
    return result


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_object)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def save(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def strings(value):
    return isinstance(value, list) and all(isinstance(s, str) and s.strip() and "\0" not in s for s in value)


def check_relative(relative):
    require(isinstance(relative, str) and all(re.fullmatch(r"[a-zA-Z0-9_-]+(?:\.[a-zA-Z0-9_-]+)*", p)
            for p in relative.split("/")), f"无效证据相对路径 {relative}")


def safe_file(base, relative):
    check_relative(relative)
    path = base / relative
    require(path.resolve() == base.resolve() / relative, f"证据路径包含链接 {relative}")
    return path


def catalog(path=CATALOG):
    data = read_json(path)
    require(type(data["schema"]) is int and data["schema"] in (1, 2), "不支持的登记格式")
    checks = data["checks"]
    require(isinstance(checks, list) and checks, "检查表为空或损坏")
    ids = set()
    fields = {"id", "group", "purpose", "trigger", "platforms", "tools", "inputs",
              "prerequisite", "argv", "timeout_seconds", "result"}
    for item in checks:
        require(isinstance(item, dict) and set(item) == fields, "登记项字段错误")
        name = item["id"]
        require(isinstance(name, str) and ID.fullmatch(name) and name not in ids, f"无效或重复 ID {name}")
        ids.add(name)
        for key in ("group", "purpose", "trigger", "prerequisite"):
            require(isinstance(item[key], str) and item[key].strip(), f"{name} 缺少 {key}")
        platforms, tools, inputs, argv = (item[key] for key in ("platforms", "tools", "inputs", "argv"))
        require(strings(platforms) and platforms and set(platforms) <= {"windows", "linux"}, f"{name} 平台错误")
        require(strings(tools) and all(ID.fullmatch(tool) for tool in tools), f"{name} 工具错误")
        require(isinstance(inputs, dict) and all(ID.fullmatch(k) and k not in {"python", "evidence"}
                and v in ("executable", "file", "directory") for k, v in inputs.items()), f"{name} 输入错误")
        require(strings(argv) and argv and (argv[0] == "{python}" or argv[0] in tools), f"{name} argv 错误")
        slots = set()
        for arg in argv:
            match = re.fullmatch(r"\{([a-z0-9-]+)\}(/[^{}]+)?", arg)
            if match:
                key, suffix = match.groups()
                require(key in {"python", "evidence", *inputs}
                        and (not suffix or key == "evidence" or inputs.get(key) == "directory"), f"{name} 占位符错误")
                if suffix:
                    check_relative(suffix[1:])
                slots.add(key)
            else:
                require("{" not in arg and "}" not in arg, f"{name} 参数占位符错误")
        require(inputs.keys() <= slots, f"{name} 存在未使用的输入")
        require(type(item["timeout_seconds"]) is int and 1 <= item["timeout_seconds"] <= 86400, f"{name} 超时错误")
        result = item["result"]
        if result is not None:
            require(isinstance(result, dict) and set(result) in ({"path", "key", "equals"}, {"path", "key", "equals", "manifest"})
                    and isinstance(result["key"], str) and type(result["equals"]) in (bool, str), f"{name} 结果契约错误")
            require("manifest" not in result or result["manifest"] is True, f"{name} 原件清单声明错误")
            check_relative(result["path"])
    profiles = data.get("profiles", [])
    require(isinstance(profiles, list) and (data["schema"] != 2 or profiles), "检查集合为空或损坏")
    seen = set()
    for profile in profiles:
        require(isinstance(profile, dict) and set(profile) == {"id", "purpose", "trigger", "checks", "limitations"}, "集合字段错误")
        name = profile["id"]
        require(isinstance(name, str) and ID.fullmatch(name) and name not in seen, "集合 ID 重复或无效")
        seen.add(name)
        require(all(isinstance(profile[k], str) and profile[k].strip() for k in ("purpose", "trigger")), f"{name} 缺说明")
        required = profile["checks"]
        require(strings(required) and required and len(required) == len(set(required)) and set(required) <= ids, f"{name} 检查引用错误")
        require(strings(profile["limitations"]) and profile["limitations"], f"{name} 缺覆盖边界")
    return checks, profiles


def ci_checks(paths):
    """从 Git 差异选取无需产品实物的检查。未知基线和未知工程路径使用完整集合。"""
    checks, profiles = catalog()
    full = next(p["checks"] for p in profiles if p["id"] == "ci-contract")
    if paths is None:
        return full

    # 同一个测试文件也可能提供其他用例的夹具。共享打包器、工作流和调度器改动直接走完整集合。
    dependencies = {
        ".gitattributes": "dotnet-checkout package-index-win package-index-linux",
        "mise.toml": "dev", "scripts/dev.py": "dev",
        "global.json": "dotnet-checkout dotnet-preparation ci-contract",
        "scripts/dotnet-sdk.json": "dotnet-checkout dotnet-preparation ci-contract",
        "scripts/dotnet-toolchain.py": "dotnet-preparation dev",
        "scripts/go-quality.json": "go-parser ci-contract dev",
        "scripts/go-quality.py": "go-parser go-skip-audit-contract", "scripts/cpp-quality.py": "cpp-contract",
        "scripts/version-index.py": "version-source version-contract cli-versions cli-versions-self dev verify-download delivery version-diff cpp-contract execution-boundaries-contract",
        "scripts/installed-status.py": "version-contract",
        "scripts/version-diff.py": "version-diff",
        "scripts/execution-boundaries.py": "execution-boundaries-contract",
        "scripts/urlx-fuzz.py": "urlx-fuzz-contract",
        "scripts/sync-agent-skills.ps1": "skills-mirror",
        "scripts/prepare-delta-distribution.py": "distribution-delta",
        "scripts/xutils-local.py": "xutils-local",
        "scripts/tests/release-setup.Tests.py": "release-setup xutils-local",
        "scripts/tests/release-package.Tests.py": "release-package ci-contract",
        "scripts/tests/verify-download.Tests.py": "verify-download delivery candidate",
        "scripts/tests/portable-release.Tests.py": "portable-release verify-download package-index version-diff",
        "scripts/portable-release.py": "portable-release verify-download package-index ci-contract delivery candidate windows-channel linux-channel",
        "scripts/verify-download.py": "verify-download delivery candidate windows-channel linux-channel",
        "scripts/package-index.py": "package-index-win package-index-linux package-index version-diff",
        "scripts/win-x64.tsv": "package-index-win package-index",
        "scripts/linux-x64.tsv": "package-index-linux package-index",
        "distribution.toml": "version-source dev ci-contract portable-release delivery candidate windows-channel linux-channel xutils-local",
        "scripts/candidate.py": "candidate delivery",
        "scripts/delivery.py": "portable-release verify-download delivery candidate dev windows-channel linux-channel",
        "scripts/publish.py": "delivery candidate",
        "scripts/channels/windows.py": "windows-channel delivery",
        "scripts/channels/linux.py": "linux-channel delivery",
        "scripts/tests/scoop-lifecycle.ps1": "windows-channel delivery",
        "scripts/tests/apt-lifecycle.sh": "linux-channel delivery",
        "scripts/tests/daily-help.py": "daily-help-contract",
        "scripts/tests/daily-help.json": "daily-help-contract daily-examples-contract",
        "scripts/tests/daily-examples.py": "daily-examples-contract",
        "scripts/tests/go-skip-audit.py": "go-skip-audit-contract",
        "scripts/channels/privacy.py": "privacy portable-release delivery ci-contract build-paths",
        "scripts/openssl-runtime-paths.patch": "build-paths privacy",
        "README.md": "delivery", "CHANGELOG.md": "delivery",
    }
    selected = set()
    for path in paths:
        if path in dependencies:
            selected.update(dependencies[path].split())
        elif path.startswith(("docs/distribution/", "docs/schemas/")):
            selected.add("delivery")
        elif path.startswith("docs/") and path.endswith(".md"):
            selected.add("delivery")
            if path.startswith("docs/tools/"):
                selected.add("version-source")
        elif path.startswith((".agents/skills/", ".cursor/skills/", ".qoder/skills/")):
            selected.add("skills-mirror")
        elif path.endswith((".md", "/.gitignore", "/.gitkeep")) or path.startswith((".cursor/rules/", ".qoder/rules/")) or path in (
                ".gitignore", "ai-cli-inspira.pdf"):
            continue
        elif path.startswith(("xutils-dotnet/", "xutils-go/", "xutils-cpp/")):
            selected.add("version-source")
            if path.startswith(("xutils-go/", "xutils-cpp/")):
                selected.add("cli-versions")
            if path.endswith((".csproj", ".props", ".targets", ".slnx", "/nuget.config")):
                selected.update(("dotnet-checkout", "dotnet-preparation", "version-contract", "dev", "ci-contract"))
                if path == "xutils-dotnet/Directory.Build.targets":
                    selected.add("build-paths")
            elif path.endswith(("/go.mod", "/go.sum", "/go.work", "/go.work.sum")):
                selected.update(("go-parser", "dev", "ci-contract"))
            elif path.endswith(("/CMakeLists.txt", ".cmake", "/CMakePresets.json", "/vcpkg.json", "/vcpkg-configuration.json")):
                selected.update(("cpp-contract", "dev", "ci-contract"))
        elif path in ("scripts/smoke.ps1", "samples/generate.ps1") or path.startswith("scripts/smoke/"):
            selected.add("ci-contract")
        elif path.startswith("scripts/tests/"):
            direct = [c["id"] for c in checks if not c["inputs"] and path in c["argv"]]
            selected.update(direct or full)
        else:
            selected.update(full)
    return [key for key in full if key in selected] + sorted(selected.difference(full))


def selection(checks, profiles, requested, names, system):
    items = {item["id"]: item for item in checks}
    groups = {item["id"]: item for item in profiles}
    require(strings(names) and len(names) == len(set(names)) and set(names) <= groups.keys(), "集合 ID 重复或未知")
    require(requested is not None or names, "必须选择检查 ID 或集合")
    if requested is not None:
        require(strings(requested) and requested and len(requested) == len(set(requested))
                and set(requested) <= items.keys(), "检查 ID 为空、重复或未知")
    required, excluded, limits = [], [], []
    for name in names:
        applicable = [key for key in groups[name]["checks"] if system in items[key]["platforms"]]
        require(applicable, f"集合 {name} 在 {system} 没有适用检查")
        for key in groups[name]["checks"]:
            if key in applicable:
                if key not in required:
                    required.append(key)
            elif not any(row["id"] == key for row in excluded):
                excluded.append(dict(id=key, reason=f"仅适用 {'/'.join(items[key]['platforms'])}，当前 {system}"))
        limits.extend(text for text in groups[name]["limitations"] if text not in limits)
    chosen = requested if requested is not None else required.copy()
    return chosen, dict(profiles=names, required=required, inapplicable=excluded,
                        omitted=[name for name in required if name not in chosen], limitations=limits)


def coverage_result(coverage, rows):
    statuses = {row["id"]: row["status"] for row in rows}
    return dict(coverage, status=("unscoped" if not coverage["profiles"] else
                "complete" if not coverage["omitted"] and all(statuses[key] == "passed" for key in coverage["required"])
                else "incomplete"))


def child_result(item, folder, source_sha):
    result = item["result"]
    if result is None:
        return {}
    path = safe_file(folder, result["path"])
    report = read_json(path)
    value = report[result["key"]]
    require(type(value) is type(result["equals"]) and value == result["equals"], "子报告未通过")
    files = {result["path"]: digest(path)}
    if result.get("manifest"):
        require(report["sha"] == source_sha, "子报告源码提交与本次回归不符")
        require(isinstance(report["files"], dict) and report["files"], "子报告原件清单为空")
        for relative, expected in report["files"].items():
            nested = safe_file(path.parent, relative)
            require(digest(nested) == expected, f"子报告原件哈希不符：{relative}")
            files[nested.relative_to(folder).as_posix()] = expected
    return files


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, timeout=30).decode("utf-8", "replace").rstrip("\r\n")


def arguments(item, folder, inputs):
    values = {"python": sys.executable, "evidence": str(folder), **inputs}
    return [re.sub(r"\{([a-z0-9-]+)\}", lambda m: values.get(m[1], m[0]), arg) for arg in item["argv"]]


@contextlib.contextmanager
def windows_job():
    # 只对握手进程授予执行许可；其后启动的检查和普通后代继承同一 Job。
    import ctypes
    from ctypes import wintypes as win
    api = ctypes.WinDLL("kernel32", use_last_error=True)
    api.CreateJobObjectW.argtypes = [win.LPVOID, win.LPCWSTR]
    api.CreateJobObjectW.restype = win.HANDLE
    api.AssignProcessToJobObject.argtypes = [win.HANDLE, win.HANDLE]
    api.TerminateJobObject.argtypes = [win.HANDLE, win.UINT]
    api.CloseHandle.argtypes = [win.HANDLE]
    handle = api.CreateJobObjectW(None, None)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())

    def attach(child):
        if not api.AssignProcessToJobObject(handle, int(child._handle)):
            raise ctypes.WinError(ctypes.get_last_error())
        child.stdin.write(b"1")
        child.stdin.close()

    try:
        yield attach
    finally:
        try:
            if not api.TerminateJobObject(handle, 124):
                raise ctypes.WinError(ctypes.get_last_error())
        finally:
            api.CloseHandle(handle)


def execute(argv, seconds, stdout, stderr, env, cwd=None, guard=None, windows_no_window=False):
    # stdout/stderr 直接写文件，后代持有管道也不会阻塞父进程读回。
    windows = os.name == "nt"
    # 仅显式消费方选择无窗口启动；原有调用默认语义保持。
    no_window_flags = subprocess.CREATE_NO_WINDOW if windows and windows_no_window else 0
    handshake = ("import subprocess,sys\n"
                 "if sys.stdin.buffer.read(1) != b'1': sys.exit(1)\n"
                 f"sys.exit(subprocess.call(sys.argv[1:], stdin=subprocess.DEVNULL, creationflags={no_window_flags}))")
    command = [sys.executable, "-I", "-c", handshake, *argv] if windows else argv
    with (windows_job() if windows else contextlib.nullcontext()) as attach:
        child = subprocess.Popen(command, stdin=subprocess.PIPE if windows else subprocess.DEVNULL,
                                 stdout=stdout, stderr=stderr, cwd=cwd or ROOT, env=env, start_new_session=not windows, creationflags=no_window_flags)
        try:
            if windows:
                attach(child)
            deadline = time.monotonic() + seconds
            while True:
                if guard:
                    guard()
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise subprocess.TimeoutExpired(command, seconds)
                try:
                    code = child.wait(timeout=min(0.25, remaining))
                    break
                except subprocess.TimeoutExpired:
                    if time.monotonic() >= deadline:
                        raise
            if guard:
                guard()
            return ("passed" if code == 0 else "failed"), code
        except subprocess.TimeoutExpired:
            return "timeout", None
        finally:
            if windows:
                if child.stdin and not child.stdin.closed:
                    child.stdin.close()
                # Job 的最终清理包括主进程已提前退出的后代。
                if child.poll() is None:
                    child.kill()
            else:
                with contextlib.suppress(ProcessLookupError):
                    os.killpg(child.pid, signal.SIGKILL)
            child.wait(timeout=10)


def missing(item, inputs):
    problems = [tool for tool in item["tools"] if not shutil.which(tool)]
    for key, kind in item["inputs"].items():
        path = Path(inputs[key]) if key in inputs else None
        if path is None or not (path.is_dir() if kind == "directory" else path.is_file()):
            problems.append(f"--input {key}=路径（{kind}）")
        elif kind == "executable" and not os.access(path, os.X_OK):
            problems.append(f"{key} 缺执行权限")
    return problems


def check_one(item, row, folder, inputs, source_sha):
    folder.mkdir()
    row["argv"] = arguments(item, folder, inputs)
    if sys.platform not in ("win32", "linux") or platform.system().lower() not in item["platforms"]:
        row.update(status="inapplicable", reason="当前平台不适用")
        return
    problems = missing(item, inputs)
    if problems:
        row.update(status="missing", reason="缺前提：" + "、".join(problems))
        return
    out, err = folder / "stdout.bin", folder / "stderr.bin"
    env = dict(os.environ, PYTHONOPTIMIZE="", PYTHONDONTWRITEBYTECODE="1", PYTHONUTF8="1")
    try:
        with out.open("xb") as stdout, err.open("xb") as stderr:
            row["status"], row["exit_code"] = execute(row["argv"], item["timeout_seconds"], stdout, stderr, env)
        if row["status"] == "passed":
            row["files"].update(child_result(item, folder, source_sha))
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        row.update(status="failed", reason=str(exc))
    finally:
        for path in (out, err):
            if path.exists():
                row["files"][path.name] = digest(path)


def totals(rows):
    counts = collections.Counter(row["status"] for row in rows)
    return {state: counts[state] for state in STATES}


def verify(directory):
    path = directory / "report.json"
    require(digest(path) == (directory / "report.sha256").read_text(encoding="ascii").strip(), "汇总哈希不符")
    report = read_json(path)
    rows = report["checks"]
    chosen = report["selected"]
    require(type(report["schema"]) is int and report["schema"] in (1, 2, 3) and strings(chosen)
            and chosen and len(set(chosen)) == len(chosen) and isinstance(rows, list),
            "汇总格式或选中集合错误")
    require(re.fullmatch(r"(?:[a-f0-9]{40}|[a-f0-9]{64})", report["sha"])
            and re.fullmatch(r"[a-f0-9]{64}", report["catalog_sha256"])
            and isinstance(report["git_status"], str) and report["dirty"] is bool(report["git_status"])
            and all(isinstance(report[k], str) and report[k] for k in ("platform", "cwd", "python", "started", "finished")),
            "汇总缺少来源或执行环境")
    names = [row["id"] for row in rows]
    require(len(set(names)) == len(names) and set(chosen) <= set(names), "汇总检查集合不完整")
    # 旧版产品报告仅能复核当时选中的检查。只有带登记快照的报告能说明检查集合是否完整。
    items = None
    if report["schema"] == 3:
        snapshot = safe_file(directory, "catalog.json")
        require(digest(snapshot) == report["catalog_sha256"], "登记快照哈希不符")
        checks, profiles = catalog(snapshot)
        items = {item["id"]: item for item in checks}
        require(set(names) == items.keys(), "报告遗漏登记项")
        selected, coverage = selection(checks, profiles, report["requested_checks"], report["profiles"], report["system"])
        require(chosen == selected and report["coverage"] == coverage_result(coverage, rows), "集合完整性报告与策略不符")
    for row in rows:
        name, state = row["id"], row["status"]
        require(ID.fullmatch(name) and state in STATES and (state == "not-run") == (name not in chosen), "检查状态不符")
        require(isinstance(row["files"], dict) and (row["argv"] is None if state == "not-run"
                else strings(row["argv"]) and row["argv"]), f"{name} 命令或原件清单错误")
        if state in ("not-run", "inapplicable", "missing"):
            require(row["exit_code"] is None and not row["files"], f"{name} 未执行却含运行结果")
        if state == "passed":
            expected = {"stdout.bin", "stderr.bin"}
            if report["schema"] >= 2 and row["result_path"] is not None:
                check_relative(row["result_path"])
                expected.add(row["result_path"])
            require(type(row["exit_code"]) is int and row["exit_code"] == 0 and expected <= row["files"].keys(),
                    "通过项缺少退出码、双流或子报告")
        if items is not None:
            expected_path = items[name]["result"]["path"] if items[name]["result"] else None
            require(row["result_path"] == expected_path, "子报告路径与登记快照不符")
        if items is not None and state == "passed":
            require(report["system"] in items[name]["platforms"], "不适用检查不能通过")
            expected_files = child_result(items[name], directory / name, report["sha"])
            require(all(row["files"].get(path) == sha for path, sha in expected_files.items()), "子报告原件未完整登记")
        for relative, expected in row["files"].items():
            require(digest(safe_file(directory, name + "/" + relative)) == expected, f"{name}/{relative} 哈希不符")
    require(totals(rows) == report["counts"], "汇总计数不符")
    passed = all(row["status"] == "passed" for row in rows if row["id"] in chosen)
    return passed and (report["schema"] != 3 or report["coverage"]["status"] != "incomplete")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="action", required=True)
    sub.add_parser("list", help="列出登记详情").add_argument("--profiles", action="store_true", help="列出检查集合及覆盖边界")
    for action in ("plan", "run"):
        cmd = sub.add_parser(action, help="预览命令" if action == "plan" else "执行选中的检查")
        cmd.add_argument("--check", nargs="+", metavar="ID")
        cmd.add_argument("--profile", nargs="+", default=[], metavar="ID", help="声明需要验收的检查集合；可与 --check 合用诊断子集")
        cmd.add_argument("--input", action="append", default=[], metavar="名称=路径")
        cmd.add_argument("--evidence", type=Path, required=action == "run")
    sub.add_parser("verify", help="复查已生成的汇总及哈希").add_argument("--evidence", type=Path, required=True)
    args = parser.parse_args()
    if args.action == "verify":
        directory = args.evidence.resolve()
        passed = verify(directory)
        report = read_json(directory / "report.json")
        print(json.dumps({"report": str(directory / "report.json"), "passed": passed,
                          "coverage": report["coverage"] if report["schema"] == 3 else {"status": "legacy-selection-only"}}, ensure_ascii=False))
        return 0 if passed else 1
    checks, profiles = catalog()
    if args.action == "list":
        print(json.dumps(profiles if args.profiles else checks, ensure_ascii=False, indent=2))
        return 0
    chosen, coverage = selection(checks, profiles, args.check, args.profile, platform.system().lower())
    items = {item["id"]: item for item in checks}
    require(len(set(chosen)) == len(chosen) and set(chosen) <= items.keys(), "检查 ID 重复或未知：" + " ".join(chosen))
    inputs = {}
    allowed = {key for name in chosen for key in items[name]["inputs"]}
    for arg in args.input:
        name, eq, value = arg.partition("=")
        require(eq and value and name in allowed and name not in inputs, f"未知、重复或空的输入 {name}")
        inputs[name] = str(Path(value).resolve())
    evidence = args.evidence.resolve() if args.evidence else Path("<新证据目录>")
    if args.action == "plan":
        plan = [{"id": name, "argv": arguments(items[name], evidence / name, inputs),
                           "prerequisite": items[name]["prerequisite"], "inputs": items[name]["inputs"],
                           "result": str(evidence / name)} for name in chosen]
        print(json.dumps(dict(checks=plan, coverage=coverage) if args.profile else plan, ensure_ascii=False, indent=2))
        return 0
    sha, status = git("rev-parse", "--verify", "HEAD"), git("status", "--porcelain=v1", "--untracked-files=all")
    evidence.mkdir(parents=True, exist_ok=False)
    shutil.copyfile(CATALOG, evidence / "catalog.json")
    rows = {name: dict(id=name, status="not-run", argv=None, exit_code=None, files={},
                       result_path=item["result"]["path"] if item["result"] else None) for name, item in items.items()}
    report = dict(schema=3, sha=sha, dirty=bool(status), git_status=status, cwd=str(ROOT),
                  platform=platform.platform(), python=sys.version, catalog_sha256=digest(CATALOG),
                  system=platform.system().lower(), profiles=args.profile, requested_checks=args.check,
                  started=datetime.now(timezone.utc).isoformat(), selected=chosen, checks=list(rows.values()))
    for name in chosen:
        print(f"运行 {name}", file=sys.stderr, flush=True)
        check_one(items[name], rows[name], evidence / name, inputs, sha)
    report.update(counts=totals(rows.values()), finished=datetime.now(timezone.utc).isoformat())
    report["coverage"] = coverage_result(coverage, rows.values())
    path = evidence / "report.json"
    save(path, report)
    (evidence / "report.sha256").write_text(digest(path) + "\n", encoding="ascii")
    passed = verify(evidence)
    print(json.dumps({"report": str(path), "counts": report["counts"], "coverage": report["coverage"]}, ensure_ascii=False))
    return 0 if passed else 1


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    try:
        sys.exit(main())
    except (OSError, KeyError, TypeError, ValueError, subprocess.SubprocessError) as error:
        print(f"回归入口失败：{error}", file=sys.stderr)
        sys.exit(1)
