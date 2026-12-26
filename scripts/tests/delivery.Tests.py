"""只在临时目录和模拟远端测试发行，禁止触达真实仓库。"""
from pathlib import Path
import hashlib
import io
import os
import re
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from urllib.parse import unquote, urlsplit
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import delivery as d
import candidate
import publish as pub

p = d.p
VERSION = "2026.12.13"
CFG = d.configuration(VERSION)


class Delivery(unittest.TestCase):
    def test_prepare_uses_one_directory_and_rechecks_the_candidate_before_signing(self):
        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ, XUTILS_APT_FINGERPRINT="A"*40):
            work = Path(tmp).resolve()
            args = SimpleNamespace(date=VERSION, out=work, sha256="a"*64, run="312", registry_sha256="",
                                   portable=None, production=False)
            portable = work / "candidate" / "portable"
            origin = {"run_id": 312}
            with (patch.object(candidate, "download", return_value=portable) as download,
                  patch.object(candidate, "verify", return_value=origin) as verify,
                  patch.object(d, "unpack", side_effect=ValueError("解包中断")) as unpack,
                  patch.object(d.privacy, "inspect_payloads"), patch.object(d, "production_input"),
                  patch.object(d, "suite"), patch.object(d.windows, "generate"),
                  patch.object(d.linux, "generate"), patch.object(d, "signing") as sign,
                  patch.object(d, "manuals"), patch.object(d, "attachments", return_value=123),
                  patch("builtins.print")):
                with self.assertRaisesRegex(ValueError, "解包中断"):
                    d.assemble(args, prepare=True)
                download.assert_called_once_with(work / "candidate", "312", args.sha256)
                self.assertFalse((work / "preview").exists())
                portable.mkdir(parents=True)
                unpack.side_effect = None
                d.assemble(args, prepare=True)
                verify.assert_called_once_with(portable, "312", args.sha256)
                first = (work / "preview/review.json").read_bytes()
                self.assertFalse(p.loads(first)["production"])
                with self.assertRaisesRegex(ValueError, "已存在"):
                    d.assemble(args, prepare=True)
                self.assertEqual(verify.call_count, 1)
                args.production = True
                verify.side_effect = ValueError("来源不符")
                with self.assertRaisesRegex(ValueError, "来源不符"):
                    d.assemble(args, prepare=True)
                self.assertFalse((work / "stage").exists())
                sign.assert_called_once_with(False)
                verify.side_effect = None
                d.assemble(args, prepare=True)
                verify.assert_called_with(portable, "312", args.sha256)
                self.assertEqual(verify.call_count, 3)
                sign.assert_called_with(True)
                self.assertEqual(p.loads((work / "stage/review.json").read_bytes())["origin"], origin)
                self.assertEqual((work / "preview/review.json").read_bytes(), first)
                self.assertEqual(download.call_count, 1)

    def test_preview_does_not_fetch_and_prepare_rejects_missing_signing_input(self):
        with (tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ),
              patch.object(candidate, "download") as download,
              patch.object(candidate, "verify") as verify, patch.object(pub, "download") as registry,
              patch.object(d, "unpack", side_effect=ValueError("本地输入")) as unpack):
            root = Path(tmp).resolve()
            args = SimpleNamespace(date=VERSION, out=root / "out", sha256="b"*64, run=None, registry_sha256="",
                                   portable=root / "portable", production=False)
            with self.assertRaisesRegex(ValueError, "本地输入"):
                d.assemble(args)
            unpack.assert_called_once()
            args.production, args.run, args.portable = True, "321", None
            with self.assertRaisesRegex(ValueError, "未找到"):
                d.assemble(args, prepare=True)
            download.assert_not_called()
            verify.assert_not_called()
            registry.assert_not_called()

    def test_check_is_offline_and_writes_need_explicit_confirmation(self):
        options = ["publish.py", "--stage", ".", "--sha256", "a"*64]
        approval = ["--approved", CFG["repo"] + "@" + VERSION]
        with (patch.object(pub, "inspect", return_value=(dict(version=VERSION, production=True), CFG, {})),
              patch.object(pub, "api", side_effect=AssertionError("禁止联网")),
              patch.object(sys, "stderr", io.StringIO()), patch("builtins.print")):
            with patch.object(sys, "argv", options + ["check"]):
                pub.main()
            with patch.object(sys, "argv", options + ["draft"]), self.assertRaisesRegex(ValueError, "批准"):
                pub.main()
            for action in ("finish", "channels"):
                with patch.object(sys, "argv", options + approval + [action]), self.assertRaises(SystemExit):
                    pub.main()
            self.assertIn("--release-id", sys.stderr.getvalue())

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
                self.assertIn(d.linux.apt_source(CFG), text)
                self.assertLess(text.index("/dev/tty"), text.index("curl -fsSL"))
                self.assertLess(text.index('[[ "$primary" == "$expected" ]]'), text.index("sudo install"))
                self.assertNotIn("旧步骤", text)
            for bad in ("", d.APT_END + d.APT_START, text + d.APT_START):
                with self.assertRaisesRegex(ValueError, "区间"):
                    d.inline_apt(bad, "更新")

    def test_review_and_site_have_distinct_audiences(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)
            for suffix in ("windows-x64.zip", "linux-x64.tar.gz"):
                d.save(out / "assets" / f"xutils-{VERSION}-{suffix}", b"x" * 1200000)
            d.manuals(out, CFG, None)
            page = (out / "预览.html").read_text("utf-8")
            site = (out / "site/index.html").read_text("utf-8")
            self.assertFalse((out / "repo/README.md").exists())
            self.assertEqual({x[7:] for x in re.findall(r'href="(assets/[^"]+)"', page)}, pub.assets(VERSION))
            self.assertIn('href="site/index.html"', page)
            self.assertNotIn('href="apt/index.html"', site)
            self.assertIn(d.apt_guide(CFG, None), site)
            self.assertIn("(1.2 MB)", site)
            for body in (page, site):
                self.assertNotIn("xutils.gpg", body)
                self.assertNotIn("@APT_GUIDE@", body)
            prefix = f"https://github.com/{CFG['repo']}/releases/download/xutils-v{VERSION}/"
            self.assertEqual({url for url in re.findall(r'href="([^"]+)"', site) if "/releases/download/" in url},
                             {prefix + name for name in pub.assets(VERSION)})
            self.assertNotIn("/downloads/", site)
            self.assertNotIn("xutils.gpg", (out / "site/apt/index.html").read_text("utf-8"))
            self.assertEqual((out / "RELEASE.md").read_text("utf-8"), d.release_notes(CFG, False))

    def test_review_uses_edited_source_pages_and_approved_notes(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            templates = d.ROOT / "docs/distribution"
            shutil.copytree(d.ci.ROOT / "docs/distribution", templates)
            d.save(d.ROOT / "README.md", "# 新标题\n\n使用 `pathx`")
            d.save(d.ROOT / "docs/user/install.md", "# 获取工具\n\n先配置软件源。")
            (templates / "changes.md").write_text("每个工具均可独立安装。", encoding="utf-8")
            notes = "修复从首个公开版本升级时的问题。见 [Scoop 与 APT](@REPO@/blob/xutils-v@VERSION@/docs/user/install.md)。"
            d.save(templates / "updates" / (VERSION + ".md"), notes)
            out = d.ROOT / "review"
            d.manuals(out, CFG, "A"*40, update=True)
            page = (out / "预览.html").read_text("utf-8")
            for term in ("新标题", "获取工具", "Scoop 与 APT"):
                self.assertIn(term, page)
            guide = d.render_markdown({"apt": d.apt_guide(CFG, "A"*40)})["apt"]
            self.assertIn("A"*40, guide)
            for file in ("site/apt/index.html", "site/index.html"):
                self.assertEqual((out / file).read_text("utf-8").count(guide), 1)
            self.assertEqual((out / "RELEASE.md").read_text("utf-8"),
                             notes.replace("@REPO@", "https://github.com/" + CFG["repo"]).replace("@VERSION@", VERSION) + "\n")
            for i, bad in enumerate(("@UNRESOLVED@", r"`C:\Users\developer`")):
                (templates / "changes.md").write_text(bad, encoding="utf-8")
                with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "模板标记|私有路径"):
                    d.manuals(d.ROOT / f"bad-{i}", CFG, None)

    def test_only_suite_archives_enter_release(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for name in pub.assets(VERSION) - {"SHA256SUMS"}:
                d.save(root / "assets" / name, name)
            versions = {name: d.ci.source_version(name) for name in d.TOOLS}
            packages = d.single_files(versions, VERSION)
            self.assertEqual(len(packages), 2 * (len(d.TOOLS) + 1))
            for name, path in packages.items():
                self.assertTrue(name.endswith((".deb", "/windows-x64.zip")))
                d.save(root / path, name)
            extra = root / "assets/pathx.zip"
            d.save(extra, b"bad")
            with self.assertRaisesRegex(ValueError, "附件"):
                d.attachments(root, VERSION, 'A'*40)
            self.assertFalse((root / "site.tar").exists())
            extra.unlink()
            size = d.attachments(root, VERSION, "A"*40)
            self.assertEqual(set(d.digests(root / "assets")), pub.assets(VERSION))
            pub.check_snapshot(root / "site.tar", d.digests(root / "site"), size)
            sums = (root / "assets/SHA256SUMS").read_text("utf-8")
            self.assertEqual({line.split()[1] for line in sums.splitlines()}, pub.assets(VERSION) - {"SHA256SUMS"})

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

    def test_apt_verifies_key_and_signature_before_installing_source(self):
        apt = d.apt_guide(CFG, "A"*40)
        self.assertIn(d.linux.apt_source(CFG), apt)
        install = apt.index("sudo install")
        self.assertLess(apt.index("--with-colons"), install)
        self.assertLess(apt.index("expected=" + repr("A"*40)), apt.index('[[ "$primary" == "$expected" ]]'))
        self.assertLess(apt.index('[[ "$primary" == "$expected" ]]'), install)
        self.assertNotIn("/dev/tty", apt)
        self.assertLess(apt.index("gpgv --keyring"), install)
        self.assertLess(apt.index('[[ ! -e "$target" && ! -L "$target" ]]'), install)
        self.assertIn('sudo ln -T -- "$staged" "$target"', apt)
        self.assertEqual(apt.count('put_new "$tmp/'), 2)
        self.assertNotIn("sudo tee", apt)

    def test_guide_does_not_advertise_a_test_key(self):
        guide = d.apt_guide(CFG, None)
        self.assertNotIn(d.linux.apt_source(CFG), guide)
        self.assertNotIn("xutils.gpg", guide)
        with self.assertRaisesRegex(ValueError, "指纹"):
            d.apt_guide(CFG, "not-a-key")

    def test_signed_site_requires_the_approved_instructions_in_both_pages(self):
        fingerprint = "B" * 40
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            d.manuals(root, CFG, fingerprint)
            index = root / "site/index.html"
            guide = root / "site/apt/index.html"
            original = {file: file.read_bytes() for file in (index, guide)}
            info = dict(version=VERSION, production=True, local_paths=[], fingerprint=fingerprint,
                        origin=dict(repository=CFG["repo"], run_id=1, head_sha="a"*40,
                                    artifacts=dict.fromkeys(p.PLATFORMS)))
            # 保持文件清单和页面一致，单独检验审核内容与正式指纹的绑定。
            rendered = d.render_markdown({"apt": d.apt_guide(CFG, fingerprint)})
            with (patch.object(d, "render_markdown", return_value=rendered),
                  patch.object(pub.subprocess, "check_output", return_value=b"")):
                pub.verify_production(root, dict(info, files=d.digests(root)), fingerprint)
                for file in (index, guide):
                    file.write_bytes(original[file].replace(fingerprint.encode(), b"C"*40))
                    with self.subTest(file=file.name), self.assertRaisesRegex(ValueError, "指纹不匹配"):
                        pub.verify_production(root, dict(info, files=d.digests(root)), fingerprint)
                    file.write_bytes(original[file])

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

    def test_only_the_public_project_is_a_release_target(self):
        target = dict(id=CFG["source_id"], full_name=CFG["repo"], owner=dict(id=CFG["owner_id"]),
                      visibility="public", default_branch="master", fork=False)
        for change in (dict(id=77), dict(fork=True), dict(visibility="private"), dict(full_name="org/elsewhere"),
                       dict(owner=dict(id=0)), dict(default_branch="staging")):
            with patch.object(pub, "api", return_value=target | change) as get, self.assertRaisesRegex(
                    ValueError, "主仓库"):
                pub.remote(CFG)
            get.assert_called_once_with(CFG["repo"])
        rows = [target, {"object": {"sha": "a"*40}}, {"object": {"sha": "b"*40}},
                {"type": "file", "encoding": "base64", "content": "e30="}]
        with patch.object(pub, "api", side_effect=rows):
            self.assertEqual(pub.remote(CFG), ("a"*40, "b"*40, b"{}"))

    def test_public_redirects_have_no_credentials(self):
        req = pub.Request("https://github.com/o/r/releases/download/v1/t.zip",
                          headers={"Authorization": "Bearer synthetic"})
        redirect = pub.PublicAsset().redirect_request
        target = "https://release-assets.githubusercontent.com/a"
        self.assertFalse(redirect(req, None, 302, "found", {}, target).has_header("Authorization"))
        for url in ("https://example.invalid/", target.replace("https:", "http:"), target.replace(".com", ".com.evil")):
            with self.assertRaises(ValueError):
                redirect(req, None, 302, "found", {}, url)
        with self.assertRaises(ValueError):
            redirect(pub.Request("https://github.com/no"), None, 302, "found", {}, target)

    def test_previous_bytes_and_bounded_pool(self):
        name, old = "downloads/tool/1.0.0/windows-x64.zip", pub.POOL + "xutils-t_1.0.0-1_amd64.deb"
        previous = p.encoded(dict(files={name: "a", old: "b"}, fingerprint="f"))
        current = p.encoded(dict(files={name: "a"}, fingerprint="f"))
        info = dict(registry_sha256=p.sha(previous), retained={old: "b"})
        self.assertFalse(pub.check_history(previous, current, info))
        self.assertTrue(pub.check_history(current, current, info))
        for before, after, ctx in [(previous, current, dict(info, retained={})),
                                   (previous, current, dict(info, registry_sha256="wrong")),
                                   (previous, current.replace(b'"f"', b'"g"'), info),
                                   (previous, current.replace(b'"a"', b'"c"'), info)]:
            with self.assertRaises(ValueError):
                pub.check_history(before, after, ctx)

    def test_site_has_only_approved_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            d.save(root / "site/index.html", "ok")
            d.save(root / "site/apt/example", "deb")
            approved = d.digests(root / "site")
            size = d.snapshot(root / "site", root / "site.tar")
            pub.check_snapshot(root / "site.tar", approved, size)
            with self.assertRaises(ValueError):
                pub.check_snapshot(root / "site.tar", dict(approved, leak="0"), size)
            with self.assertRaises(ValueError):
                pub.check_snapshot(root / "site.tar", approved | {"index.html": "0"}, size)
            with patch.object(d, "SITE_LIMIT", 1), self.assertRaisesRegex(ValueError, "容量"):
                d.snapshot(root / "site", root / "big.tar")
            d.save(root / "site/private.txt", "no")
            with self.assertRaisesRegex(ValueError, "不应包含"):
                d.snapshot(root / "site", root / "bad.tar")

    def test_public_tree_requires_regular_blob(self):
        data = "中文".encode()
        blob = hashlib.sha1(b"blob 6\0" + data, usedforsecurity=False).hexdigest()
        for mode, truncated, result in (("100644", False, True), ("120000", False, False), ("100644", True, None)):
            tree = dict(tree=[dict(path="README.md", mode=mode, sha=blob)], truncated=truncated)
            with patch.object(pub, "api", side_effect=[{"tree": {"sha": "a"}}, tree]):
                if truncated:
                    with self.assertRaises(ValueError):
                        pub.matches("o/r", "0", {"README.md": "中文"})
                else:
                    self.assertIs(pub.matches("o/r", "0", {"README.md": "中文"}), result)


class Recovery(unittest.TestCase):
    """只模拟 GitHub 接口，保留实际审核、比对和续传控制流。"""
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        for name in pub.assets(VERSION):
            d.save(self.root / "assets" / name, name)
        d.save(self.root / "site/index.html", "ok")
        d.save(self.root / "repo/bucket/tool.json", "{}")
        d.save(self.root / "site/registry.json", "本次登记")
        d.save(self.root / "RELEASE.md", "修复更新时无法保留安装路径的问题。\n")
        self.info = dict(version=VERSION, files=d.digests(self.root), registry_sha256="", fingerprint="B"*40,
                         origin=dict(head_sha="a"*40))
        self.release, self.uploaded, self.metadata = {}, [], {}
        self.changes, self.dispatched, self.online, self.stop_at = [], 0, False, None
        self.tag, self.past = None, []
        self.channel, self.previous = None, b""
        self.head = "a" * 40
        for name, action in [("api", self.api), ("verify_production", lambda *args: None),
                             ("remote", lambda c: (self.head, self.channel, self.previous)),
                             ("advance", self.advance), ("download", self.download),
                             ("matches", lambda r, h, m: m.items() <= self.metadata.items())]:
            mock = patch.object(pub, name, side_effect=action)
            mock.start()
            self.addCleanup(mock.stop)
        quiet = patch("builtins.print")
        quiet.start()
        self.addCleanup(quiet.stop)

    def invoke(self, action, **options):
        args = dict(action=action, approved=CFG["repo"] + "@" + VERSION, release_id=5)
        pub.submit(SimpleNamespace(**(args | options)), self.root, self.info, CFG, d.digests(self.root / "site"))

    def interrupt(self, name):
        if self.stop_at == name:
            self.stop_at = None
            raise TimeoutError(name)

    def api(self, repo, endpoint, obj=None, *, method=None, attachment=None):
        self.assertEqual(repo, CFG["repo"])
        if endpoint.startswith("/git/matching-refs/"):
            return []
        if endpoint == "/releases?per_page=100&page=1":
            return self.past + ([self.release.copy()] if self.release else [])
        if endpoint == "/releases":
            self.assertFalse(self.release)
            self.assertEqual(obj["body"], (self.root / "RELEASE.md").read_text("utf-8"))
            self.release.update(obj, id=5)
            self.interrupt("create")
        elif endpoint == "/releases/5/assets?per_page=100":
            return self.uploaded
        elif endpoint.startswith("/releases/5/assets?name="):
            name = endpoint.split("=")[1]
            self.assertTrue(self.release["draft"])
            self.uploaded.append(dict(name=name, state="uploaded", digest="sha256:" + p.sha(attachment)))
            self.interrupt("upload")
        elif endpoint == "/releases/5":
            self.assertEqual(method, "PATCH")
            self.assertTrue(self.release["draft"])
            self.release.update(obj)
            self.tag = obj["target_commitish"]
            self.interrupt("published")
        elif endpoint.startswith("/git/ref/tags/"):
            return {"object": {"type": "commit", "sha": self.tag}}
        elif endpoint == "/git/blobs":
            data = pub.base64.b64decode(obj["content"])
            return {"sha": hashlib.sha1(f"blob {len(data)}\0".encode() + data, usedforsecurity=False).hexdigest()}
        elif endpoint == "/git/trees":
            self.tree = obj["tree"]
            self.assertEqual({e["path"] for e in self.tree}, {".nojekyll", "index.html", "registry.json"})
            return {"sha": "c"*40}
        elif endpoint == "/git/commits":
            self.assertEqual(obj["parents"], [self.channel] if self.channel else [])
            return {"sha": "d"*40}
        elif endpoint == "/git/refs" or endpoint == "/git/refs/heads/gh-pages":
            if self.channel:
                self.assertIs(obj["force"], False)
                self.assertEqual(method, "PATCH")
            else:
                self.assertEqual(obj["ref"], "refs/heads/gh-pages")
            self.channel = obj["sha"]
            self.previous = (self.root / "site/registry.json").read_bytes()
            self.dispatched += 1
            self.interrupt("site")
        elif endpoint == "/git/ref/heads/gh-pages":
            return {"object": {"sha": self.channel}}
        elif endpoint.startswith("/git/commits/"):
            return {"tree": {"sha": "c"*40}}
        elif endpoint.startswith("/git/trees/"):
            return {"tree": self.tree, "truncated": False}
        elif endpoint != "/releases/latest":
            self.fail(f"意外请求 {endpoint}")
        return self.release.copy()

    def advance(self, repo, head, metadata, message):
        self.assertTrue(self.online)
        self.assertEqual(set(metadata), {"bucket/tool.json"})
        self.metadata.update(metadata)
        self.changes.append(message)
        self.head = "e"*40
        self.interrupt("commit")
        return self.head

    def download(self, url, digest):
        if not self.online:
            raise pub.HTTPError(url, 404, "离线", {}, None)
        self.assertTrue(url.startswith(CFG["site_url"] + "/"))
        self.assertEqual(digest, p.sha((self.root / "site" / url.removeprefix(CFG["site_url"] + "/")).read_bytes()))

    def test_resume_after_each_lost_response(self):
        for stop, action in (("create", "draft"), ("upload", "draft"), ("published", "finish"),
                             ("site", "site"), ("commit", "scoop")):
            if stop == "published":
                self.invoke("draft")
                self.assertEqual(self.uploaded[0]["name"], "SHA256SUMS")
                self.assertEqual({x["name"] for x in self.uploaded}, pub.assets(VERSION))
            if stop == "commit":
                self.invoke("site")
                with self.assertRaises(pub.HTTPError) as caught:
                    self.invoke("scoop")
                caught.exception.close()
                self.assertFalse(self.metadata)
                self.online = True
            self.stop_at = stop
            with self.assertRaisesRegex(TimeoutError, stop):
                self.invoke(action)
        for action in ("draft", "finish", "site", "scoop", "verify"):
            self.invoke(action)
        self.assertEqual(self.dispatched, 1)
        self.assertEqual(len(self.changes), 1)
        self.assertEqual(self.tag, self.info["origin"]["head_sha"])
        self.assertNotEqual(self.tag, self.head)
        self.assertEqual(len(self.uploaded), 3)

    def test_channels_stops_before_scoop_until_pages_is_ready(self):
        self.invoke("draft")
        with self.assertRaisesRegex(ValueError, "正式发行后"):
            self.invoke("channels")
        self.assertTrue(self.release["draft"])
        self.invoke("finish")
        with self.assertRaisesRegex(ValueError, "发行 ID"):
            self.invoke("channels", release_id=17)
        self.assertEqual(self.dispatched, 0)
        with self.assertRaisesRegex(ValueError, "HTTP 404.*Pages"):
            self.invoke("channels")
        self.assertEqual(self.dispatched, 1)
        with patch.object(pub, "download", side_effect=TimeoutError()):
            with self.assertRaisesRegex(ValueError, "网络.*重试 channels"):
                self.invoke("channels")
        with patch.object(pub, "download", side_effect=pub.DigestMismatch("摘要不符")):
            with self.assertRaisesRegex(ValueError, "摘要不符"):
                self.invoke("channels")
        self.assertFalse(self.changes)
        self.online = True
        with patch.object(pub, "remote", side_effect=[(h*40, self.channel, self.previous) for h in "ab"]):
            with self.assertRaisesRegex(ValueError, "主干"):
                self.invoke("channels")
        self.assertFalse(self.changes)
        self.invoke("channels")
        self.invoke("channels")
        self.assertEqual((self.dispatched, len(self.changes)), (1, 1))

    def test_channels_recovers_after_each_write_without_republishing(self):
        self.invoke("draft")
        self.invoke("finish")
        self.online = True
        for action in ("site", "commit"):
            self.stop_at = action
            with self.assertRaisesRegex(TimeoutError, action):
                self.invoke("channels")
        self.invoke("channels")
        self.assertEqual((self.dispatched, len(self.changes)), (1, 1))
        self.assertEqual(self.tag, self.info["origin"]["head_sha"])

    def test_previous_release_without_registry_blocks_a_new_draft(self):
        self.past.append(dict(tag_name="xutils-v2026.12.12", draft=False, prerelease=False))
        with self.assertRaisesRegex(ValueError, "登记"):
            self.invoke("draft")
        self.assertFalse(self.release)

    def test_upgrade_only_advances_the_channel_branch(self):
        self.past.append(dict(tag_name="xutils-v2026.12.12", draft=False, prerelease=False))
        self.channel, self.previous = "b"*40, p.encoded(dict(version="2026.12.12", files={}, fingerprint="B"*40))
        self.info.update(registry_sha256=p.sha(self.previous), retained={})
        data = p.encoded(dict(files={"new":"x"}, fingerprint="B"*40))
        (self.root / "site/registry.json").write_bytes(data)
        self.info["files"]["site/registry.json"] = p.sha(data)
        self.tree = [dict(mode="100644", path="registry.json", type="blob", sha="b"*40)]
        self.invoke("draft")
        self.invoke("finish")
        self.invoke("site")
        self.assertEqual(self.channel, "d"*40)
        self.assertEqual(self.head, self.tag)
        self.assertFalse(self.metadata)

    def test_unapproved_site_content_and_branch_moves_block_update(self):
        self.invoke("draft")
        self.invoke("finish")
        for name in ("personal.txt", "apt/other.txt", "downloads/private/windows-x64.zip"):
            self.tree = [dict(type="blob", mode="100644", path=name, sha="bad")]
            with self.assertRaisesRegex(ValueError, "非发行"):
                pub.site_tree(CFG["repo"], "a"*40)
        with patch.object(pub, "remote", side_effect=[(h*40, None, b"") for h in "ab"]):
            with self.assertRaisesRegex(ValueError, "主干"):
                self.invoke("site")
        self.assertEqual(self.dispatched, 0)

    def test_changed_draft_notes_block_publication(self):
        self.invoke("draft")
        self.release["body"] += "未审核的内容"
        with self.assertRaisesRegex(ValueError, "说明发生变化"):
            self.invoke("finish")
        self.assertTrue(self.release["draft"])
        self.assertFalse(self.metadata)

    def test_missing_conflicting_or_replaced_assets(self):
        self.invoke("draft")
        item = self.uploaded.pop()
        with self.assertRaisesRegex(ValueError, "缺少附件"):
            self.invoke("finish")
        self.invoke("draft")
        self.assertEqual(self.uploaded[-1], item)
        for key, value in (("digest", "sha256:wrong"), ("state", "starter"), ("name", "other")):
            self.uploaded[-1] = dict(item, **{key: value})
            with self.assertRaisesRegex(ValueError, "拒绝覆盖"):
                self.invoke("draft")
        self.assertEqual(len(self.uploaded), 3)
        self.assertFalse(self.metadata)

    def test_verify_target_after_interruption_and_later_scoop_changes(self):
        self.invoke("draft")
        self.stop_at = "published"
        with self.assertRaises(TimeoutError):
            self.invoke("finish")
        self.head = "b" * 40
        self.invoke("finish")
        self.tag = self.head
        for action in ("finish", "scoop", "site", "verify"):
            with self.assertRaisesRegex(ValueError, "正式标签"):
                self.invoke(action)
        self.assertFalse(self.changes)
        self.assertEqual(self.dispatched, 0)

    def test_wrong_commit_and_extra_assets_stop_before_publication(self):
        self.head = "b"*40
        with self.assertRaisesRegex(ValueError, "候选提交"):
            self.invoke("draft")
        self.assertFalse(self.release)
        self.head = "a"*40
        self.invoke("draft")
        self.release["target_commitish"] = "c"*40
        with self.assertRaisesRegex(ValueError, "身份"):
            self.invoke("finish")
        self.release["target_commitish"] = self.head
        self.uploaded.append(dict(name="site.tar", state="uploaded", digest="sha256:bad"))
        with self.assertRaisesRegex(ValueError, "拒绝覆盖"):
            self.invoke("finish")
        self.assertTrue(self.release["draft"])

    def test_refuse_mixed_approval_and_early_deploy(self):
        with self.assertRaisesRegex(ValueError, "批准"):
            self.invoke("draft", approved="o/r@2026.1.1")
        self.assertFalse(self.release)
        self.invoke("draft")
        for action in ("site", "scoop", "verify"):
            with self.assertRaisesRegex(ValueError, "正式发行后"):
                self.invoke(action)
        with self.assertRaisesRegex(ValueError, "发行 ID"):
            self.invoke("finish", release_id=6)
        self.release["body"] = "未批准"
        with self.assertRaisesRegex(ValueError, "发行身份"):
            self.invoke("finish")
        self.assertFalse(self.metadata)
        self.assertEqual(self.dispatched, 0)


if __name__ == "__main__":
    unittest.main()
