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
import zipfile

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

    def check_home_links(self, page, prefix):
        # 核对命令与手册的对应关系；标题、示例和说明的展示形式由文档审阅决定。
        # 注释和围栏内的 Markdown 不是可点击目录，也不能触发错误目标误报。
        page = re.sub(r'<!--.*?(?:-->|\Z)', '', page, flags=re.S)
        prose, fence = [], None
        for line in page.splitlines():
            if fence:
                if re.fullmatch(r' {0,3}' + re.escape(fence[0]) + r'{' + str(len(fence)) + r',}\s*', line):
                    fence = None
                continue
            opening = re.match(r' {0,3}(`{3,}|~{3,})(.*)$', line)
            if opening and (opening[1][0] != '`' or '`' not in opening[2]):
                fence = opening[1]
            else:
                prose.append(line)
        page = '\n'.join(prose)
        links = re.findall(r'\[`?(\w+)`?\]\(([^\s)]+)(?: "[^"]*")?\)', page)
        links = [(tool, link) for tool, link in links
                 if tool in d.TOOLS or link.startswith(f"{prefix}tools/")]
        self.assertEqual({tool for tool, _ in links}, d.TOOLS)
        for tool, link in links:
            self.assertEqual(link, f"{prefix}tools/{tool}.md")
            self.assertTrue((d.ROOT / "docs/user/tools" / f"{tool}.md").is_file())

    def test_home_links_cover_catalog_and_reject_wrong_targets(self):
        home = (d.ROOT / "README.md").read_text("utf-8")
        self.check_home_links(home, "docs/user/")
        # 负例使用独立夹具，避免测试的替换语句反过来固定真实首页的写法。
        for prefix in ("", "docs/user/"):
            fixture = "\n".join(f"[{tool}]({prefix}tools/{tool}.md)" for tool in sorted(d.TOOLS))
            for before, after in [("[ownx]", "ownx"), ("tools/ownx.md", "tools/sizex.md"),
                                  ("[ownx]", "[unknownx]")]:
                with self.subTest(prefix=prefix, before=before), self.assertRaises(AssertionError):
                    self.check_home_links(fixture.replace(before, after), prefix)

    def test_home_links_allow_different_layouts_and_examples(self):
        for prefix in ("", "docs/user/"):
            links = [f"[{tool}]({prefix}tools/{tool}.md)" for tool in sorted(d.TOOLS)]
            pages = [
                "# 工具箱\n\n## 快速开始\n\n```sh\nexitx 124\n```\n\n" +
                "\n".join(f"- {link}" for link in links),
                "# 命令速览\n\n| 命令 |\n| --- |\n" +
                "\n".join(f"| {link} |" for link in reversed(links)) +
                "\n\n## 示例\n\n```sh\nownx 8080\n```\n\n" + links[0],
            ]
            for page in pages:
                with self.subTest(prefix=prefix, page=page.splitlines()[0]):
                    self.check_home_links(page, prefix)

    def test_home_catalog_must_be_outside_comments_and_code_fences(self):
        for prefix in ('', 'docs/user/'):
            catalog = '\n'.join(f'[{tool}]({prefix}tools/{tool}.md)' for tool in sorted(d.TOOLS))
            hidden = [f'<!--\n{catalog}\n-->', f'```markdown\n{catalog}\n```',
                      f'~~~md\n{catalog}\n~~~', f'````md\n```\n{catalog}\n````',
                      f'```md\n{catalog}', f'<!--\n{catalog}']
            for block in hidden:
                with self.subTest(prefix=prefix, block=block[:12]), self.assertRaises(AssertionError):
                    self.check_home_links(block, prefix)
            for block in hidden[:4]:
                # 可见目录仍可自由排版；隐藏的错误链接不应让正常页面失败。
                self.check_home_links(catalog + '\n\n' + block.replace('tools/ownx.md', 'tools/sizex.md'), prefix)

    def test_review_templates(self):
        with tempfile.TemporaryDirectory() as folder:
            out = Path(folder)
            d.manuals(out, CFG, "A"*40)
            home = (out / "repo/README.md").read_text("utf-8")
            guide = (out / "repo/INSTALL.md").read_text("utf-8")
            self.assertIn("INSTALL.md", home)
            self.assertNotIn("A"*40, home)
            self.check_home_links(home, "")
            self.assertNotIn("docs/user/", home)
            self.assertIn(r".\bin\whichx.exe --version", guide)
            self.assertIn("./bin/whichx --version", guide)
            self.assertIn("Windows PowerShell 5.1", guide)
            self.assertNotIn("](tasks.md", guide)
            quickstart = (d.ROOT / "docs/user/README.md").read_text("utf-8")
            for keyword in ("--help", "--version", "--no-color", "--dry-run", "--json", "$LASTEXITCODE", "124"):
                self.assertIn(keyword, quickstart)
            for part in ("scoop install xutils/xutils-all", "sudo apt install xutils-all",
                         "scoop update @apps", "sudo apt install --only-upgrade xutils-all",
                         "scoop uninstall", "sudo apt remove xutils-all", "A"*40, d.linux.apt_source(CFG)):
                self.assertIn(part, guide)
            self.assertNotIn("本地预览", guide)
            self.assertNotIn("历史验收", guide)
            notes = (out / "RELEASE.md").read_text("utf-8")
            self.assertEqual(notes, (d.ROOT / "docs/distribution/changes.md").read_text("utf-8"))
            self.assertIn("首个公开版本", notes)
            self.assertIn(f"{len(d.TOOLS)} 个", notes)
            self.assertNotRegex(notes, r"(?i)https?://|\]\(|安装|下载|附件|Scoop|\bAPT\b|SHA256SUMS")
            site = (out / "site/index.html").read_text("utf-8")
            self.assertNotIn("/blob/main/", site)
            for doc in ["INSTALL.md", "README.md", *(f"tools/{t}.md" for t in d.TOOLS)]:
                self.assertIn(f"/blob/xutils-v{VERSION}/{doc}", site)
            catalog = (d.ROOT / "xutils-go/internal/driftx/core/catalog.go").read_text("utf-8")
            supported = re.findall(r'"(\w+)"', catalog.split("var ToolCatalog = []string{")[1].split("}")[0])
            driftx = (out / "repo/tools/driftx.md").read_text("utf-8")
            for value in [*supported, "version_not_probed", "version_mismatch", "invalid_requirements"]:
                self.assertIn(f"`{value}`", driftx)
            for name in pub.assets(VERSION):
                self.assertIn(f"/releases/download/xutils-v{VERSION}/{name}", site)
            self.assertLess(guide.index("--with-colons"), guide.index("sudo install"))
            self.assertLess(guide.index("gpgv --keyring"), guide.index("sudo install"))
            self.assertLess(guide.index('[[ ! -e "$target" && ! -L "$target" ]]'), guide.index("sudo install"))
            self.assertIn('sudo ln -T -- "$staged" "$target"', guide)
            self.assertEqual(guide.count('put_new "$tmp/'), 2)
            self.assertNotIn("sudo tee", guide)
            self.assertIn('[[ "$primary" == ' + repr("A"*40), guide)
            for tool in d.TOOLS:
                manual = (out / "repo" / "tools" / (tool + ".md")).read_text("utf-8")
                self.assertNotIn("../../", manual)
                for path in re.findall(r"\]\(([^)]+)\)", manual):
                    target, _, anchor = path.partition("#")
                    destination = out / "repo/tools" / target
                    self.assertTrue(destination.is_file(), path)
                    if anchor:
                        # 当前公开手册只链接无格式的中文标题；按实际链接检查，避免改名后失效。
                        self.assertRegex(destination.read_text("utf-8"),
                                         rf"(?m)^#{{1,6}}\s+{re.escape(anchor)}\s*$", path)
                version = d.ci.source_version(tool)
                for platform in ("windows-x64.zip", "linux-x64.tar.gz"):
                    self.assertEqual(site.count(d.windows.asset_url(CFG, tool, version, platform)), 1)
                self.assertIn(CFG["descriptions"][tool], home)
            schemas = out / "repo/schemas"
            expected = {f"{tool}-output.schema.json" for tool in ("diffline", "driftx", "jsoncheck", "kvx", "logx", "sizex")}
            expected.add("jsoncheck-rules.schema.json")
            self.assertEqual({path.name for path in schemas.iterdir()}, expected)
            for name in expected:
                self.assertEqual((schemas / name).read_bytes(), (d.ROOT / "docs/schemas" / name).read_bytes())
            for page in (home, guide, notes, site):
                self.assertNotRegex(page, r"@[A-Z]+@|<!-- private:|<!-- (scoop|downloads|apt) -->")

    def test_offline_page_links_and_download_sizes(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)
            for suffix in ["windows-x64.zip", "linux-x64.tar.gz"]:
                d.save(out / "assets" / f"xutils-{VERSION}-{suffix}", b"x" * 1200000)
            d.manuals(out, CFG, None)
            page = (out / "预览.html").read_text("utf-8")
            self.assertEqual(page.count("1.2 MB"), 2)
            self.assertIn("本机预览", page)
            self.assertNotRegex(page, r'https?://|@[A-Z_]+@')
            links = re.findall(r'href="([^"]+)"', page)
            self.assertEqual(len(links), len(set(links)))
            self.assertEqual(sum(url.startswith("assets/") for url in links), 63)
            for name in ("repo/README.md", "repo/INSTALL.md", "RELEASE.md"):
                self.assertIn(name, links)
            self.assertNotIn("本机预览", (out / "site/index.html").read_text("utf-8"))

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

    def test_updates_use_only_their_own_notes(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(d, "ROOT", Path(folder)):
            docs = d.ROOT / "docs/distribution"
            (docs / "updates").mkdir(parents=True)
            with self.assertRaisesRegex(ValueError, "更新说明"):
                d.release_notes(CFG, True)
            update = docs / "updates" / (VERSION + ".md")
            update.write_text("  \n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "更新说明"):
                d.release_notes(CFG, True)
            update.write_text("首个公开版本", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "首发"):
                d.release_notes(CFG, True)
            change = "修复了路径含空格时的显示问题。"
            update.write_text(change, encoding="utf-8")
            self.assertEqual(d.release_notes(CFG, True), change + "\n")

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

    def test_remote_does_not_confuse_source_fork_or_unapproved_site(self):
        target = dict(id=77, full_name=CFG["repo"], owner=dict(id=CFG["owner_id"]),
                      visibility="public", default_branch="main", fork=False)
        with patch.dict(pub.os.environ, {"XUTILS_RELEASE_ID": "77"}):
            for change in (dict(id=CFG["source_id"]), dict(fork=True), dict(visibility="private"),
                           dict(full_name=CFG["source_repo"]), dict(owner=dict(id=0)), dict(default_branch="staging")):
                with patch.object(pub, "api", return_value=target | change) as get, self.assertRaisesRegex(
                        ValueError, "分发仓库"):
                    pub.remote(CFG)
                get.assert_called_once_with(CFG["repo"])
            rows = [target, {"object": {"sha": "a"*40}}, {"content": "e30="}]
            with patch.object(pub, "api", side_effect=rows):
                self.assertEqual(pub.remote(CFG), ("a"*40, b"{}"))
            with patch.object(pub, "api", side_effect=rows), self.assertRaisesRegex(ValueError, "模板"):
                pub.remote(CFG, deploying=True)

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
        for name in pub.assets(VERSION) | {f"xutils-{VERSION}-apt-amd64.tar"} | {f"{n}.zip" for n in range(61)}:
            d.save(self.root / "assets" / name, name)
        d.save(self.root / "site/index.html", "ok")
        d.save(self.root / "repo/README.md", "首页")
        d.save(self.root / "repo/bucket/tool.json", "{}")
        d.save(self.root / "repo/registry.json", "本次登记")
        d.save(self.root / "RELEASE.md", d.release_notes(CFG, False))
        self.info = dict(version=VERSION, files=d.digests(self.root), registry_sha256="", fingerprint="B"*40)
        self.release, self.uploaded, self.metadata = {}, [], {}
        self.changes, self.dispatched, self.online, self.stop_at = [], 0, False, None
        self.tag = None
        self.pending = False
        self.head = "a" * 40
        for name, action in [("api", self.api), ("verify_production", lambda *args: None),
                             ("remote", lambda c, **kwargs: (self.head, self.metadata.get("registry.json", "").encode())),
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
            return [self.release.copy()] if self.release else []
        if endpoint == "/releases":
            self.assertFalse(self.release)
            self.assertEqual(obj["body"], (d.ROOT / "docs/distribution/changes.md").read_text("utf-8"))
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
        elif endpoint == "/actions/workflows/pages.yml/runs?branch=main&event=workflow_dispatch&per_page=100":
            return {"workflow_runs": [{"status": "waiting" if self.pending else "completed"}]}
        elif endpoint == "/actions/workflows/pages.yml/dispatches":
            self.assertFalse(self.release["draft"])
            self.assertEqual(obj["inputs"]["release_id"], "5")
            self.assertEqual(obj["inputs"]["site_sha256"], self.info["files"][f"assets/xutils-{VERSION}-apt-amd64.tar"])
            self.dispatched += 1
            self.pending = True
            self.interrupt("dispatch")
        elif endpoint != "/releases/latest":
            self.fail(f"意外请求 {endpoint}")
        return self.release.copy()

    def advance(self, repo, head, metadata, message):
        self.metadata.update(metadata)
        self.changes.append(message)
        self.interrupt("commit")
        return head

    def download(self, url, digest):
        if not self.online:
            raise pub.HTTPError(url, 404, "未部署", {}, None)
        self.assertEqual(digest, p.sha(b"ok"))

    def test_resume_after_each_lost_response(self):
        for stop, action in (("create", "draft"), ("upload", "draft"), ("commit", "finish"),
                             ("published", "finish")):
            if stop == "commit":
                self.invoke("draft")
                self.invoke("draft")
                self.assertFalse(self.metadata)
                self.assertEqual(len(self.uploaded), 65)
                self.assertEqual(self.uploaded[0]["name"], "SHA256SUMS")
            self.stop_at = stop
            with self.assertRaisesRegex(TimeoutError, stop):
                self.invoke(action)
        self.invoke("finish")
        self.invoke("draft")
        self.assertFalse(self.release["draft"])
        self.assertEqual(len(self.changes), 1)
        self.assertEqual(self.dispatched, 0)
        self.assertNotIn("bucket/tool.json", self.metadata)
        self.invoke("scoop")
        self.invoke("scoop")
        self.assertEqual(len(self.changes), 2)
        self.assertTrue(self.changes[0].startswith("docs(release): "))
        self.assertTrue(self.changes[1].startswith("chore(scoop): "))
        self.invoke("site")
        with self.assertRaises(pub.HTTPError) as caught:
            self.invoke("verify")
        caught.exception.close()
        self.online = True
        self.invoke("site")
        self.invoke("verify")
        self.assertEqual(self.dispatched, 1)
        self.assertEqual(len(self.uploaded), 65)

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
        self.assertEqual(len(self.uploaded), 65)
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
        self.assertEqual(len(self.changes), 1)
        self.assertEqual(self.dispatched, 0)

    def test_waiting_site_and_main_move(self):
        self.invoke("draft")
        self.invoke("finish")
        self.stop_at = "dispatch"
        with self.assertRaises(TimeoutError):
            self.invoke("site")
        self.invoke("site")
        self.assertEqual(self.dispatched, 1)
        self.pending = False
        with patch.object(pub, "remote", side_effect=[(h * 40, "本次登记".encode()) for h in "ab"]):
            with self.assertRaisesRegex(ValueError, "主干"):
                self.invoke("site")
        self.assertEqual(self.dispatched, 1)

    def test_site_does_not_dispatch_after_bad_redirect_or_forbidden(self):
        self.invoke("draft")
        self.invoke("finish")
        for reason in [ValueError("未知附件站点"), pub.HTTPError("test", 403, "无权访问", {}, None)]:
            with patch.object(pub, "download", side_effect=reason), self.assertRaises(type(reason)):
                self.invoke("site")
        self.assertEqual(self.dispatched, 0)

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
