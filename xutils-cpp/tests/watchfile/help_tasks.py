#!/usr/bin/env python3
"""逐条实跑根帮助的两个有界任务，保存正常事件与过滤后的受控副作用。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import uuid


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--executable", type=Path, required=True)
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    args.out = args.out or Path.cwd() / ("watchfile-help-" + uuid.uuid4().hex)
    exe = args.executable.resolve()
    args.out.mkdir(parents=True, exist_ok=False)
    cases = []
    help_result = subprocess.run([str(exe), "--help"], capture_output=True)
    (args.out / "help.stdout").write_bytes(help_result.stdout)
    (args.out / "help.stderr").write_bytes(help_result.stderr)
    assert help_result.returncode == 0
    assert b"watchfile watchfile-demo --once --timeout 8s" in help_result.stdout
    for task in (1, 2):
        with tempfile.TemporaryDirectory(prefix="watchfile-help-") as temp:
            root = Path(temp)
            directory = root / "watchfile-demo"
            directory.mkdir()
            argv = [str(exe), "watchfile-demo"]
            if task == 2:
                argv += ["--ext", "txt"]
            argv += ["--once", "--timeout", "8s"]
            if task == 2:
                argv += ["--then", "--"] + (["cmd.exe", "/d", "/c", "echo changed>watchfile-demo-marker.txt"]
                    if os.name == "nt" else ["sh", "-c", "printf changed > watchfile-demo-marker.txt"])
            proc = subprocess.Popen(argv, cwd=root, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            positive = None
            if task == 2:
                # 仅移除ext，保持同一目录、默认防抖与then；独立标记不与被测进程混淆。
                positive_argv = [value.replace("watchfile-demo-marker.txt", "watchfile-demo-positive.txt")
                                 for value in argv[:2] + argv[4:]]
                positive = subprocess.Popen(positive_argv, cwd=root, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            # 实际产品单次触发；此等待不当作内部监视已提交的证据。
            time.sleep(0.4)
            noise_ignored = True
            if task == 2:
                (directory / "noise.log").write_text("noise", encoding="utf-8")
                try:
                    positive_out, positive_err = positive.communicate(timeout=3)
                    positive_stopped = False
                except subprocess.TimeoutExpired:
                    positive_stopped = True
                    positive.kill()
                    positive_out, positive_err = positive.communicate()
                (args.out / "task-2-positive.stdout").write_bytes(positive_out)
                (args.out / "task-2-positive.stderr").write_bytes(positive_err)
                # 观察窗口由无过滤正控制真实完成noise事件与命令决定，不靠短于debounce的睡眠。
                noise_ignored = (not positive_stopped and positive.returncode == 0 and b"noise.log" in positive_out
                    and (root / "watchfile-demo-positive.txt").is_file()
                    and proc.poll() is None and not (root / "watchfile-demo-marker.txt").exists())
            (directory / ("probe.txt" if task == 1 else "keep.txt")).write_text("changed", encoding="utf-8")
            stopped = False
            try:
                out, err = proc.communicate(timeout=8)
            except subprocess.TimeoutExpired:
                stopped = True
                proc.kill()
                out, err = proc.communicate()
            (args.out / f"task-{task}.stdout").write_bytes(out)
            (args.out / f"task-{task}.stderr").write_bytes(err)
            marker = root / "watchfile-demo-marker.txt"
            checks = dict(exit_zero=proc.returncode == 0, not_stopped=not stopped,
                          event=(b"probe.txt" if task == 1 else b"keep.txt") in out,
                          no_noise_in_result=b"noise.log" not in out,
                          noise_ignored=noise_ignored,
                          marker=task == 1 or marker.is_file() and marker.read_text().strip() == "changed")
            cases.append(dict(task=task, argv=argv, checks=checks, passed=all(checks.values())))
    result = dict(sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), cases=cases,
                  passed=all(case["passed"] for case in cases))
    (args.out / "report.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
