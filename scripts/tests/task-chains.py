"""用私有夹具验证执行记录、配置状态和本机进程查询。"""
import argparse
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import unittest


class Chains(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="xutils-chains-")
        self.addCleanup(folder.cleanup)
        self.cwd = Path(folder.name)
        self.env = dict(os.environ, NO_COLOR="1", XR_CONFIG="one")

    def invoke(self, name, *args, code=0, data=b""):
        program = BIN / (name + (".exe" if os.name == "nt" else ""))
        result = subprocess.run([program, *args], cwd=self.cwd, env=self.env,
                                capture_output=True, input=data, timeout=15)
        self.assertEqual(result.returncode, code, (name, args, result.stderr[:200]))
        if code == 0:
            self.assertEqual(result.stderr, b"")
        return result.stdout

    def machine(self, name, *args, **kw):
        row = json.loads(self.invoke(name, "--json", *args, **kw))
        self.assertEqual(row["tool"], name)
        self.assertEqual(row["ok"], kw.get("code", 0) == 0)
        return row["result"]

    def test_record_to_log(self):
        program = 'print(\'{"msg":"ok","service":"api"}\');print(\'{"msg":"ok","service":"api"}\');print(\'{"msg":"ok","service":"worker"}\')'
        self.invoke("runx", "--out", "record", "--", sys.executable, "-I", "-c", program)
        raw = self.invoke("runx", "output", "record", "--stream", "stdout", "--raw")
        report = self.machine("logx", "--input-format", "jsonl", "--stats", "--group-by", "service",
                              "--top", "1", "-", data=raw)
        by_field = report["stats"]["by_field"]
        self.assertEqual(by_field["groups"], [{"type": "string", "value": "api", "count": 2}])
        self.assertEqual(by_field["omitted"], 1)
        self.assertEqual(report["matched"], 3)
        self.machine("logx", "--input-format", "jsonl", "-", data=raw + b"!\n", code=3)

    def test_config_and_snapshot(self):
        (self.cwd / "template.env").write_bytes(b"XR_CONFIG=\n")
        (self.cwd / "target.env").write_bytes(b"XR_CONFIG=one\n")
        (self.cwd / "vars.txt").write_bytes(b"XR_CONFIG\n")
        report = self.invoke("kvx", "check", "--template", "template.env", "target.env", "--non-empty", "--json")
        self.assertTrue(json.loads(report)["result"]["valid"])
        self.assertNotIn(b'"one"', report)
        self.machine("envx", "--check", "--non-empty", "XR_CONFIG")
        self.invoke("driftx", "snapshot", "--scope", "env", "--env-state-only", "--vars-file", "vars.txt", "state.json")
        self.assertNotIn(b'"one"', (self.cwd / "state.json").read_bytes())
        self.env["XR_CONFIG"] = "two"
        args = ("check", "--use-snapshot-scope", "--json", "state.json")
        self.assertTrue(json.loads(self.invoke("driftx", *args))["ok"])
        del self.env["XR_CONFIG"]
        self.machine("envx", "--check", "--non-empty", "XR_CONFIG", code=1)
        delta = self.invoke("driftx", *args, code=1)
        self.assertIn(b"XR_CONFIG", delta)
        self.assertNotIn(b'"one"', delta)

    def test_listener_parent_tree(self):
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen()
            owners = self.machine("ownx", "--diagnostics", "port", str(listener.getsockname()[1]))
            owner = next(row for row in owners["listeners"] if row["pid"] == os.getpid())
            ps = self.machine("pidofx", "--parent", "--diagnostics", owner["name"])
            process = next(row for row in ps["processes"] if row["pid"] == owner["pid"])
            self.assertEqual(process["ppid_status"], "available")
            self.assertEqual(process["ppid"], os.getppid())
            tree = self.invoke("proctree", "--pid", str(process["pid"]), "--ancestors")
            self.assertIn(str(process["pid"]).encode(), tree)
            self.assertIn(str(process["ppid"]).encode(), tree)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, required=True)
    BIN = parser.parse_args().bin.resolve(strict=True)
    unittest.main(argv=[sys.argv[0]])
