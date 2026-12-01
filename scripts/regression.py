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
import tempfile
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


def catalog():
    data = read_json(CATALOG)
    require(type(data["schema"]) is int and data["schema"] == 1, "不支持的登记格式")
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
                require(key in {"python", "evidence", *inputs} and (not suffix or key == "evidence"), f"{name} 占位符错误")
                if suffix:
                    check_relative(suffix[1:])
                slots.add(key)
            else:
                require("{" not in arg and "}" not in arg, f"{name} 参数占位符错误")
        require(inputs.keys() <= slots, f"{name} 存在未使用的输入")
        require(type(item["timeout_seconds"]) is int and 1 <= item["timeout_seconds"] <= 86400, f"{name} 超时错误")
        result = item["result"]
        if result is not None:
            require(isinstance(result, dict) and set(result) == {"path", "key", "equals"}
                    and isinstance(result["key"], str) and type(result["equals"]) in (bool, str), f"{name} 结果契约错误")
            check_relative(result["path"])
    return checks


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


def execute(argv, seconds, stdout, stderr, env):
    # stdout/stderr 直接写文件，后代持有管道也不会阻塞父进程读回。
    windows = os.name == "nt"
    handshake = ("import subprocess,sys\n"
                 "if sys.stdin.buffer.read(1) != b'1': sys.exit(1)\n"
                 "sys.exit(subprocess.call(sys.argv[1:], stdin=subprocess.DEVNULL))")
    command = [sys.executable, "-I", "-c", handshake, *argv] if windows else argv
    with (windows_job() if windows else contextlib.nullcontext()) as attach:
        child = subprocess.Popen(command, stdin=subprocess.PIPE if windows else subprocess.DEVNULL,
                                 stdout=stdout, stderr=stderr, cwd=ROOT, env=env, start_new_session=not windows)
        try:
            if windows:
                attach(child)
            code = child.wait(timeout=seconds)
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


def check_one(item, row, folder, inputs):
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
        with contextlib.ExitStack() as stack:
            # 两个协议演练按原契约保留含临时身份的仓库；放入本次独占临时目录。
            if item["id"] in ("workflow", "workflow-closeout"):
                scratch = stack.enter_context(tempfile.TemporaryDirectory(prefix="xreg-"))
                env.update(TEMP=scratch, TMP=scratch, TMPDIR=scratch)
            with out.open("xb") as stdout, err.open("xb") as stderr:
                row["status"], row["exit_code"] = execute(row["argv"], item["timeout_seconds"], stdout, stderr, env)
        result = item["result"]
        if result and row["status"] == "passed":
            path = safe_file(folder, result["path"])
            value = read_json(path)[result["key"]]
            require(type(value) is type(result["equals"]) and value == result["equals"], "子报告未通过")
            row["files"][result["path"]] = digest(path)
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
    require(type(report["schema"]) is int and report["schema"] in (1, 2) and strings(chosen)
            and chosen and len(set(chosen)) == len(chosen) and isinstance(rows, list),
            "汇总格式或选中集合错误")
    require(re.fullmatch(r"(?:[a-f0-9]{40}|[a-f0-9]{64})", report["sha"])
            and re.fullmatch(r"[a-f0-9]{64}", report["catalog_sha256"])
            and isinstance(report["git_status"], str) and report["dirty"] is bool(report["git_status"])
            and all(isinstance(report[k], str) and report[k] for k in ("platform", "cwd", "python", "started", "finished")),
            "汇总缺少来源或执行环境")
    names = [row["id"] for row in rows]
    require(len(set(names)) == len(names) and set(chosen) <= set(names), "汇总检查集合不完整")
    for row in rows:
        name, state = row["id"], row["status"]
        require(ID.fullmatch(name) and state in STATES and (state == "not-run") == (name not in chosen), "检查状态不符")
        require(isinstance(row["files"], dict) and (row["argv"] is None if state == "not-run"
                else strings(row["argv"]) and row["argv"]), f"{name} 命令或原件清单错误")
        if state in ("not-run", "inapplicable", "missing"):
            require(row["exit_code"] is None and not row["files"], f"{name} 未执行却含运行结果")
        if state == "passed":
            expected = {"stdout.bin", "stderr.bin"}
            if report["schema"] == 2 and row["result_path"] is not None:
                check_relative(row["result_path"])
                expected.add(row["result_path"])
            require(type(row["exit_code"]) is int and row["exit_code"] == 0 and expected <= row["files"].keys(),
                    "通过项缺少退出码、双流或子报告")
        for relative, expected in row["files"].items():
            require(digest(safe_file(directory, name + "/" + relative)) == expected, f"{name}/{relative} 哈希不符")
    require(totals(rows) == report["counts"], "汇总计数不符")
    return all(row["status"] == "passed" for row in rows if row["id"] in chosen)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="action", required=True)
    sub.add_parser("list", help="列出登记详情")
    for action in ("plan", "run"):
        cmd = sub.add_parser(action, help="预览命令" if action == "plan" else "执行选中的检查")
        cmd.add_argument("--check", nargs="+", required=True, metavar="ID")
        cmd.add_argument("--input", action="append", default=[], metavar="名称=路径")
        cmd.add_argument("--evidence", type=Path, required=action == "run")
    sub.add_parser("verify", help="复查已生成的汇总及哈希").add_argument("--evidence", type=Path, required=True)
    args = parser.parse_args()
    if args.action == "verify":
        directory = args.evidence.resolve()
        passed = verify(directory)
        print(json.dumps({"report": str(directory / "report.json"), "passed": passed}, ensure_ascii=False))
        return 0 if passed else 1
    checks = catalog()
    if args.action == "list":
        print(json.dumps(checks, ensure_ascii=False, indent=2))
        return 0
    chosen = args.check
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
        print(json.dumps([{"id": name, "argv": arguments(items[name], evidence / name, inputs),
                           "prerequisite": items[name]["prerequisite"], "inputs": items[name]["inputs"],
                           "result": str(evidence / name)} for name in chosen], ensure_ascii=False, indent=2))
        return 0
    sha, status = git("rev-parse", "--verify", "HEAD"), git("status", "--porcelain=v1", "--untracked-files=all")
    evidence.mkdir(parents=True, exist_ok=False)
    rows = {name: dict(id=name, status="not-run", argv=None, exit_code=None, files={},
                       result_path=item["result"]["path"] if item["result"] else None) for name, item in items.items()}
    report = dict(schema=2, sha=sha, dirty=bool(status), git_status=status, cwd=str(ROOT),
                  platform=platform.platform(), python=sys.version, catalog_sha256=digest(CATALOG),
                  started=datetime.now(timezone.utc).isoformat(), selected=chosen, checks=list(rows.values()))
    for name in chosen:
        print(f"运行 {name}", file=sys.stderr, flush=True)
        check_one(items[name], rows[name], evidence / name, inputs)
    report.update(counts=totals(rows.values()), finished=datetime.now(timezone.utc).isoformat())
    path = evidence / "report.json"
    save(path, report)
    (evidence / "report.sha256").write_text(digest(path) + "\n", encoding="ascii")
    passed = verify(evidence)
    print(json.dumps({"report": str(path), "counts": report["counts"]}, ensure_ascii=False))
    return 0 if passed else 1


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    try:
        sys.exit(main())
    except (OSError, KeyError, TypeError, ValueError, subprocess.SubprocessError) as error:
        print(f"回归入口失败：{error}", file=sys.stderr)
        sys.exit(1)
