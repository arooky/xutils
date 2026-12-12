"""在临时目录用指定的本地程序验证文件清单管道。每一端分别核对退出码。"""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


def program(name):
    path = BIN / (name + (".exe" if os.name == "nt" else ""))
    if not path.is_file():
        raise FileNotFoundError(path)
    return path


class PathPipes(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="xutils-pipes-")
        self.addCleanup(temp.cleanup)
        self.cwd = Path(temp.name)

    def pipeline(self, source, sink, codes=(0, 0)):
        # 将两端诊断分开保存，保留内核管道，不经过文本解码或 Shell 变量。
        with tempfile.TemporaryFile() as errors, subprocess.Popen(
            [program(source[0]), *source[1:]], cwd=self.cwd, stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=errors,
        ) as first:
            try:
                with subprocess.Popen(
                    [program(sink[0]), *sink[1:]], cwd=self.cwd, stdin=first.stdout,
                    stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                ) as last:
                    first.stdout.close()
                    try:
                        data, diagnostic = last.communicate(timeout=20)
                    except subprocess.TimeoutExpired:
                        last.kill()
                        last.communicate()
                        raise
                first.wait(timeout=5)
            finally:
                if first.poll() is None:
                    first.kill()
            errors.seek(0)
            source_error = errors.read()
        self.assertEqual((first.returncode, last.returncode), codes,
                         (source, sink, source_error, diagnostic, data[:500]))
        if not codes[0]:
            self.assertEqual(source_error, b"")
        if not codes[1]:
            self.assertEqual(diagnostic, b"")
        return data

    def entries(self):
        names = ["中文 目录/零.txt", "a b", "-option", "-"]
        if os.name != "nt":
            names += ["前\n后", "前\t后", "前\\后"]
        files = {}
        for i, name in enumerate(names):
            path = self.cwd / name
            path.parent.mkdir(parents=True, exist_ok=True)
            body = bytes([i]) * (i + 1)
            path.write_bytes(body)
            stamp = 1700000000 + i * 4
            os.utime(path, (stamp, stamp))
            files["./-" if name == "-" else str(Path(name))] = body
        return files

    def test_recent_hash(self):
        files = self.entries()
        data = self.pipeline(["recentx", "-0", "."],
                             ["hashx", "hash", "--files0-from", "-", "--json"])
        result = json.loads(data)
        self.assertTrue(result["ok"])
        rows = result["result"]["files"]
        self.assertEqual([r["path"] for r in rows], list(reversed(files)))
        for row in rows:
            self.assertTrue(row["ok"])
            self.assertEqual(row["hash"], hashlib.sha256(files[row["path"]]).hexdigest())

    def test_recent_sizes(self):
        files = self.entries()
        data = self.pipeline(["recentx", "--top", "3", "--zero", "."],
                             ["sizex", "--read0", "--json", "-"])
        result = json.loads(data)
        self.assertTrue(result["ok"])
        rows = result["result"]["paths"]
        self.assertEqual([(r["path"], r["bytes"]) for r in rows],
                         [(p, len(files[p])) for p in list(reversed(files))[:3]])

    def test_empty_normalize(self):
        names = ["中文 目录/零.txt", "带 空格.txt"]
        if os.name != "nt":
            names.append("第一行\n第二行")
        for name in names:
            path = self.cwd / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.touch()
        (self.cwd / "非空").write_bytes(b"abc")
        (self.cwd / "空目录").mkdir()
        data = self.pipeline(["emptyx", "--kind", "file", "-0", "."],
                             ["pathx", "normalize", "--read0", "-0", "-"])
        expected = b"".join(p.encode("utf-8") + b"\0" for p in sorted(map(str, map(Path, names))))
        self.assertEqual(data, expected)

    def test_empty_dash_hash(self):
        (self.cwd / "-").touch()
        data = self.pipeline(["emptyx", "--kind", "file", "--zero", "."],
                             ["hashx", "hash", "--files0-from", "-", "--json"])
        rows = json.loads(data)["result"]["files"]
        self.assertEqual([(r["path"], r["hash"]) for r in rows],
                         [("./-", hashlib.sha256(b"").hexdigest())])

    def test_no_results(self):
        for source in (["recentx", "-0", "."], ["emptyx", "--kind", "file", "-0", "."]):
            with self.subTest(source=source):
                data = self.pipeline(source, ["sizex", "--read0", "--json", "-"])
                self.assertEqual(json.loads(data)["result"]["paths"], [])
                rejected = self.pipeline(source, ["hashx", "hash", "--files0-from", "-", "--json"], (0, 3))
                error = json.loads(rejected)
                self.assertEqual(error["error"]["code"], "invalid_input")
                self.assertIsNone(error["result"])

    def test_source_failure_not_hidden(self):
        for tool in ("recentx", "emptyx"):
            with self.subTest(tool=tool):
                data = self.pipeline([tool, "-0", "不存在"], ["sizex", "--read0", "--json", "-"], (4, 0))
                self.assertEqual(json.loads(data)["result"]["paths"], [])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, required=True, help="含五个可信可执行文件的目录")
    BIN = parser.parse_args().bin.resolve(strict=True)
    for tool in ("recentx", "emptyx", "sizex", "pathx", "hashx"):
        print(tool, hashlib.sha256(program(tool).read_bytes()).hexdigest(), flush=True)
    unittest.main(argv=[__file__], verbosity=2)
