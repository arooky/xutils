"""单品完整性、清单同源、许可与原件错误负例。"""
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from channels import windows


@unittest.skipUnless(shutil.which('pwsh'), '需要 PowerShell 执行 Scoop 身份校验')
class ScoopIdentityTests(unittest.TestCase):
    def test_version_check_rejects_other_tool_and_failed_command(self):
        source = (Path(__file__).parent / 'scoop-lifecycle.ps1').as_posix().replace("'", "''")
        # 仅提取隔离子脚本中的纯校验函数，不执行 Scoop 安装或更改环境。
        script = r"""
$ErrorActionPreference = 'Stop'
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile('__SOURCE__', [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Scoop 脚本解析失败' }
$embedded = $ast.FindAll({ param($node)
    $node -is [System.Management.Automation.Language.StringConstantExpressionAst] -and
    $node.Value.Contains('function Assert-InstalledVersion(')
}, $true) | Select-Object -First 1
if (-not $embedded) { throw '未找到 Scoop 隔离子脚本' }
$inner = [System.Management.Automation.Language.Parser]::ParseInput($embedded.Value, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Scoop 子脚本解析失败' }
$function = $inner.Find({ param($node)
    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Assert-InstalledVersion'
}, $true)
if (-not $function) { throw '未找到身份校验函数' }
. ([scriptblock]::Create($function.Extent.Text))
$cases = @(
    @{ output = 'linex 0.7.0'; code = 0 },
    @{ output = "linex 0.7.0`r`n"; code = 0 },
    @{ output = 'envx 0.7.0'; code = 0 },
    @{ output = 'linex 0.7.0-preview'; code = 0 },
    @{ output = 'linex 0.7.0 extra'; code = 0 },
    @{ output = 'LINEX 0.7.0'; code = 0 },
    @{ output = 'linex 0.7.0'; code = 1 }
)
$accepted = foreach ($case in $cases) {
    try { Assert-InstalledVersion linex 0.7.0 $case.output $case.code; $true }
    catch { $false }
}
ConvertTo-Json -InputObject @($accepted) -Compress
""".replace('__SOURCE__', source)
        result = subprocess.run(['pwsh', '-NoProfile', '-NonInteractive', '-Command', script],
                                capture_output=True, encoding='utf-8-sig', timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads(result.stdout), [True, True, False, False, False, False, False])


class ChannelTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.payload = Path(temp.name) / "input"
        self.out = Path(temp.name) / "output"
        self.config = dict(repo="arooky/xutils",
                           license="MIT", suite_version="2026.12.13", descriptions={"pathx": "整理路径"})
        (self.payload / "bin").mkdir(parents=True)
        (self.payload / "LICENSE").write_text("MIT")
        (self.payload / "bin/pathx.exe").write_bytes(b"test")
        self.folder = self.payload / "materials/pathx"
        (self.folder / "licenses").mkdir(parents=True)
        (self.folder / "licenses/source.txt").write_bytes(b"license")
        (self.folder / "third-party.json").write_text(json.dumps(
            [dict(file="licenses/source.txt", sha256=hashlib.sha256(b"license").hexdigest())]))
        (self.folder / "dependencies.json").write_bytes(b"{}")
        self.item = dict(tool="pathx", version="0.8.6", path="bin/pathx.exe",
                         sourceCommit="1"*40, sha256=hashlib.sha256(b"test").hexdigest())
        self.index = dict(platform="win-x64", tools=[self.item])

    def generate(self, bucket=None):
        (self.payload / "versions.json").write_text(json.dumps(self.index))
        windows.generate(self.payload, self.out, self.config, bucket)

    def test_manifests(self):
        self.generate()
        bucket = self.out / "bucket"
        package = self.out / "assets/pathx-0.8.6-windows-x64.zip"
        sha = hashlib.sha256(package.read_bytes()).hexdigest()
        base = "https://github.com/arooky/scoop-xutils/releases/download/xutils-v2026.12.13/"
        url = base + package.name
        with zipfile.ZipFile(package) as z:
            self.assertEqual([n for n in z.namelist() if n.startswith("bin/")], ["bin/pathx.exe"])
            self.assertNotIn(b"git --version", z.read("README.zh-CN.md"))
            self.assertNotIn(b"VC", z.read("README.zh-CN.md"))
            self.assertNotIn(b"DLL", z.read("README.zh-CN.md"))
            self.assertEqual(z.read("materials/pathx/licenses/source.txt"), b"license")
            self.assertEqual(json.loads(z.read("versions.json")), self.index)
        manifest = json.loads((bucket / "pathx.json").read_bytes())
        self.assertEqual(manifest["architecture"], {"64bit": dict(url=url, hash=sha)})
        self.assertEqual(manifest["bin"], "bin\\pathx.exe")
        suite = json.loads((bucket / "xutils-all.json").read_bytes())
        self.assertEqual(suite["depends"], ["xutils/pathx"])
        self.assertNotIn("bin", suite)
        meta = self.out / "assets/xutils-all-2026.12.13-windows-x64.zip"
        self.assertEqual(suite["architecture"]["64bit"], dict(
            url=base + meta.name, hash=hashlib.sha256(meta.read_bytes()).hexdigest()))
        with zipfile.ZipFile(meta) as z:
            self.assertEqual(sorted(z.namelist()), ["LICENSE", "README.zh-CN.md"])
        self.assertNotIn("suggest", manifest)
        self.assertEqual({p.name for p in self.out.iterdir()}, {"assets", "bucket"})

    def test_runtime_suggest_from_imports(self):
        (self.folder / "dependencies.json").write_text(json.dumps(
            {"imports": [{"library": "VCRUNTIME140_1.dll"}]}))
        self.generate()
        manifest = json.loads((self.out / "bucket/pathx.json").read_bytes())
        self.assertEqual(manifest["suggest"], {"vcredist": "extras/vcredist2022"})

    def test_git_tools_identify_runtime_and_local_command(self):
        for name in ("gitrecent", "gitwhy"):
            with self.subTest(tool=name):
                binary = f"bin/{name}.exe"
                (self.payload / binary).write_bytes(b"test")
                self.folder = self.folder.rename(self.payload / "materials" / name)
                row = dict(self.item, tool=name, path=binary)
                files = windows._files(self.payload, row)
                self.assertEqual(files[binary], b"test")
                guide = files["README.zh-CN.md"].decode()
                self.assertRegex(guide, r"(?i)\bgit\b")
                self.assertIn(name, guide)

    def test_add_change_remove_and_keep_version(self):
        self.generate()
        first = self.out / "bucket"
        self.out = self.out.parent / "next"
        self.config["suite_version"] = "2026.12.20"
        shutil.copytree(self.folder, self.payload / "materials/testx")
        shutil.copyfile(self.payload / "bin/pathx.exe", self.payload / "bin/testx.exe")
        self.config["descriptions"]["testx"] = "新增"
        self.index["tools"].append(dict(self.item, tool="testx", path="bin/testx.exe"))
        for item in self.index["tools"]:
            item["sourceCommit"] = "2" * 40
        self.generate(first)
        second = self.out / "bucket"
        self.assertEqual((second / "pathx.json").read_bytes(), (first / "pathx.json").read_bytes())
        self.assertEqual({p.name for p in (self.out / "assets").iterdir()},
                         {"testx-0.8.6-windows-x64.zip", "xutils-all-2026.12.20-windows-x64.zip"})
        self.assertEqual(json.loads((second / "xutils-all.json").read_bytes())["depends"],
                         ["xutils/pathx", "xutils/testx"])

        self.out = self.out.parent / "third"
        self.config["suite_version"] = "2026.12.23"
        self.index["tools"].pop()
        del self.config["descriptions"]["testx"]
        (self.payload / "bin/testx.exe").unlink()
        self.item["version"] = "0.8.7"
        self.generate(second)
        self.assertEqual({p.name for p in (self.out / "bucket").iterdir()}, {"pathx.json", "xutils-all.json"})
        self.assertTrue((self.out / "assets/pathx-0.8.7-windows-x64.zip").is_file())
        self.assertEqual(json.loads((self.out / "bucket/xutils-all.json").read_bytes())["depends"],
                         ["xutils/pathx"])

    def test_repeat_and_downgrade(self):
        self.generate()
        old = self.out / "bucket"
        self.out = self.out.parent / "again"
        self.generate(old)
        self.assertFalse((self.out / "assets").exists())
        for path in old.iterdir():
            self.assertEqual(path.read_bytes(), (self.out / "bucket" / path.name).read_bytes())
        self.item["version"] = "0.8.5"
        self.out = self.out.parent / "older"
        with self.assertRaisesRegex(ValueError, "低于已发布版本"):
            self.generate(old)

    def test_incomplete_bucket(self):
        self.generate()
        first = self.out / "bucket"
        self.config["suite_version"] = "2026.12.20"
        self.item["sourceCommit"] = "2" * 40
        for missing in ("pathx.json", "xutils-all.json"):
            with self.subTest(missing=missing):
                old = first.parent.parent / missing
                shutil.copytree(first, old)
                (old / missing).unlink()
                self.out = old / "new"
                with self.assertRaisesRegex(ValueError, "清单"):
                    self.generate(old)
                self.assertFalse(self.out.exists())

    def test_date_downgrade_and_same_date_changes(self):
        self.generate()
        old = self.out / "bucket"
        self.item["version"] = "0.8.7"
        for date in ("2026.12.12", "2026.12.13"):
            with self.subTest(date=date):
                self.config["suite_version"] = date
                self.out = old.parent.parent / date
                with self.assertRaisesRegex(ValueError, "低于已发布版本|相同版本"):
                    self.generate(old)
                self.assertFalse(self.out.exists())

    def test_reject_wrong_bucket_and_tampered_address(self):
        with self.assertRaisesRegex(ValueError, "找不到"):
            self.generate(self.out.parent / "missing")
        self.generate()
        bucket = self.out / "bucket"
        path = bucket / "pathx.json"
        path.write_bytes(path.read_bytes().replace(b"github.com", b"example.invalid"))
        self.out = self.out.parent / "tampered"
        with self.assertRaisesRegex(ValueError, "地址或摘要"):
            self.generate(bucket)

    def test_corrupt_or_private(self):
        for path in ["bin/pathx.exe", "materials/pathx/licenses/source.txt",
                     "materials/pathx/project-source.tar.gz", "materials/pathx/dependencies.json"]:
            with self.subTest(path=path):
                self.out = self.out.parent / Path(path).name
                file = self.payload / path
                original = file.read_bytes() if file.exists() else None
                file.write_bytes(b'{"bundledRuntime":[{"file":"other.dll"}]}')
                with self.assertRaises(ValueError):
                    self.generate()
                if original is None:
                    file.unlink()
                else:
                    file.write_bytes(original)

    def test_encx_layouts(self):
        folder = self.payload / "materials/encx"
        self.folder.rename(folder)
        (self.payload / "bin/pathx.exe").rename(self.payload / "bin/encx.exe")
        row = dict(self.item, tool="encx", path="bin/encx.exe")
        relink = folder / "relink"
        relink.mkdir()
        for name in windows.pkg.RELINK - {"relink/project-source.tar.gz"}:
            (folder / name).write_bytes(b"relink")
        static = windows._files(self.payload, row)
        self.assertIn("materials/encx/relink/charset-debug.lib", static)
        self.assertNotIn("bin/iconv-2.dll", static)
        (relink / "charset-debug.lib").rename(relink / "charset.lib")
        dll = bytearray(96)
        dll[:2] = b"MZ"
        dll[60] = 64
        dll[64:70] = b"PE\0\0\x64\x86"
        dll[87] = 0x20
        (self.payload / "bin/iconv-2.dll").write_bytes(dll)
        licenses = json.loads((folder / "third-party.json").read_bytes())
        licenses[0].update(component="libiconv", version="1.18")
        (folder / "third-party.json").write_text(json.dumps(licenses))
        deps = dict(imports=[dict(library="ICONV-2.dll")], bundledRuntime=[
            dict(file="iconv-2.dll", sha256=hashlib.sha256(dll).hexdigest(), version="1.18")])
        (folder / "dependencies.json").write_text(json.dumps(deps))
        dynamic = windows._files(self.payload, row)
        self.assertIn("materials/encx/relink/charset.lib", dynamic)
        self.assertEqual(dynamic["bin/iconv-2.dll"], dll)
        self.assertIn(b"DLL", dynamic["README.zh-CN.md"])
        (relink / "project-source.tar.gz").write_bytes(b"private")
        with self.assertRaises(ValueError):
            windows._files(self.payload, row)

    def test_payload_catalog_mismatch(self):
        self.config["descriptions"]["testx"] = "另一工具"
        with self.assertRaisesRegex(ValueError, "清单与套件不符"):
            self.generate()

    def test_duplicate_tool(self):
        self.index["tools"].append(dict(self.item))
        with self.assertRaises(ValueError):
            self.generate()

    def test_unsafe_record(self):
        for key, value in (("version", "../1.0.0"), ("tool", "../pathx"), ("tool", "nul")):
            with self.subTest(value=value):
                self.index["tools"] = [dict(self.item, **{key: value})]
                with self.assertRaises(ValueError):
                    self.generate()


if __name__ == "__main__":
    unittest.main()
