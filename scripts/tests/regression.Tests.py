"""用临时 Git 仓库和本平台真实子进程验收持续回归入口。"""
import argparse
import copy
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import unittest

RUNNER = Path(__file__).resolve().parents[1] / "regression.py"
BASE = dict(id="success", group="合成", purpose="运行真实子进程", trigger="契约变更",
            platforms=["windows", "linux"], prerequisite="Python、Git 与本地临时目录",
            tools=[], inputs={}, argv=["{python}", "probe.py", "success"], timeout_seconds=15, result=None)
PROBE = """import os, subprocess, sys, time
from pathlib import Path
mode = sys.argv[1]
if mode == 'timer':
    time.sleep(2.5)
    Path(sys.argv[2]).write_text('未被清理')
elif mode == 'timeout':
    subprocess.Popen([sys.executable, __file__, 'timer', sys.argv[2]])
    print('后代已启动', flush=True)
    time.sleep(20)
else:
    os.write(1, bytes([0, 13, 10, 255]))
    os.write(2, '中文错误流'.encode())
    if mode == 'fail': sys.exit(17)
    if mode == 'broken': Path(sys.argv[2]).write_bytes(b'{')
    if mode == 'arg': assert sys.argv[2] == '中文 空格 & $()'
"""


def fixture(root):
    scripts = root / "scripts"
    scripts.mkdir(parents=True)
    shutil.copy2(RUNNER, scripts / "regression.py")
    (root / "probe.py").write_text(PROBE, encoding="utf-8")
    checks = [copy.deepcopy(BASE)]
    for name, fields in [
        ("fail", dict(argv=["{python}", "probe.py", "fail"])),
        ("timeout", dict(argv=["{python}", "probe.py", "timeout", "{evidence}/marker"], timeout_seconds=1)),
        ("missing", dict(tools=["xutils-deliberately-absent-program"])),
        ("external", dict(inputs={"exe": "executable"}, argv=["{python}", "probe.py", "external", "{exe}"])),
        ("inapplicable", dict(platforms=["linux" if os.name == "nt" else "windows"])),
        ("bad-result", dict(result=dict(path="absent.json", key="ok", equals=True))),
        ("broken-result", dict(argv=["{python}", "probe.py", "broken", "{evidence}/result.json"],
                               result=dict(path="result.json", key="ok", equals=True))),
        ("argument", dict(argv=["{python}", "probe.py", "arg", "中文 空格 & $()"])),
    ]:
        checks.append({**copy.deepcopy(BASE), **fields, "id": name})
    config = scripts / "regression-checks.json"
    config.write_text(json.dumps(dict(schema=1, checks=checks), ensure_ascii=False), encoding="utf-8")
    for args in (["init", "-q"], ["add", "."],
                 ["-c", "user.name=回归", "-c", "user.email=test@example.invalid",
                  "-c", "commit.gpgSign=false", "commit", "-qm", "建立合成夹具"]):
        subprocess.run(["git", *args], cwd=root, check=True, capture_output=True)
    return config


def cli(root, *args):
    return subprocess.run([sys.executable, str(root / "scripts/regression.py"), *map(str, args)],
                          cwd=root.parent, capture_output=True, timeout=40,
                          env=dict(os.environ, PYTHONUTF8="1", PYTHONDONTWRITEBYTECODE="1"))


