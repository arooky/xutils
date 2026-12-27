"""确认原生程序和重链材料不会泄露本机开发路径。"""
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
        with self.assertRaisesRegex(ValueError, "5 个二进制") as err:
            privacy.inspect_payloads(self.root)
        for name in ("linux-x64/bin/test", "win-x64/bin/test.dll", "win-x64/bin/test.exe",
                     "win-x64/materials/encx/relink/lib.LIB", "win-x64/materials/encx/relink/main.obj"):
            self.assertIn(name, str(err.exception))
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
                        privacy.inspect_payloads(self.root)

    def test_hosted_runners_and_mixed_paths(self):
        normal = b"/usr/lib/ssl\0/__w/1/s/src/runtime/src/native\0test.pdb\0"
        file = self.win / "sample.dll"
        file.write_bytes(normal)
        privacy.inspect_payloads(self.root)
        for personal in (rb"D:\a\project\project\obj\test.pdb", rb"C:\Users\runneradmin\AppData\Local\Temp\a.pdb",
                         b"/home/runner/work/_temp/xutils/cli", b"/home/runner/.cache/go",
                         b"/home/runner2/work/x", b"/home/runner/Projects/work",
                         rb"C:\Users\runneradmin2\AppData\Local\Temp\a.obj", rb"D:\a\.ci-local\private"):
            with self.subTest(personal=personal):
                file.write_bytes(normal + personal)
                with self.assertRaises(ValueError):
                    privacy.inspect_payloads(self.root)

    def test_pathx_sample_is_narrow(self):
        help_line = r'pathx convert "C:\Users\User\Project" --to wsl   # → /mnt/c/Users/User/Project' + "\n"
        file = self.linux / "pathx"
        file.write_bytes(help_line.encode("utf-16-le"))
        privacy.inspect_payloads(self.root)
        for path in (r"C:\Users\User\Project\tool.pdb", "/mnt/c/Users/User/Project"):
            with self.subTest(path=path):
                file.write_bytes((help_line + path).encode("utf-16-le"))
                with self.assertRaises(ValueError):
                    privacy.inspect_payloads(self.root)

    def test_absolute_sources_and_candidate_directories_without_debug_suffixes(self):
        for path in (r"D:\a\xutils\xutils\xutils-cpp\apps\encx\main.cpp",
                     r"D:\a\xutils\xutils\scripts\ci.py",
                     r"D:\a\_temp\xutils-build\history-proctree\xutils-cpp\libs\foo.h",
                     r"D:\a\_temp\xutils-vcpkg\ports\libiconv\portfile.cmake",
                     r"Q:\开发 目录\xutils-dotnet\src\Whichx\Program.cs",
                     r"\\host\workspace\xutils-go\cmd\driftx\main.go",
                     "/tmp/work/xutils-cpp/apps/hashx/main.cpp",
                     "/tmp/xutils-build/cpp/apps/proctree/main.cpp"):
            for data in (path.encode(), b"\0" + path.encode("utf-16-le")):
                with self.subTest(path=path, length=len(data)), self.assertRaisesRegex(ValueError, "tool.exe"):
                    privacy.check_binary(data, "tool.exe")

    def test_mapped_and_upstream_paths_are_not_workspace_sources(self):
        # Driftx 符号表中 \x2f 是其后 47 字节标识符的长度。
        for data in (b"\0\x2fgithub.com/xutils/xutils-go/internal/driftx/cli\0",
                     b"https://github.com/xutils/xutils-go/internal/driftx/cli",
                     b"/__w/1/s/src/runtime/src/native/libs/System.Security.Cryptography.Native",
                     b"./src/xutils-cpp/apps/encx/main.cpp", rb".\out\build\xutils-cpp\libs\foo.h",
                     rb".\deps\libiconv\lib\iconv.c", b"/usr/lib/x86_64-linux-gnu/ossl-modules"):
            with self.subTest(data=data):
                privacy.check_binary(data, "tool.exe")

    def test_native_package_before_writing(self):
        rsds = b"RSDS" + bytes(20)
        privacy.check_binary(rsds + b"tool.pdb\0", "tool.exe")
        for path in (rsds + rb"Q:\build\symbols", rsds + rb"\\server\share\symbols",
                     b"NB10" + bytes(12) + b"/build/symbols", rb"Q:\thing.obj",
                     rb"\\server\share\private-name\library.lib", b"/tmp/local/build-linux/main.cpp",
                     b"/tmp/local/build-linux/vcpkg_installed/x64-linux/lib/engines-3",
                     b"/opt/cmake/vcpkg_installed/x64-linux/lib/ossl-modules"):
            with self.subTest(path=path):
                with self.assertRaisesRegex(ValueError, "tool.exe") as err:
                    privacy.check_binary(path, r"C:\Users\private-name\tool.exe")
                self.assertNotIn("private-name", str(err.exception))


if __name__ == "__main__":
    unittest.main()
