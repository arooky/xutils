"""证据归档独立黑盒回归；只操作本测试创建的临时文件。"""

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
import zipfile

SCRIPT = Path(__file__).resolve().parents[1] / "export-evidence.py"


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="xutils-evidence-test-")
        self.addCleanup(self.temporary.cleanup)
        self.base = Path(self.temporary.name)
        self.root = self.base / "source"
        self.root.mkdir()
        (self.root / "result.log").write_bytes("通过：真实样本\r\n".encode())
        self.plan = {"scope": "F14 文档检查有限证据", "boundaries": ["未重跑产品测试"], "files": [
            {"source": "result.log", "name": "F14/检查.log", "sourceCommit": "a" * 40,
             "platform": "win-x64", "finding": "F14", "description": "门禁原始输出"}]}
        self.selection = self.base / "selection.json"
        self.output = self.base / "sample.zip"

    def run_cli(self, *args, script=SCRIPT, expected=0, cwd=None):
        result = subprocess.run([sys.executable, str(script), *map(str, args)], cwd=cwd,
                                capture_output=True, text=True, encoding="utf-8")
        self.assertEqual(expected, result.returncode, result.stderr)
        if expected == 0:
            self.assertEqual({"verified": True, "files": 1}, json.loads(result.stdout))
            self.assertEqual("", result.stderr)
        else:
            self.assertEqual("", result.stdout)
        return result

    def create(self, expected=0, extra=()):
        self.selection.write_text(json.dumps(self.plan, ensure_ascii=False), encoding="utf-8")
        return self.run_cli("export", "--root", self.root, "--selection", self.selection,
                            "--output", self.output, *extra, expected=expected)

    def rewrite(self, change):
        with zipfile.ZipFile(self.output) as archive:
            items = [(info, archive.read(info)) for info in archive.infolist()]
        with zipfile.ZipFile(self.output, "w") as archive:
            for name, data in change(items):
                archive.writestr(name, data)

    def test_portable_and_original_bytes(self):
        original = (self.root / "result.log").read_bytes()
        self.create()
        with zipfile.ZipFile(self.output) as archive:
            index = json.loads(archive.read("证据索引.json"))
            self.assertEqual(original, archive.read("F14/检查.log"))
            self.assertEqual(hashlib.sha256(original).hexdigest(), index["files"][0]["sha256"])
            self.assertEqual("result.log", index["files"][0]["source"])
            self.assertEqual(self.plan["boundaries"], index["boundaries"])
        independent = self.base / "consumer"
        independent.mkdir()
        shutil.copy2(SCRIPT, independent / "verify.py")
        shutil.copy2(self.output, independent / "portable.zip")
        shutil.rmtree(self.root)
        self.selection.unlink()
        self.output.unlink()
        self.run_cli("verify", "portable.zip", script=independent / "verify.py", cwd=independent)

    def test_no_overwrite(self):
        self.output.write_bytes(b"existing-user-data")
        self.create(expected=1)
        self.assertEqual(b"existing-user-data", self.output.read_bytes())

    def test_help_and_usage(self):
        result = subprocess.run([sys.executable, str(SCRIPT), "--help"], capture_output=True)
        self.assertEqual(0, result.returncode)
        self.assertIn(b"--selection", result.stdout)
        self.run_cli("export", expected=2)

    def test_traversal_and_nonportable_paths(self):
        for name in ("../outside", "/absolute", "C:/private", "a/../x", "a\\x", "a//x", "a/./x",
                     ".git/config", "a/.aws/config", "CON.log", "trailing.", "x:stream", "control\nlog"):
            for field in ("source", "name"):
                with self.subTest(name=name, field=field):
                    self.plan["files"][0][field] = name
                    self.create(expected=1)
                    self.assertFalse(self.output.exists())
                    self.plan["files"][0][field] = "result.log" if field == "source" else "F14/检查.log"

    def test_missing_source(self):
        (self.root / "result.log").unlink()
        self.create(expected=1)

    def test_reject_identity_sources_even_renamed(self):
        for name in ("identity.json", "state.json", "claim.json", "some-credentials.txt", ".env"):
            with self.subTest(name=name):
                (self.root / name).write_text("无秘密", encoding="utf-8")
                self.plan["files"][0]["source"] = name
                self.create(expected=1)

    def test_secret_and_private_content(self):
        cases = [b'{"token":"hidden-value"}', b'{"token":{"value":"hidden"}}',
                 b'{"pa\\u0073sword":"hidden"}', b'password=hidden', b'Bearer abcdef',
                 b'-----BEGIN PRIVATE KEY-----', b'ghp_' + b'a' * 36,
                 b'https://name:password@example.test/log',
                 b'cwd=C:\\Users\\private\\work', b'/home/private/work',
                 b'cwd=/custom-volume/private', b'{"api-key":"hidden"}',
                 b'`/custom-volume/private`', b'file:///home/private',
                 b'{"path":"\\u002fhome\\u002fprivate"}',
                 b'\\\\server\\share', b'raw\x00binary', b'\xffinvalid']
        for data in cases:
            with self.subTest(data=data[:20]):
                (self.root / "result.log").write_bytes(data)
                result = self.create(expected=1)
                self.assertNotIn("hidden", result.stderr)
                self.assertFalse(self.output.exists())

    def test_known_runtime_secret_and_no_echo(self):
        secret = "unlabelled-runtime-value-123"
        state = self.base / "private-state.json"
        state.write_text(json.dumps({"tasks": [{"token": secret}]}), encoding="utf-8")
        (self.root / "result.log").write_text("output " + secret, encoding="utf-8")
        result = self.create(expected=1, extra=("--secret-state", state))
        self.assertNotIn(secret, result.stderr)

    def test_metadata_is_checked(self):
        for key, value in (("scope", "password=hidden"), ("boundaries", ["C:/Users/private"]), ("extra", "ignored")):
            with self.subTest(key=key):
                old = self.plan.get(key)
                self.plan[key] = value
                self.create(expected=1)
                if old is None:
                    del self.plan[key]
                else:
                    self.plan[key] = old

    def test_schema_and_conflicts(self):
        for key, value in (("sourceCommit", "abc"), ("platform", "unknown"), ("finding", "F16"),
                           ("description", ""), ("name", "证据索引.json")):
            with self.subTest(key=key):
                old = self.plan["files"][0][key]
                self.plan["files"][0][key] = value
                self.create(expected=1)
                self.plan["files"][0][key] = old
        for name in ("f14/检查.LOG", "F14", "F14/检查.log/child"):
            with self.subTest(name=name):
                self.plan["files"].append({**self.plan["files"][0], "name": name})
                self.create(expected=1)
                self.plan["files"].pop()

    def test_hardlink_source_rejected(self):
        os.link(self.root / "result.log", self.root / "alias.log")
        self.create(expected=1)

    def test_source_size_limit(self):
        with (self.root / "result.log").open("wb") as stream:
            stream.truncate(32 * 1024 * 1024 + 1)
        self.create(expected=1)

    def test_duplicate_json_keys_rejected(self):
        self.create()
        def change(items):
            return [(info, data.replace(b'"format":', b'"format":"xutils-evidence-1", "format":', 1)
                     if info.filename == "证据索引.json" else data) for info, data in items]
        self.rewrite(change)
        self.run_cli("verify", self.output, expected=1)

    def test_link_file_parent_and_root_rejected(self):
        target = self.base / "outside"
        target.mkdir()
        (target / "result.log").write_text("outside", encoding="utf-8")
        # Windows 原生目录 junction 不需要开发者模式，必须实际运行此反例。
        link = self.root / "linked"
        if os.name == "nt":
            result = subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(target)], capture_output=True)
            self.assertEqual(0, result.returncode)
        else:
            link.symlink_to(target, target_is_directory=True)
        try:
            self.plan["files"][0]["source"] = "linked/result.log"
            self.create(expected=1)
            self.selection.write_text(json.dumps({**self.plan, "files": [{**self.plan["files"][0], "source": "result.log"}]}), encoding="utf-8")
            self.run_cli("export", "--root", link, "--selection", self.selection, "--output", self.output, expected=1)
        finally:
            if os.name == "nt":
                link.rmdir()
            else:
                link.unlink()
        self.assertEqual("outside", (target / "result.log").read_text(encoding="utf-8"))

    def test_tamper_missing_extra_and_traversal(self):
        changes = {
            "tamper": lambda items: [(i, b"changed" if i.filename == "F14/检查.log" else data) for i, data in items],
            "missing": lambda items: [(i, data) for i, data in items if i.filename != "F14/检查.log"],
            "extra": lambda items: [*items, ("extra.log", b"extra")],
            "traversal": lambda items: [*items, ("../escape.log", b"outside")],
            "notice": lambda items: [(i, b"wrong" if i.filename == "阅读说明.txt" else data) for i, data in items],
            "duplicate": lambda items: [*items, ("f14/检查.LOG", b"duplicate")],
        }
        for name, change in changes.items():
            with self.subTest(name=name):
                self.create()
                self.rewrite(change)
                self.run_cli("verify", self.output, expected=1)
                self.output.unlink()

    def test_verifier_rejects_forged_metadata_and_sensitive_payload(self):
        for mode in ("bad-hash", "bool-size", "secret", "private", "empty-boundaries", "missing-sourceCommit"):
            with self.subTest(mode=mode):
                self.create()
                def change(items):
                    index = json.loads(next(data for i, data in items if i.filename == "证据索引.json"))
                    record = index["files"][0]
                    payload = next(data for i, data in items if i.filename == record["name"])
                    if mode == "bad-hash":
                        record["sha256"] = "0" * 64
                    elif mode == "bool-size":
                        record["bytes"] = True
                    elif mode == "empty-boundaries":
                        index["boundaries"] = []
                    elif mode == "missing-sourceCommit":
                        del record["sourceCommit"]
                    else:
                        payload = b'{"token":"sensitive"}' if mode == "secret" else b'/home/private'
                        record.update(bytes=len(payload), sha256=hashlib.sha256(payload).hexdigest())
                    return [(i, json.dumps(index, ensure_ascii=False).encode() if i.filename == "证据索引.json" else
                             payload if i.filename == record["name"] else data) for i, data in items]
                self.rewrite(change)
                self.run_cli("verify", self.output, expected=1)
                self.output.unlink()

    def test_verifier_rejects_link_and_oversized_member(self):
        self.create()
        info = zipfile.ZipInfo("linked.log")
        info.create_system = 3
        info.external_attr = (stat.S_IFLNK | 0o777) << 16
        with zipfile.ZipFile(self.output, "a") as archive:
            archive.writestr(info, b"target")
        self.run_cli("verify", self.output, expected=1)
        self.output.unlink()
        self.create()
        with zipfile.ZipFile(self.output, "a", zipfile.ZIP_DEFLATED) as archive:
            archive.writestr("large.log", b"x" * (32 * 1024 * 1024 + 1))
        self.run_cli("verify", self.output, expected=1)

    def test_utf16_and_crlf_preserved(self):
        data = "中文\r\n链接/范围检查；https://example.test/docs\r\n".encode("utf-16")
        (self.root / "result.log").write_bytes(data)
        self.create()
        with zipfile.ZipFile(self.output) as archive:
            self.assertEqual(data, archive.read("F14/检查.log"))

    def maintenance_plan(self):
        self.plan.update(format="xutils-evidence-2", taskIds=["20261203-example"])
        self.plan["files"][0].pop("finding")
        self.plan["files"][0]["taskId"] = "20261203-example"

    def test_maintenance_portable_and_original_bytes(self):
        self.maintenance_plan()
        self.test_portable_and_original_bytes()

    def test_maintenance_identity_rejections(self):
        self.maintenance_plan()
        for field, value in (("taskIds", []), ("taskIds", ["20261203-example"] * 2),
                             ("taskIds", ["bad/id"]), ("taskIds", ["x" * 101]),
                             ("taskIds", [True]), ("taskIds", ["20261203-example", "unused"]),
                             ("format", "xutils-evidence-99")):
            with self.subTest(field=field, value=value):
                original = self.plan[field]
                self.plan[field] = value
                self.create(expected=1)
                self.plan[field] = original
        self.plan["files"][0]["taskId"] = "undeclared"
        self.create(expected=1)
        self.plan["files"][0]["taskId"] = "20261203-example"
        self.plan["files"][0]["finding"] = "F15"
        self.create(expected=1)

    def test_maintenance_verifier_rejects_identity_tampering(self):
        self.maintenance_plan()
        for mode in ("unknown", "duplicate", "invalid", "missing"):
            with self.subTest(mode=mode):
                self.create()
                def change(items):
                    index = json.loads(next(data for i, data in items if i.filename == "证据索引.json"))
                    if mode == "unknown":
                        index["files"][0]["taskId"] = "undeclared"
                    elif mode == "duplicate":
                        index["taskIds"] *= 2
                    elif mode == "invalid":
                        index["taskIds"] = ["../escape"]
                    else:
                        del index["files"][0]["taskId"]
                    return [(i, json.dumps(index, ensure_ascii=False).encode() if i.filename == "证据索引.json" else data)
                            for i, data in items]
                self.rewrite(change)
                self.run_cli("verify", self.output, expected=1)
                self.output.unlink()

    def test_maintenance_retains_path_hash_and_missing_checks(self):
        self.maintenance_plan()
        self.test_tamper_missing_extra_and_traversal()
        self.test_secret_and_private_content()


if __name__ == "__main__":
    unittest.main()
