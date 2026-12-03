"""源码 bundle 的真实 Git 正反例；只操作自建临时仓库。"""

import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "source-backup.py"


class BackupTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="xutils-source-backup-")
        self.addCleanup(self.temporary.cleanup)
        self.base = Path(self.temporary.name)
        self.repo = self.base / "source"
        self.repo.mkdir()
        self.git("init", "--initial-branch=master", "--quiet")
        self.git("config", "user.name", "备份测试")
        self.git("config", "user.email", "backup@example.invalid")
        (self.repo / "data").write_text("源码\n", encoding="utf-8")
        self.git("add", "data")
        self.git("commit", "--quiet", "-m", "测试基线")
        self.git("tag", "-a", "demo-v1.0.0", "-m", "附注")
        self.git("tag", "-a", "nested-v1.0.0", "demo-v1.0.0", "-m", "多层附注")
        self.git("tag", "historical-v0.1.0")
        self.git("branch", "private-task")
        self.output = self.base / "中文 空格备份"

    def git(self, *args, repo=None):
        result = subprocess.run(["git", "-C", str(repo or self.repo), *args], capture_output=True)
        self.assertEqual(0, result.returncode, result.stderr)
        return result.stdout.decode().strip()

    def cli(self, *args, expected=0, script=SCRIPT, cwd=None):
        result = subprocess.run([sys.executable, "-I", str(script), *map(str, args)], cwd=cwd, capture_output=True)
        self.assertEqual(expected, result.returncode, result.stderr)
        if expected == 0:
            self.assertTrue(json.loads(result.stdout)["verified"])
            self.assertEqual(b"", result.stderr)
        else:
            self.assertEqual(b"", result.stdout)
        return result

    def create(self):
        self.cli("create", "--repo", self.repo, "--output", self.output)

    def rewrite(self, change):
        path = self.output / "源码清单.json"
        value = json.loads(path.read_text(encoding="utf-8"))
        change(value)
        path.write_text(json.dumps(value), encoding="utf-8")

    def test_portable_refs_and_tag_identity(self):
        self.create()
        manifest = json.loads((self.output / "源码清单.json").read_text(encoding="utf-8"))
        self.assertEqual({"refs/heads/master", "refs/tags/demo-v1.0.0", "refs/tags/historical-v0.1.0", "refs/tags/nested-v1.0.0"}, {x["ref"] for x in manifest["refs"]})
        nested = next(x for x in manifest["refs"] if x["ref"] == "refs/tags/nested-v1.0.0")
        self.assertEqual("commit", nested["peeledType"])
        self.assertEqual(manifest["masterCommit"], nested["peeled"])
        annotated = next(x for x in manifest["refs"] if x["ref"] == "refs/tags/demo-v1.0.0")
        self.assertEqual("tag", annotated["type"])
        self.assertNotEqual(annotated["object"], annotated["peeled"])
        independent = self.base / "consumer"
        independent.mkdir()
        shutil.copyfile(SCRIPT, independent / "source-backup.py")
        def writable_retry(function, path, error):
            os.chmod(path, stat.S_IWRITE)
            function(path)
        shutil.rmtree(self.repo, onerror=writable_retry)
        self.cli("verify", "--backup", self.output, script=independent / "source-backup.py", cwd=independent)
        restored = independent / "restored"
        result = subprocess.run(["git", "clone", "--quiet", "--branch", "master", str(self.output / "source.bundle"), str(restored)], capture_output=True)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(annotated["object"], self.git("rev-parse", "refs/tags/demo-v1.0.0", repo=restored))
        self.assertEqual(annotated["peeled"], self.git("rev-parse", "refs/tags/demo-v1.0.0^{}", repo=restored))
        self.assertFalse((restored / ".git/xutils-workflow").exists())
        self.assertFalse((restored / ".git/objects/info/alternates").exists())

    def test_manifest_identity_and_integrity_rejections(self):
        changes = {
            "master": lambda m: m.update(masterCommit="0" * 40),
            "object": lambda m: m["refs"][1].update(object="0" * 40),
            "peeled": lambda m: m["refs"][1].update(peeled="0" * 40),
            "type": lambda m: m["refs"][1].update(type="commit"),
            "missing-ref": lambda m: m["refs"].pop(),
            "extra-ref": lambda m: m["refs"].append({**m["refs"][-1], "ref": "refs/tags/unlisted"}),
            "duplicate-ref": lambda m: m["refs"].append(m["refs"][-1]),
            "private-ref": lambda m: m["refs"][-1].update(ref="refs/heads/private-task"),
            "hash": lambda m: m["bundle"].update(sha256="0" * 64),
            "file": lambda m: m["bundle"].update(file="../elsewhere"),
            "size": lambda m: m["bundle"].update(bytes=True),
            "format": lambda m: m.update(format="unknown"),
        }
        self.create()
        original = (self.output / "源码清单.json").read_bytes()
        for name, change in changes.items():
            with self.subTest(name=name):
                (self.output / "源码清单.json").write_bytes(original)
                self.rewrite(change)
                self.cli("verify", "--backup", self.output, expected=1)

    def test_bundle_tamper_missing_and_extra(self):
        self.create()
        bundle = self.output / "source.bundle"
        original = bundle.read_bytes()
        bundle.write_bytes(original[:-1] + bytes([original[-1] ^ 1]))
        self.cli("verify", "--backup", self.output, expected=1)
        bundle.unlink()
        self.cli("verify", "--backup", self.output, expected=1)
        bundle.write_bytes(original)
        (self.output / "extra").write_text("额外")
        self.cli("verify", "--backup", self.output, expected=1)

    def test_no_overwrite_and_usage(self):
        self.output.mkdir()
        (self.output / "keep").write_bytes(b"user-data")
        self.cli("create", "--repo", self.repo, "--output", self.output, expected=1)
        self.assertEqual(b"user-data", (self.output / "keep").read_bytes())
        self.cli("create", expected=2)
        result = subprocess.run([sys.executable, str(SCRIPT), "--help"], capture_output=True)
        self.assertEqual(0, result.returncode)
        self.assertIn(b"verify --backup", result.stdout)

    def test_link_source_and_bundle_rejected(self):
        self.create()
        bundle = self.output / "source.bundle"
        os.link(bundle, self.output / "alias")
        (self.output / "alias").unlink()
        outside = self.base / "outside.bundle"
        os.link(bundle, outside)
        self.cli("verify", "--backup", self.output, expected=1)
        outside.unlink()
        link = self.base / "linked"
        if os.name == "nt":
            result = subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(self.repo)], capture_output=True)
            self.assertEqual(0, result.returncode)
        else:
            link.symlink_to(self.repo, target_is_directory=True)
        try:
            self.cli("create", "--repo", link, "--output", self.base / "new", expected=1)
        finally:
            link.rmdir() if os.name == "nt" else link.unlink()

    def test_valid_bundle_with_extra_ref_rejected_even_with_updated_hash(self):
        self.create()
        bundle = self.output / "source.bundle"
        self.git("bundle", "create", str(bundle), "--all")  # 故意污染的测试输入。
        self.rewrite(lambda m: m["bundle"].update(bytes=bundle.stat().st_size, sha256=hashlib.sha256(bundle.read_bytes()).hexdigest()))
        self.cli("verify", "--backup", self.output, expected=1)


if __name__ == "__main__":
    unittest.main()
