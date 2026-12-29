"""只在临时目录和模拟远端测试发行，禁止触达真实仓库。"""
from pathlib import Path
import io
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from urllib.parse import unquote, urlsplit
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import delivery as d
import publish as pub

p = d.p
VERSION = "2026.12.13"
CFG = d.configuration(VERSION)


class Delivery(unittest.TestCase):
    def test_identity_and_dates(self):
        self.assertEqual(d.TOOLS, set(CFG["descriptions"]))
        self.assertIn(CFG["publisher"], CFG["site_url"])
        for bad in ("2026.02.1", "2026.2.29", "1.2.3", "2026.1.1/.."):
            with self.assertRaises(ValueError):
                d.configuration(bad)

    def test_relink_recipe_matches_windows_static_build(self):
        # 离线取固定版本的三个端口，不运行 vcpkg、CMake 或端口脚本。
        root = os.environ.get("VCPKG_ROOT")
        if not root:
            self.skipTest("本机未配置 VCPKG_ROOT，无法对照实际端口")
        baseline = d.ci.read(d.ROOT / "xutils-cpp/vcpkg.json")["builtin-baseline"]
        ports = subprocess.run(
            ["git", "-c", "protocol.allow=never", "-C", root, "archive", "--format=zip",
             baseline, "ports/libiconv", "ports/openssl", "ports/cli11"],
            env=dict(os.environ, GIT_NO_LAZY_FETCH="1"), capture_output=True, timeout=15)
        if ports.returncode:
            self.skipTest("本地 vcpkg 缺少固定基线的端口，禁止联网获取")

        def package(directory):
            data = io.BytesIO()
            with zipfile.ZipFile(data, "w") as archive:
                for path in directory.iterdir():
                    archive.writestr(path.name, path.read_bytes())
            return data.getvalue()

        with tempfile.TemporaryDirectory() as folder, patch.object(d.ci, "WIN", True):
            source = Path(folder)
            with zipfile.ZipFile(io.BytesIO(ports.stdout)) as archive:
                archive.extractall(source)
            build = source / "build"
            d.ci.cpp_release_options(source, build, source, "x64-windows-static")
            recipe = build / "release-ports/libiconv"
            script = recipe / "portfile.cmake"
            script.write_bytes(script.read_bytes().replace(b"\n", b"\r\n"))
            with zipfile.ZipFile(io.BytesIO(d.recipe(package(recipe)))) as approved:
                self.assertEqual(approved.read(script.name), script.read_bytes())
            with self.assertRaisesRegex(ValueError, "端口内容"):
                d.recipe(package(source / "ports/libiconv"))
            (recipe / "0003-Add-export.patch").write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "端口内容"):
                d.recipe(package(recipe))

    def check_portable_commands(self, guide, platforms=None):
        for separator, program in re.findall(r"\.([\\/])bin\1([\w.-]+)", guide):
            rid = "win-x64" if program.endswith(".exe") else "linux-x64"
            if rid == "linux-x64":
                self.assertEqual(separator, "/", program)
            self.assertIn(program.removesuffix(".exe"), d.TOOLS)
            if platforms is not None:
                self.assertIn(rid, platforms)

    def test_portable_examples_allow_any_packaged_command(self):
        self.check_portable_commands(r".\bin\whichx.exe --help", ["win-x64"])
        self.check_portable_commands("./bin/ownx 8080", ["linux-x64"])
        self.check_portable_commands("打开 bin 目录，运行 ownx。", ["linux-x64"])
        for bad in ("./bin/not-a-tool", r".\bin\ownx.exe", r".\bin\ownx", "./bin/ownx.exe"):
            with self.subTest(bad=bad), self.assertRaises(AssertionError):
                self.check_portable_commands(bad, ["linux-x64"])

    def test_suite_guides_match_platform_and_packaged_layout(self):
        for rid in p.PLATFORMS:
            with self.subTest(platform=rid):
                guide = d.portable_guide(rid)
                self.check_portable_commands(guide, [rid])
                if rid != "win-x64":
                    self.assertNotIn("materials/encx/relink/", guide)
        with self.assertRaisesRegex(ValueError, "平台"):
            d.portable_guide("unknown")

    def check_local_links(self, root, page):
        source = root / page
        prose = d.markdown_prose(source.read_text("utf-8"))
        for label, link in re.findall(r'\[([^\]\n]*)\]\(([^\s)]+)(?: "[^"]*")?\)', prose):
            url = urlsplit(link)
            if url.scheme in ("http", "https"):
                continue
            self.assertFalse(url.scheme or url.netloc, link)
            target = (source.parent / unquote(url.path)).resolve() if url.path else source
            self.assertTrue(target.is_relative_to(root.resolve()) and target.exists(), (page, link))
            if target.parent in (root / "tools", root / "docs/user/tools") and target.suffix == ".md":
                self.assertIn(target.stem, d.TOOLS)
                names = d.TOOLS.intersection(re.findall(r"[a-zA-Z0-9_]+", label))
                if names:
                    self.assertIn(target.stem, names, (page, label, link))
            if url.fragment:
                if target.is_dir():
                    target = target / "README.md"
                self.assertIn(unquote(url.fragment), d.heading_ids(target.read_text("utf-8")), (page, link))

    def test_whichx_manual_keeps_private_paths_out_of_examples(self):
        manual = Path("docs/user/tools/whichx.md")
        page = (d.ROOT / manual).read_bytes()
        with tempfile.TemporaryDirectory() as tmp, patch.object(d, "ROOT", Path(tmp)):
            path = d.ROOT / manual
            d.save(path, page)
            d.check_public_sources()
            # 行内 JSON 示例也不能豁免盘符、共享目录和个人路径。
            for raw in ('C:/bin;D:/tools', r'\\\\server\\share', '/usr/bin:/home/demo/bin'):
                with self.subTest(raw=raw):
                    path.write_text('示例 `{"path":"' + raw + '"}`', encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "私有路径"):
                        d.check_public_sources()

    def test_home_only_checks_links_that_are_present(self):
        self.check_local_links(d.ROOT, "README.md")
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            d.save(root / "tools/ownx.md", "# 用法\n")
            d.save(root / "tools/sizex.md", "# 统计\n")
            for body in ("运行 `ownx 8080`。", "[查看 ownx 用法](tools/ownx.md#用法)",
                         "[命令手册](https://example.org/wiki)",
                         "```md\n[ownx](tools/absent.md)\n```\n<!-- [ownx](tools/sizex.md) -->"):
                (root / "README.md").write_text(body, encoding="utf-8")
                self.check_local_links(root, "README.md")
            for target in ("tools/sizex.md", "tools/missing.md", "tools/ownx.md#不存在", "../README.md"):
                (root / "README.md").write_text(f"[ownx]({target})", encoding="utf-8")
                with self.subTest(target=target), self.assertRaises(AssertionError):
                    self.check_local_links(root, "README.md")

    def test_source_docs_are_checked_in_place(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            path = d.ROOT / "docs/schemas/tool.json"
            d.save(path, r'{"properties":{"password":{"type":"string"}},"pattern":"\\d\\d:\\d\\d"}')
            d.check_public_sources()
            for bad in (r'{"description":"C\u003a\\Users\\test"}', '{"$ref":"../secret.json"}',
                        '{"password":"example"}', '{"properties":{"password":{"default":"example"}}}'):
                path.write_text(bad, encoding="utf-8")
                with self.subTest(bad=bad), self.assertRaises(ValueError):
                    d.check_public_sources()
            path.write_text('{"type":"object"}', encoding="utf-8")
            d.save(d.ROOT / "docs/user/tools/demo.md", "/home/developer/test")
            with self.assertRaisesRegex(ValueError, "私有路径"):
                d.check_public_sources()

    def test_public_urlx_password_schema(self):
        name = "urlx-output.schema.json"
        original = p.loads((d.ROOT / "docs/schemas" / name).read_bytes())
        mask = original["$defs"]["result"]["properties"]["password"]
        self.assertEqual(mask["enum"], ["", "***"])

        def check(doc, filename=name):
            with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
                d.save(d.ROOT / "docs/schemas" / filename, p.encoded(doc))
                d.check_public_sources()

        with self.subTest(declaration="现行掩码"):
            check(original)
        with self.subTest(declaration="普通敏感字段只声明类型"):
            check({"properties": {"password": {"type": "string"}}}, "other.json")

        # 不能因字段名相同而放行明文，也不能退回可接受任意字符串的类型声明。
        for bad in ({"type": "string"}, dict(mask, enum=["", "***", "plain"]),
                    dict(mask, enum=["", "plain"]), dict(mask, default="***"),
                    dict(mask, examples=["plain"]), dict(mask, description="plain"),
                    dict(mask, extra="plain"), {"$ref": "#/$defs/other"}):
            with self.subTest(field=bad), self.assertRaises(ValueError):
                check({"$defs": {"result": {"properties": {"password": bad}}}})

        # 同样的声明出现在其他文件、层级、数组或敏感键下，也不能复用这条例外。
        for doc, filename in (
                (original, "other.json"),
                ({"properties": {"password": mask}}, name),
                ({"$defs": {"result": [{"properties": {"password": mask}}]}}, name),
                ({"$defs": {"result": {"properties": {"token": mask}}}}, name)):
            with self.subTest(filename=filename, keys=list(doc)), self.assertRaises(ValueError):
                check(doc, filename)

        # 通过当前字段的检查后，仍须检查文档其余部分和递归提取的文本。
        for other in ({"$ref": "../other.json"}, {"description": "/home/developer/test"},
                      {"description": "https://demo:plain@example.org/"}):
            with self.subTest(other=other), self.assertRaises(ValueError):
                check(dict(original, other=other))

    def test_project_pages_and_manual_targets(self):
        for name in ("docs/user/README.md", "docs/user/install.md"):
            self.check_local_links(d.ROOT, name)
        manuals = d.ROOT / "docs/user/tools"
        self.assertEqual({f.stem for f in manuals.glob("*.md")}, d.TOOLS)
        for name in d.TOOLS:
            self.check_local_links(d.ROOT, f"docs/user/tools/{name}.md")
        # 公开仓库直接使用原始手册。页内导航不能指向代码块里的标题。
        with tempfile.TemporaryDirectory() as tmp:
            page = Path(tmp) / "guide.md"
            page.write_text("[跳转](#隐藏)\n```\n## 隐藏\n```\n", encoding="utf-8")
            with self.assertRaises(AssertionError):
                self.check_local_links(Path(tmp), page.name)

    def test_public_documents_have_no_navigation_rows(self):
        paths = [d.ROOT / "README.md", d.ROOT / "CHANGELOG.md", *(d.ROOT / "docs").rglob("*.md")]
        pages = {file.relative_to(d.ROOT).as_posix(): file.read_text("utf-8") for file in paths}
        d.check_navigation(d.render_markdown(pages))

    def test_navigation_checks_rendered_links_not_punctuation_or_link_counts(self):
        raw = {
            "安装": "[Windows](#win) · [Linux](#linux) · [便携包](#portable)",
            "发行": "[查看全部命令](README.md) | [安装与校验](install.md)",
            "手册": "[a][one] ／ **[b](two)**\n\n[one]: a.md",
            "空白": "[甲](a)　[乙](b)",
            "标点": "[甲](a)、[乙](b)",
            "引用": "在[安装指南](a)查看要求，再从[发行页](b)下载。",
            "示例": "`[甲](a) · [乙](b)`\n\n~~~md\n[甲](a) · [乙](b)\n~~~",
            "分行": "- [甲](a)\n- [乙](b)\n\n| 系统 | 包 |\n|---|---|\n|[甲](a)|[乙](b)|",
        }
        pages = d.render_markdown(raw)
        pages["HTML"] = '<a href="a">甲</a><span>&nbsp;&middot;&nbsp;</span><a href="b">乙</a>'
        for key in ("安装", "发行", "手册", "空白", "标点", "HTML"):
            with self.subTest(case=key), self.assertRaisesRegex(ValueError, "成排导航"):
                d.check_navigation({key: pages.pop(key)})
        d.check_navigation(pages)

    def test_repository_apt_sections_match_the_template(self):
        d.sync_apt_docs()
        with tempfile.TemporaryDirectory() as temp, patch.object(d, "ROOT", Path(temp)):
            shutil.copyfile(d.ci.ROOT / "distribution.toml", d.ROOT / "distribution.toml")
            shutil.copytree(d.ci.ROOT / "docs/distribution", d.ROOT / "docs/distribution")
            for page in d.APT_PAGES:
                d.save(d.ROOT / page, "前文\n" + d.APT_START + "\n旧步骤\n" + d.APT_END + "\n后文")
            with self.assertRaisesRegex(ValueError, "sync-apt"):
                d.sync_apt_docs()
            d.sync_apt_docs(write=True)
            d.sync_apt_docs()
            for page in d.APT_PAGES:
                text = (d.ROOT / page).read_text("utf-8")
                self.assertTrue(text.startswith("前文\n") and text.endswith("\n后文"))
                self.assertIn(CFG["site_url"] + "/apt/xutils.sources", text)
                self.assertNotIn("/dev/tty", text)
                self.assertNotIn("旧步骤", text)
            for bad in ("", d.APT_END + d.APT_START, text + d.APT_START):
                with self.assertRaisesRegex(ValueError, "区间"):
                    d.inline_apt(bad, "更新")

    def test_catalog_is_independent_of_readme_and_rejects_invalid_metadata(self):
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

    def test_updates_use_only_their_own_notes(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            docs = d.ROOT / "docs/distribution"
            (docs / "updates").mkdir(parents=True)
            first = docs / "changes.md"
            update = docs / "updates" / (VERSION + ".md")
            for path in (first, update):
                for content in (None, "  \n"):
                    if content is not None:
                        path.write_text(content, encoding="utf-8")
                    with self.subTest(path=path.name, content=content), self.assertRaisesRegex(ValueError, "更新说明"):
                        d.release_notes(CFG, path == update)
            first.write_text("xutils @VERSION@ 发布了。", encoding="utf-8")
            update.write_text(f" xutils\n{VERSION} 发布了。\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "首发"):
                d.release_notes(CFG, True)
            change = "修复了首个公开版本中路径含空格时的显示问题。"
            update.write_text(change, encoding="utf-8")
            self.assertEqual(d.release_notes(CFG, True), change + "\n")

    def test_public_preview_and_source_agree(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            d.manuals(root, CFG)
            source = (d.ROOT / "README.md").read_text("utf-8")
            guide = (d.ROOT / "docs/user/install.md").read_text("utf-8")
            preview = (root / "预览.html").read_text("utf-8")
            home = (root / "site/index.html").read_text("utf-8")
            for text in (source, guide, preview, home):
                self.assertNotIn("/dev/tty", text)
                self.assertNotIn("@APT_GUIDE@", text)
            pages = [source, guide]
            for name in ("home", "install"):
                section = re.search(rf'<section id="{name}">(.*?)</section>', preview, re.S)
                self.assertIsNotNone(section, name)
                pages.append(section[1])
            for text in (*pages, home):
                self.assertIn("scoop bucket add xutils https://github.com/arooky/scoop-xutils.git", text)
                self.assertIn("scoop install xutils/xutils-all", text)
                self.assertIn(CFG["site_url"] + "/apt/xutils.sources", text)
                self.assertIn("sudo apt install xutils-all", text)
            for text in pages:
                self.assertTrue(any(f"scoop install xutils/{tool}" in text for tool in d.TOOLS))
                self.assertTrue(any(f"sudo apt install xutils-{tool}" in text for tool in d.TOOLS))
            self.assertFalse((root / "site/apt").exists())
            self.assertIn("xutils-v" + VERSION, home)
            for asset in (*d.verify.asset_names(VERSION).values(), "SHA256SUMS"):
                self.assertIn(f"/releases/download/xutils-v{VERSION}/{asset}", home)

    def test_missing_apt_sections_are_rejected(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            shutil.copyfile(d.ci.ROOT / "distribution.toml", d.ROOT / "distribution.toml")
            shutil.copytree(d.ci.ROOT / "docs/distribution", d.ROOT / "docs/distribution")
            for page in d.APT_PAGES:
                d.save(d.ROOT / page, "# xutils")
            with self.assertRaisesRegex(ValueError, "区间"):
                d.sync_apt_docs()

    def test_download_page_requires_apt_guide(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            shutil.copyfile(d.ci.ROOT / "distribution.toml", d.ROOT / "distribution.toml")
            shutil.copytree(d.ci.ROOT / "docs/distribution", d.ROOT / "docs/distribution")
            index = d.ROOT / "docs/distribution/index.html.in"
            index.write_text("# xutils", encoding="utf-8")
            for page in d.APT_PAGES:
                d.save(d.ROOT / page, d.APT_START + "\n" + d.APT_END)
            d.sync_apt_docs(write=True)
            with self.assertRaisesRegex(ValueError, "APT 入口不一致"):
                d.manuals(d.ROOT / "review", CFG)
            index.write_text("@APT_GUIDE@", encoding="utf-8")
            d.manuals(d.ROOT / "review", CFG)
            self.assertIn("apt/xutils.sources", (d.ROOT / "review/site/index.html").read_text("utf-8"))


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        self.digest = d.ci.module("tests/verify-download.Tests").fixture(root)
        self.out = root / "release"
        self.release = None
        self.prior = []
        self.assets = {}
        self.tag = None
        self.visibility = "public"
        self.calls = []
        self.target = "a"*40
        mock = patch.object(pub, "api", self.api)
        mock.start()
        self.addCleanup(mock.stop)
        tools = patch.object(d, "TOOLS", {"example"})
        tools.start()
        self.addCleanup(tools.stop)
        cfg = patch.object(d, "configuration", return_value=dict(CFG, suite_version="2026.12.27"))
        cfg.start()
        self.addCleanup(cfg.stop)

    def api(self, repo, endpoint="", obj=None, *, method=None, attachment=None):
        self.calls.append(endpoint)
        self.assertEqual(repo, CFG["repo"])
        if not endpoint:
            return dict(id=CFG["source_id"], owner=dict(id=CFG["owner_id"]),
                        full_name=repo, visibility=self.visibility, fork=False)
        if endpoint.startswith("/git/ref/tags/"):
            if not self.tag:
                raise pub.HTTPError("", 404, "missing", {}, None)
            return dict(object=dict(type="commit", sha=self.tag))
        if endpoint.startswith("/releases?"):
            return self.prior + ([self.release] if self.release else [])
        if endpoint == "/releases":
            self.assertTrue(obj["draft"])
            self.release = dict(obj, id=42)
            return self.release
        if endpoint == "/releases/42/assets?per_page=100":
            return list(self.assets.values())
        if endpoint.startswith("/releases/42/assets?name="):
            name = endpoint.split("=")[1]
            self.assertNotIn(name, self.assets)
            self.assets[name] = dict(name=name, digest="sha256:" + p.sha(attachment), state="uploaded")
            return self.assets[name]
        if endpoint == "/releases/42" and method == "PATCH":
            self.release.update(obj)
            self.tag = obj["target_commitish"]
            return self.release
        self.fail(f"不应访问 {endpoint}")

    def test_draft_resume_finish_without_actions_or_channels(self):
        pub.submit("draft", self.out, self.digest)
        self.assertEqual(self.release["target_commitish"], self.target)
        self.assertEqual(set(self.assets), {x.name for x in self.out.iterdir()})
        self.assets.pop("SHA256SUMS")
        with self.assertRaisesRegex(ValueError, "缺少附件"):
            pub.submit("finish", self.out, self.digest)
        pub.submit("draft", self.out, self.digest)
        pub.submit("finish", self.out, self.digest)
        self.assertEqual(self.tag, self.target)
        pub.submit("finish", self.out, self.digest)
        self.assertEqual(self.calls.count("/releases/42"), 1)

    def test_retry_of_first_release_ignores_later_releases(self):
        pub.submit("draft", self.out, self.digest)
        pub.submit("finish", self.out, self.digest)
        self.prior.append(dict(tag_name="xutils-v2027.1.1", draft=False, prerelease=False))
        pub.submit("finish", self.out, self.digest)
        self.assertEqual(self.calls.count("/releases/42"), 1)

    def test_update_uses_its_own_notes(self):
        self.prior.append(dict(tag_name="xutils-v2026.9.1", draft=False, prerelease=False))
        with patch.object(d, "release_notes", return_value="更新说明") as notes:
            pub.submit("draft", self.out, self.digest)
            notes.assert_called_once_with(dict(CFG, suite_version="2026.12.27"), True)
        self.assertEqual(self.release["body"], "更新说明")

    def test_modified_local_and_private_remote(self):
        with self.assertRaises(ValueError):
            pub.submit("draft", self.out, "c"*64)
        self.assertEqual(self.calls, [])
        self.visibility = "private"
        with self.assertRaisesRegex(ValueError, "公开"):
            pub.submit("draft", self.out, self.digest)
        self.assertIsNone(self.release)

    def test_refuse_changed_tag_notes_or_attachment(self):
        self.tag = "b"*40
        with self.assertRaisesRegex(ValueError, "拒绝移动"):
            pub.submit("draft", self.out, self.digest)
        self.tag = None
        pub.submit("draft", self.out, self.digest)
        with patch.dict(self.release, body="changed"), self.assertRaisesRegex(ValueError, "说明"):
            pub.submit("finish", self.out, self.digest)
        self.assets["SHA256SUMS"]["digest"] = "bad"
        with self.assertRaisesRegex(ValueError, "拒绝覆盖"):
            pub.submit("finish", self.out, self.digest)
        self.assertTrue(self.release["draft"])


if __name__ == "__main__":
    unittest.main()
