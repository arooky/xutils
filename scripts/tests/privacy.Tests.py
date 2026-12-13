"""检查个人构建路径的定位、脱敏和正式发布阻断。"""
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from channels import privacy


class PrivacyTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.win = self.root / "win-x64/bin"
        self.linux = self.root / "linux-x64/bin"
        self.objects = self.root / "win-x64/materials/encx/relink"
        for folder in (self.win, self.linux, self.objects):
            folder.mkdir(parents=True)

    def test_all_native_products(self):
        (self.win / "test.exe").write_bytes(rb"C:\Users\private-name\build\test.pdb")
        (self.win / "test.dll").write_bytes(rb"D:\Projects\sample\src\test.cpp")
        (self.linux / "test").write_bytes(b"/home/private-name/build/test")
        (self.objects / "main.obj").write_bytes(b"/mnt/e/repos/project/main.cpp")
        (self.objects / "lib.LIB").write_bytes(b"E:/.ci-local/objects/lib.lib")
        (self.objects / "README.zh-CN.md").write_bytes(b"/home/private-name/downloads")
        self.assertEqual(privacy.inspect_payloads(self.root, False), [
            "linux-x64/bin/test", "win-x64/bin/test.dll", "win-x64/bin/test.exe",
            "win-x64/materials/encx/relink/lib.LIB", "win-x64/materials/encx/relink/main.obj",
        ])
        with self.assertRaisesRegex(ValueError, "5 个二进制") as err:
            privacy.inspect_payloads(self.root, True)
        self.assertNotIn("private-name", str(err.exception))
        self.assertNotIn(str(self.root), str(err.exception))

    def test_odd_wide_offset_and_unicode(self):
        for offset in (0, 1):
            for marker in (r"Z:\开发\测试\符号.pdb", "c:/UsErS/中文/文件",
                           r"/HOME/示例/project/main.c", r"D:\工作\.codex\worktrees\源"):
                with self.subTest(marker=marker, offset=offset):
                    data = b"\xff" * offset + marker.encode("utf-16-le")
                    (self.objects / "main.obj").write_bytes(data)
                    with self.assertRaises(ValueError):
                        privacy.inspect_payloads(self.root, True)

    def test_hosted_runners_and_mixed_paths(self):
        hosted = (rb"D:\a\project\project\obj\test.pdb" + b"\0" + rb"C:\Users\runneradmin\AppData\Local\Temp\a.pdb"
                  + b"\0/home/runner/work/_temp/xutils/cli\0/home/runner/.cache/go")
        file = self.win / "sample.dll"
        file.write_bytes(hosted)
        self.assertEqual(privacy.inspect_payloads(self.root, True), [])
        for personal in (b"/home/runner2/work/x", b"/home/runner/Projects/work",
                         rb"C:\Users\runneradmin2\AppData\Local\Temp\a.obj", rb"D:\a\.ci-local\private"):
            with self.subTest(personal=personal):
                file.write_bytes(hosted + b"\0" + personal)
                with self.assertRaises(ValueError):
                    privacy.inspect_payloads(self.root, True)

    def test_pathx_sample_is_narrow(self):
        help_line = r'pathx convert "C:\Users\User\Project" --to wsl   # → /mnt/c/Users/User/Project' + "\n"
        file = self.linux / "pathx"
        file.write_bytes(help_line.encode("utf-16-le"))
        self.assertEqual(privacy.inspect_payloads(self.root, True), [])
        for path in (r"C:\Users\User\Project\tool.pdb", "/mnt/c/Users/User/Project"):
            with self.subTest(path=path):
                file.write_bytes((help_line + path).encode("utf-16-le"))
                with self.assertRaises(ValueError):
                    privacy.inspect_payloads(self.root, True)


if __name__ == "__main__":
    unittest.main()
