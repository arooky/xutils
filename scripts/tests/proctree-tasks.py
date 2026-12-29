"""用本任务自建进程验收两项常见任务、帮助示例及错误后恢复。"""

import argparse
import hashlib
import json
import os
from pathlib import Path
import signal
import subprocess
import sys


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    parser.add_argument("report", type=Path)
    parser.add_argument("--sha", required=True)
    args = parser.parse_args()
    exe = args.executable.resolve(strict=True)
    records = []

    def run(argv, expected=0):
        result = subprocess.run([str(exe), *argv], capture_output=True, timeout=10)
        record = dict(args=argv, exit=result.returncode,
                      stdout=result.stdout.decode("utf-8", "replace"),
                      stderr=result.stderr.decode("utf-8", "replace"))
        records.append(record)
        assert result.returncode == expected, record
        return result

    fixture = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
    try:
        pid = str(fixture.pid)
        for argv in [[], ["--json"], ["--name", "proctree"],
                     ["--name", "proctree", "--ancestors"],
                     ["--name", "proctree", "--show", "path"],
                     ["--name", "proctree", "--format", "dot"],
                     ["--watch", "--once"], ["--json", "--watch", "--once"]]:
            run(argv)
        quiet = run(["--name", "proctree", "-q"])
        lines = quiet.stdout.splitlines()
        assert lines and all(line.isdigit() for line in lines) and not quiet.stderr
        base = ["--pid", pid, "--depth", "0"]
        data = json.loads(run(base + ["--json", "--show", "path,memory,user"]).stdout)
        assert "dot" not in data["result"] and data["result"]["query"]["minimal"]
        assert "cmdline" not in data["result"]["roots"][0]
        assert data["result"]["roots"][0]["pid"] == fixture.pid
        path_key = "exe_path" if os.name == "nt" else "exe"
        assert all(key in data["result"]["roots"][0] for key in ("memory", "user", path_key))
        full = json.loads(run(base + ["--json", "--full"]).stdout)["result"]
        assert full["dot"].startswith("digraph") and "cmdline" in full["roots"][0]
        cut = json.loads(run(base + ["--json", "--ancestors"]).stdout)["result"]
        assert cut["truncated"] and cut["target_truncated"]
        assert "更深层" in run(base + ["--ancestors"]).stderr.decode("utf-8")
        assert run(base + ["--quiet"]).stdout.strip() == pid.encode()
        assert b"digraph" in run(base + ["--format", "dot"]).stdout
        data = json.loads(run(["--pid", pid, "--ancestors", "--json"]).stdout)
        pending = data["result"]["roots"][:]
        found = set()
        while pending:
            node = pending.pop()
            found.add(node["pid"])
            pending.extend(node["children"])
        assert fixture.pid in found and os.getpid() in found
        for argv, code, error in [(["--pid", "4294967294"], 4, "not_found"),
                                  (["--name", "no-such-proctree-name-xyz"], 1, "no_match"),
                                  (["--depth", "-1"], 2, "usage_error"),
                                  (["--watch", "--once", "--timeout", "0ms"], 124, "timeout"),
                                  (["--watch", "--interval", "9223372036854775808ms"], 3, "invalid_input")]:
            data = json.loads(run(argv + ["--json"], code).stdout)
            assert not data["ok"] and data["result"] is None and data["error"]["code"] == error
            assert json.loads(run(base + ["--json"]).stdout)["ok"]
        # 真持续观察使用有界私有子进程，Linux 验证既定信号退出语义。
        if os.name != "nt":
            for stop in (signal.SIGINT, signal.SIGTERM):
                process = subprocess.Popen([str(exe), "--pid", pid, "--json", "--watch", "--interval", "20ms"],
                                           stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                try:
                    first = process.stdout.readline()
                    assert json.loads(first)["ok"]
                    process.send_signal(stop)
                    out, err = process.communicate(timeout=5)
                    records.append(dict(args=["watch", stop.name], exit=process.returncode,
                                        stdout=(first + out).decode(), stderr=err.decode()))
                    assert process.returncode == 0 and not err
                    assert all(json.loads(line)["ok"] for line in out.splitlines())
                finally:
                    if process.poll() is None:
                        process.kill()
                        process.wait()
    finally:
        fixture.terminate()
        fixture.wait(timeout=5)
        with args.report.open("x", encoding="utf-8") as report:
            json.dump(dict(sha=args.sha, platform=sys.platform, artifact=str(exe),
                           sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), records=records),
                      report, ensure_ascii=False, indent=2)
    print(f"两项任务/九条帮助例/错误恢复：{len(records)} 项通过")


if __name__ == "__main__":
    main()
