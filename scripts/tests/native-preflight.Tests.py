"""本机预检的边界与进程结果。真实卷和 Zsh 单独在对应环境执行。"""

import json
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


SCRIPT = Path(__file__).with_name("native-preflight.py")
PROBE = runpy.run_path(str(SCRIPT))


class Preflight(unittest.TestCase):
    def test_volume_identity_and_readiness(self):
        volumes = {"C": "a", "H": "A", "I": "b"}
        self.assertEqual(PROBE["select_root"]("C", "CDHI", volumes.get), "I")
        for source, candidates in (("C", "CDH"), ("D", "I"), ("C", "")):
            with self.subTest(source=source, roots=candidates), self.assertRaises(ValueError):
                PROBE["select_root"](source, candidates, volumes.get)

    def test_shell_success_requires_status_both_symbols_and_clean_stderr(self):
        good = b"compdef: function\ncompadd: builtin\n"
        for code, out, err in ((11, good, b""), (0, b"", b""), (0, good, b"compinit: not found\n"),
                               (0, b"compdef: function\n", b"")):
            proc = subprocess.CompletedProcess([], code, out, err)
            with self.subTest(proc=proc), patch.object(subprocess, "run", return_value=proc):
                with self.assertRaises(ValueError):
                    PROBE["completion"](sys.executable)

    def cli(self, *args, code):
        proc = subprocess.run([sys.executable, "-B", "-X", "utf8", SCRIPT, *args],
                              timeout=30, capture_output=True)
        self.assertEqual(proc.returncode, code, proc)
        if code == 2:
            self.assertFalse(proc.stdout)
            self.assertTrue(proc.stderr)
            return
        self.assertFalse(proc.stderr)
        data = json.loads(proc.stdout.decode("utf-8"))
        self.assertFalse(data["ok"])
        self.assertTrue(data["error"])

    def test_missing_binary_and_conflicting_options(self):
        with tempfile.TemporaryDirectory() as root:
            self.cli("--zsh", Path(root) / "缺失 shell", code=1)
        self.cli("--cross-drive", "--zsh", "zsh", code=2)
        self.cli(code=2)

    @unittest.skipUnless(sys.platform.startswith("linux"), "仅 Linux")
    def test_wrong_platform_and_unrelated_program(self):
        self.cli("--cross-drive", code=1)
        self.cli("--zsh", "/bin/true", code=1)


if __name__ == "__main__":
    unittest.main()
