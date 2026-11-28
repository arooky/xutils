"""验证真实输出管道断开和最大合法超时；仅查询本测试进程。"""

import argparse
import hashlib
import json
import os
from pathlib import Path
import signal
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    executable = args.executable.resolve(strict=True)
    pid = str(os.getpid())
    records = []
    cases = [
        ["--help"],
        ["--version"],
        ["--pid", pid, "--json"],
        ["--pid", pid, "--watch", "--once", "--json"],
        ["--pid", pid, "--watch", "--interval", "1ms", "--json"],
    ]
    # 独占创建报告，避免重跑覆盖原始失败证据。
    with args.report.open("x", encoding="utf-8") as report:
        for argv in cases:
            reader, writer = os.pipe()
            os.close(reader)
            try:
                try:
                    result = subprocess.run(
                        [str(executable), *argv], stdout=writer,
                        stderr=subprocess.PIPE, timeout=5,
                    )
                    expected = 1 if os.name == "nt" else -signal.SIGPIPE
                    records.append({
                        "args": argv, "exit": result.returncode,
                        "stderr": result.stderr.decode("utf-8", errors="replace"),
                        "passed": result.returncode == expected,
                    })
                except subprocess.TimeoutExpired:
                    records.append({"args": argv, "timedOut": True, "passed": False})
            finally:
                os.close(writer)

        argv = ["--pid", pid, "--watch", "--once", "--timeout",
                "9223372036854775807ms", "--json"]
        try:
            result = subprocess.run([str(executable), *argv], capture_output=True, timeout=10)
            try:
                data = json.loads(result.stdout)
                valid = data.get("ok") is True
            except (ValueError, UnicodeError):
                valid = False
            records.append({
                "args": argv, "exit": result.returncode,
                "stdout": result.stdout.decode("utf-8", errors="replace"),
                "stderr": result.stderr.decode("utf-8", errors="replace"),
                "passed": result.returncode == 0 and valid and not result.stderr,
            })
        except subprocess.TimeoutExpired:
            records.append({"args": argv, "timedOut": True, "passed": False})
        json.dump({"artifact": str(executable),
                   "sha256": hashlib.sha256(executable.read_bytes()).hexdigest(),
                   "records": records}, report, ensure_ascii=False, indent=2)
        report.write("\n")
    print(f"{sum(item['passed'] for item in records)}/{len(records)} passed")
    return 0 if all(item["passed"] for item in records) else 1


if __name__ == "__main__":
    raise SystemExit(main())
