#!/usr/bin/env python3
"""分别保全原截断场景、实际准备观察和父进程等待/终止；不重试失败。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import queue
import subprocess
import tempfile
import threading
import time
import uuid


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--executable", type=Path, required=True)
    parser.add_argument("--driver", type=Path, required=True)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--prepared-only", action="store_true")
    args = parser.parse_args()
    args.out = args.out or Path.cwd() / ("watchfile-diff-" + uuid.uuid4().hex)
    args.out.mkdir(parents=True, exist_ok=False)
    results = []
    old = "".join(f"old-line-{i}-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\n" for i in range(400)).encode()
    new = "".join(f"new-line-{i}-yyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy\n" for i in range(400)).encode()
    for prepared in ([True] if args.prepared_only else [False, True]):
        name = "prepared-driver" if prepared else "original-product"
        folder = args.out / name
        folder.mkdir()
        exe = (args.driver if prepared else args.executable).resolve()
        record = dict(name=name, executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest())
        with tempfile.TemporaryDirectory(prefix="watchfile-diff-") as temp:
            target = Path(temp) / "big.txt"
            target.write_bytes(old)
            started = time.monotonic()
            proc = subprocess.Popen([str(exe), temp, "--diff", "--once", "--timeout", "8s",
                                     "--debounce", "0", "--json"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            lines = queue.Queue()
            error_bytes = bytearray()
            output_bytes = bytearray()
            def read_output():
                output_bytes.extend(proc.stdout.read())
            def read_error():
                for line in iter(proc.stderr.readline, b""):
                    error_bytes.extend(line)
                    lines.put(line)
            reader = threading.Thread(target=read_error)
            output_reader = threading.Thread(target=read_output)
            reader.start()
            output_reader.start()
            ready = not prepared
            if prepared:
                submitted = seeded = False
                end = time.monotonic() + 3
                while time.monotonic() < end and not ready:
                    try:
                        line = lines.get(timeout=0.05)
                    except queue.Empty:
                        continue
                    submitted |= b"watch-submitted code=0" in line
                    seeded |= b"seed-end code=0 count=1" in line
                    ready = submitted and seeded
            else:
                time.sleep(0.4)
            record["ready_observed"] = ready if prepared else None
            record["trigger_seconds"] = time.monotonic() - started
            if ready:
                fd = os.open(target, os.O_WRONLY | (0 if prepared else os.O_TRUNC))
                try:
                    written = os.write(fd, new)
                    record["write"] = dict(api="os.write", requested=len(new), written=written,
                                           truncate=not prepared, completed_seconds=time.monotonic() - started)
                    os.fsync(fd)
                    record["fsync"] = True
                finally:
                    os.close(fd)
            record["stopped_by_test"] = False
            try:
                proc.wait(timeout=8)
                record["parent_wait"] = "exited"
            except subprocess.TimeoutExpired:
                record["parent_wait"] = "timeout"
                record["observed_exit_before_stop"] = proc.poll()
                record["stopped_by_test"] = True
                proc.kill()
                proc.wait()
            output_reader.join()
            output = bytes(output_bytes)
            reader.join()
            proc.stdout.close()
            proc.stderr.close()
            record["exit_code"] = proc.returncode
            record["elapsed_seconds"] = time.monotonic() - started
            (folder / "stdout.bin").write_bytes(output)
            (folder / "stderr.bin").write_bytes(error_bytes)
            try:
                body = json.loads(output)
                record["assertions"] = dict(exit_zero=proc.returncode == 0, ok=body["ok"] is True,
                    complete_write=record.get("write", {}).get("written") == len(new),
                    has_diff="diff" in body["result"], truncated=body["result"].get("truncated") is True,
                    bounded=len(body["result"].get("diff", "").encode()) <= 4096)
            except (ValueError, KeyError, TypeError):
                record["assertions"] = dict(valid_json=False)
            record["passed"] = ready and not record["stopped_by_test"] and all(record["assertions"].values())
        (folder / "report.json").write_text(json.dumps(record, ensure_ascii=False, indent=2), encoding="utf-8")
        results.append(record)
        if not record["passed"]:
            break
    (args.out / "report.json").write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(results, ensure_ascii=False, indent=2))
    return 0 if all(item["passed"] for item in results) else 1


if __name__ == "__main__":
    raise SystemExit(main())
