"""只在临时目录和模拟远端测试发行，禁止触达真实仓库。"""
from pathlib import Path
import re
import shutil
import sys
import tarfile
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import delivery as d
import publish as pub

p = d.p
VERSION = "2026.12.13"
CFG = d.configuration(VERSION)


class Delivery(unittest.TestCase):
    def test_identity_and_dates(self):
        self.assertEqual(30, len(CFG["descriptions"]))
        self.assertIn(CFG["publisher"], CFG["site_url"])
        for bad in ("2026.02.1", "2026.2.29", "1.2.3", "2026.1.1/.."):
            with self.assertRaises(ValueError):
                d.configuration(bad)

    def test_mixed_origin_cannot_be_signed(self):
        with tempfile.TemporaryDirectory() as folder:
            for platform in p.PLATFORMS:
                d.save(Path(folder) / platform / "versions.json",
                       p.encoded(dict(tools=[dict(sourceCommit="b"*40)])))
            with patch.object(d.subprocess, "check_output", return_value="a"*40), self.assertRaisesRegex(
                    ValueError, "当前提交"):
                d.production_input(Path(folder))

    def test_suite_guides_match_platform_and_packaged_layout(self):
        for rid in p.PLATFORMS:
            with self.subTest(platform=rid):
                guide = d.portable_guide(rid)
                for text in ("30 个命令", "sizex", "encx", "--help", "PATH", "versions.json", "LICENSE", "materials"):
                    self.assertIn(text, guide)
                for internal in ("releaseKind", "candidate", "tagCommit", "whichx"):
                    self.assertNotIn(internal, guide)
                if rid == "win-x64":
                    self.assertIn("DLL", guide)
                    self.assertIn("materials/encx/relink/README.zh-CN.md", guide)
                    self.assertIn("```powershell", guide)
                    self.assertNotIn("Ubuntu", guide)
                else:
                    self.assertIn("执行权限", guide)
                    self.assertIn("```bash", guide)
                    for foreign in ("Windows", "DLL", ".exe", "relink"):
                        self.assertNotIn(foreign, guide)
        with self.assertRaisesRegex(ValueError, "平台"):
            d.portable_guide("unknown")

    def test_review_templates(self):
        with tempfile.TemporaryDirectory() as folder:
            out = Path(folder)
            d.manuals(out, CFG, "A"*40)
            home = (out / "repo/README.md").read_text("utf-8")
            guide = (out / "repo/INSTALL.md").read_text("utf-8")
            self.assertIn("INSTALL.md", home)
            self.assertNotIn("A"*40, home)
            names = re.findall(r"`([a-z0-9]+)`", home.split("## 命令一览")[1])
            self.assertCountEqual(names, d.TOOLS)
            for part in ("scoop install xutils/xutils-all", "sudo apt install xutils-all",
                         "scoop update @apps", "sudo apt install --only-upgrade xutils-all",
                         "scoop uninstall", "sudo apt remove xutils-all", "A"*40, d.linux.apt_source(CFG)):
                self.assertIn(part, guide)
            self.assertNotIn("本地预览", guide)
            self.assertNotIn("历史验收", guide)
            notes = (out / "RELEASE.md").read_text("utf-8")
            for name in pub.assets(VERSION):
                self.assertIn(f"/releases/download/xutils-v{VERSION}/{name}", notes)
            self.assertIn(f"/blob/xutils-v{VERSION}/INSTALL.md", notes)
            site = (out / "site/index.html").read_text("utf-8")
            self.assertIn("/blob/main/INSTALL.md", site)
            self.assertIn("首个公开版本", notes)
            self.assertLess(guide.index("--with-colons"), guide.index("sudo install"))
            self.assertLess(guide.index("gpgv --keyring"), guide.index("sudo install"))
            self.assertIn('[[ "$primary" == ' + repr("A"*40), guide)
            for tool in d.TOOLS:
                self.assertEqual(home.count(f"](tools/{tool}.md)"), 1)
                manual = (out / "repo" / "tools" / (tool + ".md")).read_text("utf-8")
                self.assertNotIn("../../", manual)
                for path in re.findall(r"\]\(([^)]+)\)", manual):
                    self.assertTrue((out / "repo/tools" / path.partition("#")[0]).is_file(), path)
                version = d.ci.source_version(tool)
                for platform in ("windows-x64.zip", "linux-x64.tar.gz"):
                    self.assertEqual(site.count(f"/downloads/{tool}/{version}/{platform}"), 1)
                self.assertIn(CFG["descriptions"][tool], home)
            self.assertEqual(len(list((out / 'repo/schemas').glob('*.json'))), 6)
            for page in (home, guide, notes, site):
                self.assertNotRegex(page, r"@[A-Z]+@|<!-- private:|<!-- (scoop|downloads|apt) -->")

    def test_manuals_block_private_links_and_escaped_paths(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            user = d.ROOT / "docs/user"
            shutil.copytree(d.ci.ROOT / "docs/user/tools", user / "tools")
            page = user / "tools/pathx.md"
            original = page.read_text("utf-8")
            page.write_text(original + "[私仓](../../tools/pathx.md)", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "未公开的链接"):
                d.public_manuals(d.ROOT / "out1")
            page.write_text(original, encoding="utf-8")
            schemas = d.ROOT / "docs/schemas"
            shutil.copytree(d.ci.ROOT / "docs/schemas", schemas)
            for i, bad in enumerate((b'{"description":"C:\\u005cUsers\\u005cdeveloper"}',
                                     b'{"$ref":"https://example.org/external"}',
                                     b'{"password": "secret"}')):
                (schemas / "sizex-output.schema.json").write_bytes(bad)
                with self.assertRaises(ValueError):
                    d.public_manuals(d.ROOT / f"bad-{i}")

    def test_catalog_ignores_private_readme_and_rejects_invalid_metadata(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            config = Path(folder) / "distribution.toml"
            original = (d.ci.ROOT / "distribution.toml").read_text("utf-8")
            config.write_text(original, encoding="utf-8")
            self.assertEqual(d.configuration(VERSION), CFG)
            (d.ROOT / "README.md").write_text("# 换个版式\n| whichx | 不可信版本 | v9.9.9 |", encoding="utf-8")
            self.assertEqual(d.configuration(VERSION), CFG)
            for bad in (original.replace("whichx =", "extra ="),
                        original + '\n[tools.duplicate]\nwhichx = "重复"\n',
                        original.replace('whichx = "', 'whichx = "\\nPackage: wrong')):
                config.write_text(bad, encoding="utf-8")
                with self.assertRaises(ValueError):
                    d.configuration(VERSION)

    def test_updates_require_their_own_notes_and_keep_downloads(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            docs = d.ROOT / "docs/distribution"
            (docs / "updates").mkdir(parents=True)
            shutil.copyfile(d.ci.ROOT / "docs/distribution/release.md.in", docs / "release.md.in")
            with self.assertRaisesRegex(ValueError, "更新说明"):
                d.release_notes(CFG, True)
            update = docs / "updates" / (VERSION + ".md")
            update.write_text("首个公开版本", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "首发"):
                d.release_notes(CFG, True)
            change = "修复了路径含空格时的显示问题。"
            update.write_text(change, encoding="utf-8")
            notes = d.release_notes(CFG, True)
            self.assertIn(change, notes)
            self.assertNotIn("首个公开版本", notes)
            self.assertIn(f"/releases/download/xutils-v{VERSION}/SHA256SUMS", notes)

    def test_guide_does_not_advertise_a_test_key(self):
        guide = d.install_guide(CFG, "https://example.org/test", None)
        self.assertIn("本地预览", guide)
        self.assertIn("https://example.org/test.git", guide)
        self.assertNotIn("sudo install", guide)
        self.assertNotIn("xutils.gpg", guide)
        with self.assertRaisesRegex(ValueError, "指纹"):
            d.install_guide(CFG, "https://example.org/test", "not-a-key")

    def test_reject_preview_before_network(self):
        with patch.object(pub, "api", side_effect=AssertionError("不可联网")):
            with self.assertRaisesRegex(ValueError, "预览件"):
                pub.submit(SimpleNamespace(approved=CFG["repo"]+"@"+VERSION), Path("."),
                           dict(production=False, version=VERSION), CFG, {})

    def test_reject_changed_digest(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "review.json").write_bytes(b"{}")
            with self.assertRaisesRegex(ValueError, "摘要"):
                pub.inspect(root, "a"*64)
            with self.assertRaisesRegex(ValueError, "待发送的内容已变化"):
                pub.checked(root, {"files": {"review.json": "b"*64}}, "review.json")

    def test_previous_bytes_and_no_downgrade(self):
        current = "downloads/whichx/1.2.10/linux-x64.tar.gz"
        old = "downloads/whichx/1.2.9/linux-x64.tar.gz"
        same, other = "a"*64, "b"*64
        self.assertEqual(pub.retained({old: same}, {current: other}), {old: same})
        self.assertEqual(pub.retained({current: same}, {current: same}), {})
        for prev, new in [({current: same}, {current: other}), ({current: same}, {old: other}),
                          ({"../secret": same}, {}), ({"downloads/xutils-all/2026.1.1/windows-x64.zip": same},
                                                      {"downloads/xutils-all/2026.1.1/windows-x64.zip": same})]:
            with self.assertRaises(ValueError):
                pub.retained(prev, new)

    def test_site_has_only_approved_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            d.save(root / "site/index.html", "ok")
            d.save(root / "site/private.txt", "no")
            approved = {"index.html": p.sha(b"ok")}
            old = "downloads/whichx/1.0.0/windows-x64.zip"
            with patch.object(pub, "download", return_value=b"old"):
                pub.pages_tar(root, root / "site.tar", approved, {old:p.sha(b"old")}, "https://example.invalid")
            with tarfile.open(root / "site.tar") as archive:
                self.assertEqual(archive.getnames(), [old, "index.html"])
                self.assertTrue(all(item.isfile() for item in archive))
            with patch.object(pub, "LIMIT", 1), self.assertRaisesRegex(ValueError, "容量"):
                pub.pages_tar(root, root / "bad.tar", approved, {}, "")

    def test_draft_finalize_without_network(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for key in pub.assets(VERSION):
                d.save(root / "assets" / key, key)
            d.save(root / "site/index.html", "ok")
            d.save(root / "repo/README.md", "说明")
            d.save(root / "RELEASE.md", "说明")
            info = dict(version=VERSION, files=d.digests(root), registry_sha256="", fingerprint="B"*40)
            args = SimpleNamespace(action="draft", approved=CFG["repo"]+"@"+VERSION, sha256="1"*64, draft_id=5)
            state, release, calls = {}, {}, []
            def api(repo, endpoint, obj=None, *, method=None, attachment=None):
                calls.append(endpoint)
                if endpoint.startswith("/git/matching-refs/"):
                    return []
                if endpoint == "/releases":
                    release.update(obj, id=5, assets=[], html_url="https://example.invalid")
                    return release
                if endpoint == "/releases/5":
                    if obj:
                        release.update(obj)
                    return release
                if endpoint.startswith("/releases/5/assets?name="):
                    release["assets"].append(dict(id=10+len(release["assets"]), name=endpoint.split("=")[1],
                                                  digest="sha256:"+p.sha(attachment)))
                elif endpoint.startswith("/releases/assets/"):
                    self.assertEqual("DELETE", method)
                    self.assertEqual(pub.TRANSFER, release["assets"].pop()["name"])
                elif endpoint.startswith("/git/ref/tags/"):
                    return {"object": {"type": "commit", "sha": "a"*40}}
                else:
                    self.assertEqual("/actions/workflows/pages.yml/dispatches", endpoint)
            def advance(repo, head, metadata, message):
                if "release-state.json" in metadata:
                    state.update(p.loads(metadata["release-state.json"]))
                return "a"*40
            with (patch("builtins.print"), patch.object(pub, "verify_production"), patch.object(pub, "api", side_effect=api),
                  patch.object(pub, "advance", side_effect=advance), patch.object(pub, "download", return_value=b"ok"),
                  patch.object(pub, "remote", return_value=("a"*40, {}, "", state))):
                site = d.digests(root / "site")
                pub.submit(args, root, info, CFG, site)
                self.assertTrue(release["draft"])
                self.assertEqual(len(release["assets"]), 4)
                with self.assertRaisesRegex(ValueError, "另一批次"):
                    pub.submit(SimpleNamespace(**(vars(args) | {"sha256": "2"*64})), root, info, CFG, site)
                pub.submit(args, root, info, CFG, site)
                self.assertEqual(calls.count("/releases"), 1)
                args.action = "finish"
                pub.submit(args, root, info, CFG, site)
                self.assertFalse(release["draft"])
                self.assertEqual({r["name"] for r in release["assets"]}, pub.assets(VERSION))


if __name__ == "__main__":
    unittest.main()
