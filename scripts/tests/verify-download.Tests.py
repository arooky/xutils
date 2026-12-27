"""用临时套件覆盖摘要、平台检查和实跑边界。"""
import io
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import delivery as d

p = d.p


def fixture(root, *, linux_version="1.2.3", commit="a"*40, change=None):
    for rid in p.PLATFORMS:
        data = b"example"
        name = "bin/example" + (".exe" if rid == "win-x64" else "")
        row = dict(tool="example", version=linux_version if rid == "linux-x64" else "1.2.3",
                   sourceCommit=commit, path=name, sha256=p.sha(data))
        d.save(root / rid / name, data)
        d.save(root / rid / "LICENSE", (d.ROOT / "LICENSE").read_bytes())
        d.save(root / rid / "README.zh-CN.md", d.portable_guide(rid))
        license_data = b"example license"
        d.save(root / rid / "materials/example/licenses/example.txt", license_data)
        d.save(root / rid / "materials/example/third-party.json", p.encoded([
            dict(file="licenses/example.txt", sha256=p.sha(license_data),
                 component="example", version="1", source="https://example.org")]))
        d.save(root / rid / "versions.json", p.encoded(dict(platform=rid, tools=[row])))
        d.save(root / rid / "materials/example/dependencies.json", p.encoded(dict(symbolVersions=[])))
    if change:
        change(root)
    d.suite(root, root / "release", "2026.12.27")
    sums = d.checksums(root / "release").encode()
    d.save(root / "release/SHA256SUMS", sums)
    return p.sha(sums)


class DownloadTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.out = self.root / "release"

    def test_native_only(self):
        digest = fixture(self.root)
        for rid in sorted(p.PLATFORMS):
            with patch.object(p, "current_platform", return_value=rid), patch.object(d.verify, "probe") as probe:
                info = d.verify.verify(self.out, digest, smoke=True, expected_commit="a"*40)
                self.assertEqual(info["commit"], "a"*40)
                probe.assert_called_once()
                self.assertEqual(probe.call_args.args[0].name, rid)

    def test_bad_pin_missing_tool_and_wrong_commit(self):
        digest = fixture(self.root)
        with patch.object(d.verify, "probe") as probe:
            with self.assertRaisesRegex(ValueError, "SHA256SUMS"):
                d.verify.verify(self.out, "f"*64, smoke=True)
            with self.assertRaisesRegex(ValueError, "指定提交"):
                d.verify.verify(self.out, digest, expected_commit="b"*40, smoke=True)
            with self.assertRaisesRegex(ValueError, "完整覆盖"):
                d.check(self.out, digest)
            next(self.out.glob("*.zip")).write_bytes(b"corrupt")
            with self.assertRaisesRegex(ValueError, "摘要"):
                d.verify.verify(self.out, digest, smoke=True)
            probe.assert_not_called()

    def test_missing_or_extra_material_fails_even_with_matching_archive_hash(self):
        for name, data in (("LICENSE", None), ("LICENSE", b"wrong"),
                           ("README.zh-CN.md", None), ("README.zh-CN.md", b"wrong"),
                           ("materials/example/third-party.json", b"[]"),
                           ("materials/example/licenses/example.txt", b"wrong"),
                           ("materials/example/licenses/example.txt", None),
                           ("materials/extra/file.txt", b"extra"), ("extra.bin", b"extra")):
            for rid in p.PLATFORMS:
                def change(root):
                    path = root / rid / name
                    if data is None:
                        path.unlink()
                    else:
                        path.parent.mkdir(parents=True, exist_ok=True)
                        path.write_bytes(data)
                with self.subTest(rid=rid, name=name), tempfile.TemporaryDirectory() as tmp:
                    digest = fixture(Path(tmp), change=change)
                    with patch.object(d.verify, "probe") as probe, self.assertRaises(ValueError):
                        d.verify.verify(Path(tmp) / "release", digest, smoke=True)
                    probe.assert_not_called()

    def test_conflicting_versions_stop_before_smoke(self):
        digest = fixture(self.root, linux_version="2.0.0")
        with patch.object(d.verify, "probe") as probe, self.assertRaisesRegex(ValueError, "双平台"):
            d.verify.verify(self.out, digest, smoke=True)
        probe.assert_not_called()

    def test_unsafe_file_is_not_written(self):
        for names in (["../test"], ["bin/test", "bin/TEST"]):
            data = io.BytesIO()
            with zipfile.ZipFile(data, "w") as archive:
                for name in names:
                    entry = zipfile.ZipInfo(name)
                    entry.create_system = 3
                    entry.external_attr = 0o100644 << 16
                    archive.writestr(entry, b"test")
            with self.assertRaises(ValueError):
                d.verify.unpack(data.getvalue(), "win-x64", self.root / "stage")
            self.assertFalse((self.root / "test").exists())

    def test_zip_structure_and_permissions(self):
        def packed(*, comment=b"", member=b"", extra=b"", system=3, mode=0o100755, name="bin/example.exe"):
            data = io.BytesIO()
            with zipfile.ZipFile(data, "w") as archive:
                archive.comment = comment
                entry = zipfile.ZipInfo(name)
                entry.create_system, entry.external_attr = system, mode << 16
                entry.comment, entry.extra = member, extra
                archive.writestr(entry, b"test")
            return data.getvalue()

        good = packed()
        d.verify.unpack(good, "win-x64", self.root / "good")
        for reason, raw in {
            "prefix": b"extra" + good, "suffix": good + b"extra", "comment": packed(comment=b"note"),
            "member": packed(member=b"note"), "extra": packed(extra=b"\xff\xff\x00\x00"),
            "system": packed(system=0), "exe": packed(mode=0o100644), "data": packed(name="LICENSE"),
        }.items():
            with self.subTest(reason=reason), self.assertRaises(ValueError):
                d.verify.unpack(raw, "win-x64", self.root / reason)

    def test_tar_permissions(self):
        for name, mode in (("bin/example", 0o644), ("bin/example", 0o777), ("LICENSE", 0o755)):
            data = io.BytesIO()
            with tarfile.open(fileobj=data, mode="w:gz") as archive:
                entry = tarfile.TarInfo(name)
                entry.mode, entry.size = mode, 4
                archive.addfile(entry, io.BytesIO(b"test"))
            with self.subTest(name=name, mode=mode), self.assertRaises(ValueError):
                d.verify.unpack(data.getvalue(), "linux-x64", self.root / str(mode))

    def test_modified_program_mismatches_manifest(self):
        fixture(self.root)
        (self.root / "win-x64/bin/example.exe").write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "摘要"):
            d.check_payload(self.root / "win-x64", "win-x64")


if __name__ == "__main__":
    unittest.main()
