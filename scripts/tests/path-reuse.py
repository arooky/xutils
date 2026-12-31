"""核对原始清单与 JSON 的文件名差异，以及 Windows 路径转换中的同名结果。"""

import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


class PathReuse(unittest.TestCase):
    def setUp(self):
        self.cwd = Path(self.enterContext(tempfile.TemporaryDirectory(prefix="xutils-names-")))

    def invoke(self, tool, *args, data=b"", code=0):
        program = BIN / (tool + (".exe" if os.name == "nt" else ""))
        result = subprocess.run([program, *args], cwd=self.cwd, input=data, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, code, (result.args, result.stderr, result.stdout))
        return result.stdout

    def test_windows_spelling(self):
        # 只比较转换前后的字节，不要求挂载盘或文件存在。
        for source, target in [(b"", b""), (b"/mnt/c/", b"C:\\")]:
            with self.subTest(source=source):
                data = source + b"work/a\\b\0" + source + b"work/a/b\0"
                converted = self.invoke("pathx", "convert", "--to", "windows", "--read0", "-0", "-", data=data)
                self.assertEqual(converted, (target + b"work\\a\\b\0") * 2)

    def check_names(self, names):
        (self.cwd / "src").mkdir()
        shown = Path("src") / "x\ufffd.txt"
        for path in names:
            (self.cwd / os.fsdecode(path)).touch()

        empty = json.loads(self.invoke("emptyx", "--kind", "file", "--json", "src"))["result"]
        self.assertEqual(empty["empty_files"], len(names))
        self.assertEqual([Path(item["path"]) for item in empty["items"]], [shown] * len(names))
        raw = self.invoke("emptyx", "--kind", "file", "-0", "src")
        self.assertCountEqual(raw.split(b"\0"), [*names, b""])
        self.assertTrue(raw.endswith(b"\0"))

        for path, content in names.items():
            (self.cwd / os.fsdecode(path)).write_bytes(content)
        recent = json.loads(self.invoke("recentx", "--json", "src"))["result"]["files"]
        self.assertEqual([Path(item["path"]) for item in recent], [shown] * len(names))
        raw = self.invoke("recentx", "-0", "src")
        self.assertTrue(raw.endswith(b"\0"))
        ordered = raw[:-1].split(b"\0")
        self.assertCountEqual(ordered, names.keys())

        sizes = json.loads(self.invoke("sizex", "--read0", "--json", "-", data=raw))["result"]["paths"]
        self.assertEqual([(Path(item["path"]), item["bytes"]) for item in sizes],
                         [(shown, len(names[path])) for path in ordered])
        files = json.loads(self.invoke("encx", "--json", "src"))["result"]["files"]
        self.assertCountEqual([(Path(item["path"]), item["size"]) for item in files],
                              [(shown, len(content)) for content in names.values()])
        return raw

    def test_literal_replacement_character(self):
        valid = self.check_names({str(Path("src") / "x\ufffd.txt").encode(): b"a\n"})
        files = json.loads(self.invoke("encx", "--files0-from", "-", "--json", data=valid))["result"]["files"]
        self.assertEqual([item["size"] for item in files], [2])
        if os.name == "nt":
            bad = valid + b"src\\x\xff.txt\0"
            rejected = json.loads(self.invoke("sizex", "--read0", "--json", "-", data=bad, code=3))
            self.assertEqual(rejected["error"]["code"], "invalid_input")
            self.assertIsNone(rejected["result"])

    @unittest.skipUnless(sys.platform.startswith("linux"), "仅 Linux 构造非 UTF-8 目录项")
    def test_distinct_linux_names(self):
        raw = self.check_names({b"src/x\xef\xbf\xbd.txt": b"a\n", b"src/x\xff.txt": b"a\nb\n"})
        rejected = json.loads(self.invoke("encx", "--files0-from", "-", "--json", data=raw, code=3))
        self.assertEqual(rejected["error"]["code"], "invalid_encoding")
        self.assertIsNone(rejected["result"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, required=True, help="含 recentx、emptyx、sizex、encx 和 pathx 的目录")
    BIN = parser.parse_args().bin.resolve(strict=True)
    unittest.main(argv=[__file__], verbosity=2)