class RunnerContract(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="xreg-")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / "中文 源码"
        self.config = fixture(self.root)
        self.out = self.root.parent / "验收 原件"

    def invoke(self, expected, *args):
        result = cli(self.root, *args)
        self.assertEqual(result.returncode, expected, (result.stdout, result.stderr))
        return result

    def run_checks(self, expected, *names, extra=()):
        self.invoke(expected, "run", "--check", *names, "--evidence", self.out, *extra)
        return json.loads((self.out / "report.json").read_bytes())

    def test_list_plan_read_only(self):
        self.assertGreater(len(json.loads(self.invoke(0, "list").stdout)), 1)
        plan = self.invoke(0, "plan", "--check", "timeout", "argument", "--evidence", self.out)
        self.assertEqual(json.loads(plan.stdout)[0]["id"], "timeout")
        self.assertFalse(self.out.exists())

    def test_selected_processes_source_and_bytes(self):
        report = self.run_checks(1, "fail", "argument", "success")
        self.assertEqual(report["selected"], ["fail", "argument", "success"])
        self.assertEqual(report["counts"], dict(passed=2, failed=1, timeout=0, missing=0, inapplicable=0,
                                                **{"not-run": len(report["checks"]) - 3}))
        self.assertFalse(report["dirty"])
        self.assertEqual(report["sha"], subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=self.root).decode().strip())
        rows = {row["id"]: row for row in report["checks"]}
        self.assertEqual(rows["fail"]["exit_code"], 17)
        self.assertEqual(rows["success"]["exit_code"], 0)
        self.assertIsNone(rows["timeout"]["exit_code"])
        for filename, data in (("stdout.bin", bytes([0, 13, 10, 255])), ("stderr.bin", "中文错误流".encode())):
            self.assertEqual((self.out / "fail" / filename).read_bytes(), data)
            self.assertEqual(rows["fail"]["files"][filename], hashlib.sha256(data).hexdigest())
        self.invoke(1, "verify", "--evidence", self.out)
        self.invoke(1, "run", "--check", "success", "--evidence", self.out)

    def test_timeout_owns_descendants(self):
        report = self.run_checks(1, "timeout", "success")
        self.assertEqual((report["counts"]["timeout"], report["counts"]["passed"]), (1, 1))
        self.assertIn("后代已启动", (self.out / "timeout/stdout.bin").read_text(encoding="utf-8"))
        time.sleep(2.7)
        self.assertFalse((self.out / "timeout/marker").exists())

    def test_preconditions_platform_and_external_path(self):
        report = self.run_checks(1, "missing", "external", "inapplicable")
        self.assertEqual((report["counts"]["missing"], report["counts"]["inapplicable"], report["counts"]["passed"]),
                         (2, 1, 0))
        self.out = self.root.parent / "输入验收"
        (self.root / "未提交输入.txt").touch()
        report = self.run_checks(0, "external", extra=("--input", "exe=" + sys.executable))
        self.assertTrue(report["dirty"])
        self.assertIn(sys.executable, next(row for row in report["checks"] if row["id"] == "external")["argv"])

    def test_invalid_selection_and_catalog(self):
        for args in (("run", "--evidence", self.out), ("run", "--check", "--evidence", self.out),
                     ("plan", "--check", "unknown"), ("run", "--check", "success", "success", "--evidence", self.out),
                     ("run", "--check", "success", "--input", "exe=abc", "--evidence", self.out)):
            self.assertNotEqual(cli(self.root, *args).returncode, 0)
            self.assertFalse(self.out.exists())
        for broken in ("{", '{"schema":1,"checks":[]}', '{"schema":1,"schema":1,"checks":[]}',
                       json.dumps(dict(schema=1, checks=[{**BASE, "timeout_seconds": False}]))):
            self.config.write_text(broken, encoding="utf-8")
            self.invoke(1, "list")
            self.invoke(1, "run", "--check", "success", "--evidence", self.out)
            self.assertFalse(self.out.exists())

    def test_corrupt_report_or_stream_fails(self):
        self.run_checks(0, "success")
        self.invoke(0, "verify", "--evidence", self.out)
        stream = self.out / "success/stdout.bin"
        original = stream.read_bytes()
        stream.write_bytes(b"modified")
        self.invoke(1, "verify", "--evidence", self.out)
        stream.write_bytes(original)
        path = self.out / "report.json"
        report = json.loads(path.read_bytes())
        report["schema"] = 1
        for row in report["checks"]:
            del row["result_path"]
        path.write_text(json.dumps(report), encoding="utf-8")
        (self.out / "report.sha256").write_text(hashlib.sha256(path.read_bytes()).hexdigest(), encoding="ascii")
        self.invoke(0, "verify", "--evidence", self.out)
        report.pop("sha")
        path.write_text(json.dumps(report), encoding="utf-8")
        (self.out / "report.sha256").write_text(hashlib.sha256(path.read_bytes()).hexdigest(), encoding="ascii")
        self.invoke(1, "verify", "--evidence", self.out)

    def test_missing_child_report_is_failure(self):
        report = self.run_checks(1, "bad-result", "broken-result")
        for row in report["checks"]:
            if row["id"] in ("bad-result", "broken-result"):
                self.assertEqual((row["status"], row["exit_code"]), ("failed", 0))


def failure_probe(evidence):
    with tempfile.TemporaryDirectory(prefix="xreg-control-") as tmp:
        root = Path(tmp) / "负对照"
        fixture(root)
        child = cli(root, "run", "--check", "fail", "success", "--evidence", evidence.resolve())
        sys.stdout.buffer.write(child.stdout)
        sys.stderr.buffer.write(child.stderr)
        return child.returncode


if __name__ == "__main__":
    if sys.argv[1:2] == ["--failure-probe"]:
        parser = argparse.ArgumentParser(description="运行应当非零的独立负对照")
        parser.add_argument("--failure-probe", type=Path, required=True)
        sys.exit(failure_probe(parser.parse_args().failure_probe))
    unittest.main(verbosity=2)
