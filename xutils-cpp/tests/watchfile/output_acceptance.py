#!/usr/bin/env python3
"""Watchfile 真实输出故障回归；原始双流、退出状态与实物 hash 按次保全。"""
import argparse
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
    parser.add_argument("--observe", action="store_true", help="红例取证，不把期望不符伪报通过")
    args = parser.parse_args()
    exe = args.executable.resolve()
    args.out.mkdir(parents=True, exist_ok=False)
    cases = []
    endpoints = ["broken_pipe"] if os.name == "nt" else ["dev_full", "broken_pipe"]
    with tempfile.TemporaryDirectory(prefix="watchfile-output-") as temp:
        root = Path(temp)
        for endpoint in endpoints:
            for name, argv, expected, event in [
                ("help", ["--help"], 1, False),
                ("version", ["--version"], 1, False),
                ("missing", ["missing-watchfile-output", "--json"], 4, False),
                ("usage", ["--unknown-watchfile-output", "--json"], 2, False),
                ("timeout", [str(root), "--once", "--timeout", "100ms", "--json"], 124, False),
            ] + [(mode + suffix, [str(root), "--poll", "50ms", "--debounce", "0"] + flags + once,
                   1, True)
                  for mode, flags in [("human", []), ("json", ["--json"]), ("quiet", ["--quiet"])]
                  for suffix, once in [("_once", ["--once", "--timeout", "2s"]), ("_continuous", [])]]:
                key = endpoint + "-" + name
                folder = args.out / key
                folder.mkdir()
                sink = open("/dev/full", "wb", buffering=0) if endpoint == "dev_full" else subprocess.PIPE
                proc = subprocess.Popen([str(exe), *argv], cwd=root, stdout=sink, stderr=subprocess.PIPE)
                if endpoint == "broken_pipe":
                    proc.stdout.close()
                stopped = False
                if event:
                    # 此延迟不宣称原生后端就绪；这里显式选定轮询，单次触发用于输出端故障。
                    time.sleep(0.3)
                    (root / "trigger.txt").write_bytes(key.encode())
                try:
                    proc.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    stopped = True
                    proc.kill()
                    proc.wait()
                err = proc.stderr.read()
                proc.stderr.close()
                if endpoint == "dev_full":
                    sink.close()
                (folder / "stdout.bin").write_bytes(b"")
                (folder / "stderr.bin").write_bytes(err)
                actual_expected = -signal.SIGPIPE if os.name != "nt" and endpoint == "broken_pipe" else expected
                cases.append(dict(name=key, argv=argv, exit_code=proc.returncode,
                                  expected=actual_expected, stopped_by_test=stopped,
                                  passed=not stopped and proc.returncode == actual_expected))
        # 相邻诊断路径：坏stderr保留业务非零；quiet抑制提示但不抑制超时错误。
        for endpoint in endpoints:
            for name, argv, expected in [
                ("verbose", [str(root), "--poll", "50ms", "-vv"], 1),
                ("initial-dry-run", [str(root), "--initial", "--dry-run", "--then", "--", "unused"], 1),
                ("missing-human", ["missing-watchfile-output"], 4),
                ("quiet-timeout", [str(root), "--once", "--timeout", "100ms", "--quiet"], 124),
                ("missing-json", ["missing-watchfile-output", "--json"], 4),
            ]:
                key = "stderr-" + endpoint + "-" + name
                folder = args.out / key
                folder.mkdir()
                sink = open("/dev/full", "wb", buffering=0) if endpoint == "dev_full" else subprocess.PIPE
                proc = subprocess.Popen([str(exe), *argv], cwd=root, stdout=subprocess.PIPE, stderr=sink)
                if endpoint == "broken_pipe":
                    proc.stderr.close()
                stopped = False
                try:
                    proc.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    stopped = True
                    proc.kill()
                    proc.wait()
                out = proc.stdout.read()
                proc.stdout.close()
                if endpoint == "dev_full":
                    sink.close()
                (folder / "stdout.bin").write_bytes(out)
                (folder / "stderr.bin").write_bytes(b"")
                writes_diagnostic = name != "missing-json"
                actual_expected = (-signal.SIGPIPE if os.name != "nt" and endpoint == "broken_pipe"
                                   and writes_diagnostic else expected)
                cases.append(dict(name=key, argv=argv, exit_code=proc.returncode,
                                  expected=actual_expected, stopped_by_test=stopped,
                                  passed=not stopped and proc.returncode == actual_expected))
        # 首次事件写错后不得继续跑后续 --then。标记在监视根外，避免命令自触发。
        marker = root.parent / (root.name + "-then.txt")
        try:
            command = (["cmd.exe", "/d", "/c", "echo run>>" + str(marker)] if os.name == "nt" else
                       ["sh", "-c", 'printf "run\\n" >> "$1"', "sh", str(marker)])
            argv = [str(root), "--poll", "50ms", "--debounce", "0", "--json", "--then", "--", *command]
            proc = subprocess.Popen([str(exe), *argv], cwd=root, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            proc.stdout.close()
            time.sleep(0.3)
            (root / "trigger.txt").write_bytes(b"first-then")
            stopped = False
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                stopped = True
                proc.kill()
                proc.wait()
            err = proc.stderr.read()
            proc.stderr.close()
            (root / "trigger.txt").write_bytes(b"second-then")
            count = len(marker.read_text().splitlines()) if marker.is_file() else 0
            (args.out / "then-first-error.stderr").write_bytes(err)
            expected = 1 if os.name == "nt" else -signal.SIGPIPE
            cases.append(dict(name="then-first-error", argv=argv, exit_code=proc.returncode,
                              expected=expected, stopped_by_test=stopped, command_count=count,
                              passed=not stopped and proc.returncode == expected and count == 1))
        finally:
            marker.unlink(missing_ok=True)
    result = dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
                  platform=os.name, cases=cases, passed=all(case["passed"] for case in cases))
    (args.out / "report.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["passed"] or args.observe else 1


if __name__ == "__main__":
    raise SystemExit(main())
