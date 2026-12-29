#!/usr/bin/env python3
"""真实停止、超时及 --then 子进程双流。信号仅发给自建进程组，准备阶段由观察器或子命令确认。"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import time
import uuid

WIN = os.name == "nt"


def child(mode):
    # Windows 控制台事件会发给整个组。在途命令自行忽略它，验证父进程不强杀。
    if WIN and mode == "running":
        signal.signal(signal.SIGBREAK, signal.SIG_IGN)
    with Path("runs").open("ab") as log:
        log.write(b"x")
    print("child-out", flush=True)
    if mode != "initial-closed":
        print("child-err", file=sys.stderr, flush=True)
    if mode == "running":
        until = time.monotonic() + 7
        while not Path("continue").exists():
            if time.monotonic() > until:
                return 90
            time.sleep(.01)
        Path("finished").touch()
        return 7
    return 0


def wait_for(proc, ready, reason):
    until = time.monotonic() + 5
    while not ready():
        if proc.poll() is not None or time.monotonic() > until:
            raise RuntimeError(reason)
        time.sleep(.01)


def stop(proc):
    if WIN:
        if not ctypes.windll.kernel32.GenerateConsoleCtrlEvent(1, proc.pid):
            raise RuntimeError("未能向测试进程组发送 Ctrl+Break")
    else:
        proc.send_signal(signal.SIGINT)


def publish_stream(root, watch, proc, error):
    # 每次都等接收确认，保证轮询不会吞并两次有意区分的修改。
    def wait_count(count):
        token = f"debounce-pending code=0 count={count} ".encode()
        wait_for(proc, lambda: token in error.read_bytes(), f"未收到第 {count} 条有效事件")

    def publish(path, data):
        staging = root / "staging"
        staging.write_bytes(data)
        staging.replace(watch / path)

    publish("ignore.txt", b"excluded")
    publish("noise.log", b"wrong extension")
    publish("probe.txt", b"first")
    wait_count(1)
    (watch / "probe.txt").unlink()
    wait_count(2)
    publish("probe.txt", b"first")  # 先删后建，同内容也必须保留。
    wait_count(3)
    publish("probe.txt", b"first")  # 同哈希不能改变 count。
    publish("other.txt", b"other")
    wait_count(4)
    for i in range(12):
        publish("probe.txt", f"修改 {i}\r\n".encode())
        wait_count(5 + i)


def check_inotify_paths(exe, folder):
    # Linux 原始文件名可含任意非 NUL、非斜杠字节。用真实可执行文件监视独立目录。
    bad = b"a\xffb.txt"
    valid = "中文\n\uFFFDb.txt".encode()
    with tempfile.TemporaryDirectory(prefix="watchfile-root-") as temp:
        (Path(temp) / os.fsdecode(bad)).mkdir()
        proc = subprocess.run([exe, bad, "--json", "--once", "--timeout", "200ms", "--initial", "--then",
                               "--", sys.executable, "-B", str(Path(__file__).resolve()), "--child", "root"],
                              cwd=temp, capture_output=True, timeout=8)
        assert proc.returncode == 3 and not proc.stderr and not (Path(temp) / "runs").exists(), proc
        body = json.loads(proc.stdout.decode())
        assert body["ok"] is False and body["result"] is None and body["error"]["code"] == "invalid_input", body
    for case, old, new, accepted in [
        ("bad-create", None, bad, False),
        ("bad-before", bad, b"after.txt", False),
        ("bad-after", b"before.txt", bad, False),
        ("good-create", None, valid, True),
        ("good-rename", valid, "新\n名.txt".encode(), True),
    ]:
        for then in (True, False):
            name = case + ("-then" if then else "-only")
            with tempfile.TemporaryDirectory(prefix="watchfile-name-") as temp:
                root = Path(temp)
                watch = root / "watch"
                watch.mkdir()
                if old:
                    (watch / os.fsdecode(old)).touch()
                command = [exe, "watch", "-vv", "--json", "--once", "--timeout", "6s", "--debounce", "0"]
                if then:
                    command += ["--then", "--", sys.executable, "-B", str(Path(__file__).resolve()), "--child", name]
                error = folder / (name + ".stderr")
                with error.open("wb") as err:
                    proc = subprocess.Popen(command, cwd=root, stdout=subprocess.PIPE, stderr=err)
                    try:
                        wait_for(proc, lambda: b"watchfile: root=" in error.read_bytes(), "未建立监视")
                        target = watch / os.fsdecode(new)
                        if old:
                            (watch / os.fsdecode(old)).rename(target)
                        else:
                            target.touch()
                        data, _ = proc.communicate(timeout=8)
                    finally:
                        if proc.poll() is None:
                            proc.kill()
                            proc.wait()
                (folder / (name + ".stdout")).write_bytes(data)
                diagnostics = error.read_bytes()
                runs = root / "runs"
                launches = runs.read_bytes() if runs.exists() else b""
                expected = then and accepted
                assert launches == (b"x" if expected else b""), (name, launches)
                assert diagnostics.count(b"child-out") == diagnostics.count(b"child-err") == int(expected), name
                assert proc.returncode == (0 if accepted else 3), (name, proc.returncode, diagnostics)
                assert data.endswith(b"\n") and data.count(b"\n") == 1, (name, data)
                body = json.loads(data.decode("utf-8"))
                assert body["tool"] == "watchfile" and body["ok"] is accepted, body
                if accepted:
                    result = body["result"]
                    assert body["error"] is None and result["backend"] == "inotify", body
                    assert result["kind"] == ("renamed" if old else "created"), body
                    assert result["path"] == new.decode() and result["old_path"] == (old and old.decode()), body
                    assert result["then_exit_code"] == (0 if then else None), body
                else:
                    assert body["result"] is None and body["error"]["code"] == "invalid_input", body
                    assert "UTF-8" in body["error"]["message"] and "\uFFFD" not in body["error"]["message"], body
                print(name, "ok", flush=True)


def run_case(name, exe, args, folder):
    folder.mkdir()
    pending = name.startswith("pending")
    running = name == "running"
    broken = name == "pending-broken"
    with tempfile.TemporaryDirectory(prefix="watchfile-then-") as temp:
        root = Path(temp)
        watch = root / "watch"
        watch.mkdir()
        if name == "pending-limited":
            # 128 份单文件上限的正文已达 32 MiB，路径及节点也计费。
            for i in range(128):
                (watch / f"{i:03}.txt").write_bytes(b"A" * (256 * 1024))
            (watch / "probe.txt").write_bytes(b"seed")
        runs = root / "runs"
        output, error = folder / "stdout.bin", folder / "stderr.bin"
        argv = [str(exe), "watch", *args, "--then", "--", sys.executable, "-B",
                str(Path(__file__).resolve()), "--child", name]
        if name == "initial-closed":
            argv = ["sh", "-c", 'exec 2>&-; exec "$@"', "sh", *argv]
        record = dict(name=name, argv=argv, cwd=temp, sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
                      started=time.time(), stopped_by_test=False, passed=False)
        with output.open("wb") as out, error.open("wb") as err:
            proc = subprocess.Popen(argv, cwd=temp, stdout=subprocess.PIPE if broken else out, stderr=err,
                                    stdin=subprocess.DEVNULL, creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if WIN else 0)
            if broken:
                proc.stdout.close()
            try:
                if pending or running:
                    # driver 与产品共用监视代码，直到实际提交监听后才写文件。
                    wait_for(proc, lambda: b"watch-submitted " in error.read_bytes(), "监视未提交")
                    if name == "pending-stream":
                        wait_for(proc, lambda: b"seed-end " in error.read_bytes(), "尚未完成启动预读")
                        publish_stream(root, watch, proc, error)
                    elif name == "pending-limited":
                        wait_for(proc, lambda: b"seed-end code=0 count=127 " in error.read_bytes(), "缓存项数错误")
                        (root / "staging").write_bytes(b"changed")
                        (root / "staging").replace(watch / "probe.txt")
                    else:
                        (watch / "probe.txt").write_bytes(b"payload")
                    if pending:
                        wait_for(proc, lambda: b"debounce-pending " in error.read_bytes(), "没有待冲刷事件")
                    else:
                        wait_for(proc, lambda: runs.exists() and runs.read_bytes() == b"x", "命令未启动")
                    stop(proc)
                    if running:
                        (root / "continue").touch()
                if name == "timeout-pending":
                    # 轮询快照在 --initial 之前完成。只用于轮询，不据此推断原生后端已提交监听。
                    wait_for(proc, lambda: runs.exists(), "初始命令未启动")
                    (watch / "probe.txt").write_bytes(b"payload")
                proc.wait(timeout=8)
            except (RuntimeError, subprocess.TimeoutExpired) as exc:
                record["reason"] = str(exc)
            finally:
                if proc.poll() is None:
                    record["stopped_by_test"] = True
                    proc.kill()
                    proc.wait()
                record.update(exit_code=proc.returncode, finished=time.time(),
                              launches=len(runs.read_bytes()) if runs.exists() else 0)
        data, diagnostics = output.read_bytes(), error.read_bytes()
        expected = ((1 if WIN else -signal.SIGPIPE) if broken else 1 if running else
                    124 if name.startswith("initial") else 0)
        count = 0 if pending else 2 if name == "timeout-pending" else 1
        checks = dict(exit=proc.returncode == expected, launches=record["launches"] == count,
                      not_killed=not record["stopped_by_test"] and "reason" not in record)
        if name == "initial-text":
            checks["text"] = b"child-out" in data and b"child-err" in diagnostics
        elif not broken:
            try:
                lines = [json.loads(line) for line in data.splitlines()]
                checks["one_json"] = len(lines) == 1 and lines[0]["tool"] == "watchfile"
                result, failure = lines[0]["result"], lines[0]["error"]
                if name.startswith("initial"):
                    checks["timeout"] = result is None and failure["code"] == "timeout"
                else:
                    checks["event"] = result["path"] == "probe.txt" and result["count"] > 0
                    checks["status"] = result["then_exit_code"] == (None if pending else 7 if running else 0)
                    checks["failure"] = failure["code"] == "then_failed" if running else failure is None
                if running:
                    checks["finished"] = (root / "finished").is_file()
                if name == "pending-stream":
                    checks["stream"] = result["kind"] == "mixed" and result["count"] == 16 and result["old_path"] is None
                    checks["last_hash"] = result["hash"] == hashlib.sha256("修改 11\r\n".encode()).hexdigest()
                    checks["last_pair"] = ("-修改 10\n+修改 11\n" in result["diff"] and
                                           not result["truncated"] and "diff_cache_limited" not in result)
                if name == "pending-limited":
                    checks["limited"] = (result["diff_cache_limited"] is True and "diff" not in result and
                                         "truncated" not in result and result["kind"] == "modified")
                    charged = 127 * (256 * 1024 + len("000.txt") + 128)
                    checks["budget"] = f"diff-cache code=0 count={charged} ".encode() in diagnostics
            except (ValueError, TypeError, KeyError, IndexError):
                checks["one_json"] = False
        if name == "initial-closed":
            checks["closed"] = not diagnostics
        elif name != "initial-text":
            checks["streams"] = diagnostics.count(b"child-out") == diagnostics.count(b"child-err") == count
        record.update(checks=checks, passed=all(checks.values()))
        (folder / "report.json").write_text(json.dumps(record, indent=2, ensure_ascii=False), encoding="utf8")
        print(name, checks, flush=True)
        return record["passed"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--executable", type=Path, required=True)
    parser.add_argument("--driver", type=Path, required=True)
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    root = args.out or Path.cwd() / ("watchfile-then-" + uuid.uuid4().hex)
    root.mkdir(parents=True, exist_ok=False)
    exe, driver = args.executable.resolve(), args.driver.resolve()
    poll = ["--poll", "50ms"]
    pending = ["--debounce", "30s", "--json"]
    initial = ["--initial", "--once", "--timeout", "300ms"]
    cases = [
        ("pending-native", driver, pending),
        ("pending-once", driver, poll + pending + ["--once", "--timeout", "15s"]),
        ("pending-stream", driver, poll + pending + ["--recursive", "--diff", "--hash", "--ext", "txt",
                                                     "--exclude", "ignore.txt"]),
        ("pending-limited", driver, poll + pending + ["--recursive", "--diff"]),
        ("pending-broken", driver, poll + pending),
        ("running", driver, poll + ["--json", "--once", "--debounce", "0"]),
        ("initial-json", exe, initial + ["--json"]),
        ("initial-text", exe, initial),
        ("timeout-pending", exe, poll + pending + ["--initial", "--once", "--timeout", "2s"]),
    ]
    if not WIN:
        cases.append(("initial-closed", exe, initial + ["--json"]))
    if WIN:
        kernel = ctypes.windll.kernel32
        kernel.FreeConsole()
        if not kernel.AllocConsole():
            raise RuntimeError("无法分配独立测试控制台")
        kernel.GetConsoleWindow.restype = ctypes.c_void_p
        ctypes.windll.user32.ShowWindow(ctypes.c_void_p(kernel.GetConsoleWindow()), 0)
    try:
        if sys.platform == "linux":
            check_inotify_paths(exe, root)
        results = [run_case(name, command, flags, root / name) for name, command, flags in cases]
        return 0 if all(results) else 1
    finally:
        if WIN:
            kernel.FreeConsole()


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--child":
        raise SystemExit(child(sys.argv[2]))
    raise SystemExit(main())
