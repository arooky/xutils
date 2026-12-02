#!/usr/bin/env python3
"""在自建进程组发送真实取消；覆盖空闲与待刷新事件，不把测试强停当成功。"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import signal
import subprocess
import tempfile
import time


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--executable", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    exe = args.executable.resolve()
    args.out.mkdir(parents=True, exist_ok=False)
    if os.name == "nt":
        kernel = ctypes.windll.kernel32
        kernel.FreeConsole()
        assert kernel.AllocConsole()
        kernel.GetConsoleWindow.restype = ctypes.c_void_p
        ctypes.windll.user32.ShowWindow(ctypes.c_void_p(kernel.GetConsoleWindow()), 0)
    cases = []
    try:
        for name in ("idle", "pending", "pending-broken-output"):
            with tempfile.TemporaryDirectory(prefix="watchfile-cancel-") as temp:
                argv = [str(exe), temp, "--poll", "50ms", "--debounce", "10s", "--json"]
                proc = subprocess.Popen(argv, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                    creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if os.name == "nt" else 0)
                broken = name.endswith("broken-output")
                if broken:
                    proc.stdout.close()
                time.sleep(0.3)
                if name != "idle":
                    (Path(temp) / "probe.txt").write_text("changed", encoding="utf-8")
                    time.sleep(0.2)
                api_ok = bool(kernel.GenerateConsoleCtrlEvent(1, proc.pid)) if os.name == "nt" else True
                if os.name != "nt":
                    os.kill(proc.pid, signal.SIGINT)
                stopped = False
                try:
                    proc.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    stopped = True
                    proc.kill()
                    proc.wait()
                out = b"" if broken else proc.stdout.read()
                err = proc.stderr.read()
                if not broken:
                    proc.stdout.close()
                proc.stderr.close()
                expected = (1 if os.name == "nt" else -signal.SIGPIPE) if broken else 0
                correct_output = (not out if name == "idle" else b"probe.txt" in out) if not broken else True
                (args.out / (name + ".stdout")).write_bytes(out)
                (args.out / (name + ".stderr")).write_bytes(err)
                cases.append(dict(name=name, argv=argv, cancel_api_ok=api_ok, exit_code=proc.returncode,
                    expected=expected, stopped_by_test=stopped,
                    passed=api_ok and not stopped and proc.returncode == expected and correct_output))
    finally:
        if os.name == "nt":
            kernel.FreeConsole()
    result = dict(sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), cases=cases,
                  passed=all(case["passed"] for case in cases))
    (args.out / "report.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
