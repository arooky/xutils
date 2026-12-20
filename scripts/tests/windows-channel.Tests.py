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
        self.config = dict(site_url="https://example.invalid/xutils", publisher="arooky", repo="arooky/xutils-releases",
                           license="MIT", suite_version="2026.12.13", descriptions={"pathx": "整理路径"})
        (self.payload / "bin").mkdir(parents=True)
        (self.payload / "LICENSE").write_text("MIT")
        (self.payload / "bin/pathx.exe").write_bytes(b"test")
        (self.payload / "bin/other.dll").write_bytes(b"other")
        self.folder = self.payload / "materials/pathx"
        (self.folder / "licenses").mkdir(parents=True)
        (self.folder / "licenses/source.txt").write_bytes(b"license")
        (self.folder / "third-party.json").write_text(json.dumps(
            [dict(file="licenses/source.txt", sha256=hashlib.sha256(b"license").hexdigest())]))
        (self.folder / "dependencies.json").write_bytes(b"{}")
        self.item = dict(tool="pathx", version="0.8.6", executable="bin/pathx.exe",
                         artifactSha256=hashlib.sha256(b"test").hexdigest())
        self.index = dict(format=1, platform="win-x64", tools=[self.item])

    def generate(self):
        (self.payload / "versions.json").write_text(json.dumps(self.index))
        windows.generate(self.payload, self.out, self.config)

    def test_manifests(self):
        self.generate()
        bucket = self.out / "repo/bucket"
        package = self.out / "site/downloads/pathx/0.8.6/windows-x64.zip"
        sha = hashlib.sha256(package.read_bytes()).hexdigest()
        base = "https://github.com/arooky/xutils-releases/releases/download/xutils-v2026.12.13/"
        url = base + "pathx-0.8.6-windows-x64.zip"
        with zipfile.ZipFile(package) as z:
            self.assertEqual([n for n in z.namelist() if n.startswith("bin/")], ["bin/pathx.exe"])
            self.assertNotIn(b"git --version", z.read("README.zh-CN.md"))
            self.assertEqual(z.read("materials/pathx/licenses/source.txt"), b"license")
            self.assertEqual(json.loads(z.read("versions.json")), self.index)
        manifest = json.loads((bucket / "pathx.json").read_bytes())
        self.assertEqual(manifest["architecture"], {"64bit": dict(url=url, hash=sha)})
        self.assertEqual(manifest["bin"], "bin\\pathx.exe")
        suite = json.loads((bucket / "xutils-all.json").read_bytes())
        self.assertEqual(suite["depends"], ["xutils/pathx"])
        self.assertNotIn("bin", suite)
        meta = self.out / "site/downloads/xutils-all/2026.12.13/windows-x64.zip"
        self.assertEqual(suite["architecture"]["64bit"], dict(
            url=base + "xutils-all-2026.12.13-windows-x64.zip", hash=hashlib.sha256(meta.read_bytes()).hexdigest()))
        with zipfile.ZipFile(meta) as z:
            self.assertEqual(sorted(z.namelist()), ["LICENSE", "README.zh-CN.md"])
        yaml = (self.out / "winget/manifests/a/arooky/pathx/0.8.6/arooky.pathx.yaml").read_text("utf8")
        for field in [f'InstallerUrl: "{url}"', f'InstallerSha256: "{sha.upper()}"',
                      "RelativeFilePath: bin\\pathx.exe", "PortableCommandAlias: pathx"]:
            self.assertIn(field, yaml)

    def test_git_tools_identify_runtime_and_local_command(self):
        for name in ("gitrecent", "gitwhy"):
            with self.subTest(tool=name):
                binary = f"bin/{name}.exe"
                (self.payload / binary).write_bytes(b"test")
                self.folder = self.folder.rename(self.payload / "materials" / name)
                row = dict(self.item, tool=name, executable=binary)
                guide = windows._files(self.payload, row)["README.zh-CN.md"].decode()
                self.assertIn("git --version", guide)
                self.assertIn(f".\\bin\\{name}.exe --help", guide)

    def test_asset_url(self):
        url = windows.asset_url(self.config, "pathx", "0.8.6", "linux-x64.tar.gz")
        self.assertEqual(url, "https://github.com/arooky/xutils-releases/releases/download/"
                              "xutils-v2026.12.13/pathx-0.8.6-linux-x64.tar.gz")
        for config, name, version, suffix in [
            (dict(repo="org/../source"), "pathx", "0.8.6", "windows-x64.zip"),
            (dict(source_repo=self.config["repo"]), "pathx", "0.8.6", "windows-x64.zip"),
            (dict(suite_version="latest"), "pathx", "0.8.6", "windows-x64.zip"),
            ({}, "../pathx", "0.8.6", "windows-x64.zip"),
            ({}, "pathx", "0.8.6/other", "linux-x64.tar.gz"),
            ({}, "pathx", "0.8.6", "windows-x64.zip?from=latest"),
        ]:
            with self.subTest(config=config, name=name, version=version, suffix=suffix), self.assertRaises(ValueError):
                windows.asset_url(self.config | config, name, version, suffix)

    def test_corrupt_or_private(self):
        for path in ["bin/pathx.exe", "materials/pathx/licenses/source.txt",
                     "materials/pathx/project-source.tar.gz", "materials/pathx/dependencies.json"]:
            with self.subTest(path=path):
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
        row = dict(self.item, tool="encx", executable="bin/encx.exe")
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
        (relink / "project-source.tar.gz").write_bytes(b"private")
        with self.assertRaises(ValueError):
            windows._files(self.payload, row)

    def test_incomplete_bucket(self):
        self.config["descriptions"]["hashx"] = "哈希"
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
