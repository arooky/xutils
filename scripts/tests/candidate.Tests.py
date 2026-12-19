"""离线核对私仓候选来源与 Pages 模板，仅使用模拟 API 数据。"""
import ast
from copy import deepcopy
import hashlib
import io
import json
import os
from pathlib import Path
import sys
import tarfile
import tempfile
import textwrap
import unittest
from unittest.mock import patch, Mock
from urllib.error import HTTPError
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import candidate as c

ROOT = Path(__file__).resolve().parents[2]


def zipped(files):
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for name, body in files.items():
            archive.writestr(name, body)
    return data.getvalue()


class Candidate(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.out = self.root / "out"
        self.repo = "fixture/private"
        (self.root / "distribution.toml").write_text(
            'source_repo="fixture/private"\nsource_id=735\nowner_id=222\nrepo="fixture/downloads"\n', encoding="utf-8")
        repo = dict(id=735, owner=dict(id=222), full_name=self.repo, private=True, fork=False)
        self.run_data = dict(id=312, event="workflow_dispatch", status="completed", conclusion="success", run_attempt=1,
                             workflow_id=77, path=c.WORKFLOW, repository=repo, head_repository=deepcopy(repo),
                             head_branch="master", head_sha="a" * 40)
        self.workflow = dict(path=c.WORKFLOW, id=77)
        self.responses = {"workflows/candidate.yml": self.workflow, "runs/312": self.run_data}
        self.data = {f"xutils-portable-{rid}.zip": zipped({"fixture": rid}) for rid in sorted(c.p.PLATFORMS)}
        self.sums = "".join(f"{c.p.sha(body)}  {name}\n" for name, body in self.data.items()).encode()
        self.pinned = c.p.sha(self.sums)
        for number, rid in enumerate(sorted(c.p.PLATFORMS), 17):
            name = "portable-" + rid
            filename = f"xutils-{name}.zip"
            raw = zipped({filename: self.data[filename], c.SUMS: self.sums})
            self.responses[f"artifacts/{number}/zip"] = raw
            artifact = dict(id=number, name=name, expired=False, expires_at="2999-08-01T00:00:00Z",
                            digest="sha256:" + c.p.sha(raw), size_in_bytes=len(raw),
                            workflow_run=dict(id=312, repository_id=735, head_repository_id=735,
                                              head_branch="master", head_sha="a" * 40))
            self.responses[f"runs/312/artifacts?name={name}&per_page=2"] = dict(total_count=1, artifacts=[artifact])
        self.page = self.responses["runs/312/artifacts?name=portable-win-x64&per_page=2"]
        self.item = self.page["artifacts"][0]

        def get(repo_name, path, size=None):
            self.assertEqual(repo_name, self.repo)
            self.assertEqual(path.endswith("/zip"), size is not None)
            return self.responses[path]

        self.api = Mock(side_effect=get)
        mocks = patch.multiple(c, ROOT=self.root, source_commit=Mock(return_value="a" * 40), request=self.api)
        mocks.start()
        self.addCleanup(mocks.stop)

    def test_download_and_verify_without_downloading_again(self):
        portable = c.download(self.out, "312", self.pinned)
        self.assertEqual({f.name: f.read_bytes() for f in portable.iterdir()}, self.data | {c.SUMS: self.sums})
        self.assertEqual(c.verify(portable, "312", self.pinned)["head_sha"], "a" * 40)
        self.assertEqual(sum(call.args[1].endswith("/zip") for call in self.api.call_args_list), 2)
        self.run_data["conclusion"] = "cancelled"
        with self.assertRaises(ValueError):
            c.verify(portable, "312", self.pinned)
        self.run_data["conclusion"] = "success"
        for path in [*portable.iterdir(), *self.out.glob("*.zip")]:
            old = path.read_bytes()
            path.write_bytes(b"X" + old[1:])
            with self.subTest(changed=path.name), self.assertRaises(ValueError):
                c.verify(portable, "312", self.pinned)
            path.write_bytes(old)

    def test_input_checks_before_network(self):
        for number, digest in [("1/other", self.pinned), ("0", self.pinned), ("9" * 16, self.pinned),
                               ("312", "a" * 64 + "\n"), ("312", "A" * 64)]:
            with self.subTest(number=number), self.assertRaises(ValueError):
                c.download(self.out, number, digest)
        self.out.mkdir()
        with self.assertRaises(ValueError):
            c.download(self.out, "312", self.pinned)
        self.api.assert_not_called()

    def test_source_and_artifact_identity(self):
        for block, changes in [
            (self.workflow, dict(id=71, path=".github/workflows/ci.yml")),
            (self.run_data, dict(id=12, event="push", head_branch="topic", head_sha="f" * 40, run_attempt=2,
                                 status="in_progress", conclusion="failure", path=".github/workflows/fork.yml")),
            (self.run_data, dict(id=312.0, workflow_id=77.0, run_attempt=True)),
            (self.run_data["repository"], dict(id=13, owner=dict(id=14), private=False, fork=True)),
            (self.run_data["head_repository"], dict(id=13, owner=dict(id=14), private=False, fork=True)),
            (self.item, dict(expired=True, expires_at="2000-01-01T00:00:00Z", id="7\nother", name="foreign",
                             size_in_bytes=c.p.LIMIT + 1, digest="invalid")),
            (self.item, dict(expires_at="2999-01-01T00:00:00", digest=None)),
            (self.item["workflow_run"], dict(id=7, repository_id=43, head_repository_id=13,
                                             head_sha="5" * 40, head_branch="test")),
            (self.page, dict(total_count=2, artifacts=[])),
        ]:
            for key, value in changes.items():
                with self.subTest(key=key, value=value), patch.dict(block, {key: value}), self.assertRaises(ValueError):
                    c.download(self.out, "312", self.pinned)
        self.assertFalse(any(x.args[1].endswith("/zip") for x in self.api.call_args_list))
        self.assertFalse(self.out.exists())

    def test_malformed_or_non_regular_artifact(self):
        entry = zipfile.ZipInfo("xutils-portable-win-x64.zip")
        entry.external_attr = 0o120777 << 16
        for body in [b"not a zip file", zipped({entry: b"link", c.SUMS: self.sums})]:
            self.item.update(digest="sha256:" + c.p.sha(body), size_in_bytes=len(body))
            self.responses["artifacts/18/zip"] = body
            with self.assertRaises((ValueError, zipfile.BadZipFile)):
                c.download(self.out, "312", self.pinned)
            self.assertFalse(self.out.exists())

    def test_no_partial_candidate_on_bad_download(self):
        filename = "xutils-portable-win-x64.zip"
        self.item["id"] = 17
        with self.assertRaisesRegex(ValueError, "ID 重复"):
            c.download(self.out, "312", self.pinned)
        self.item["id"] = 18
        for files in [
            {filename: self.data[filename], c.SUMS: self.sums, "../outside": b"invalid"},
            {filename: b"wrong", c.SUMS: self.sums},
            {filename: self.data[filename], c.SUMS: b"wrong"},
            {filename: self.data[filename], c.SUMS: b"X" * 1025},
        ]:
            raw = zipped(files)
            self.item.update(digest="sha256:" + c.p.sha(raw), size_in_bytes=len(raw))
            self.responses["artifacts/18/zip"] = raw
            with self.assertRaises(ValueError):
                c.download(self.out, "312", self.pinned)
            self.assertFalse(self.out.exists())
        self.responses["artifacts/18/zip"] = b"X" + raw[1:]
        with self.assertRaisesRegex(ValueError, "API"):
            c.download(self.out, "312", self.pinned)
        with self.assertRaisesRegex(ValueError, "外部固定"):
            c.download(self.out, "312", "0" * 64)
        self.assertFalse((self.root / "outside").exists())


class Transport(unittest.TestCase):
    @patch.dict(os.environ, {}, clear=True)
    @patch.object(c, "build_opener")
    def test_missing_token_cannot_use_other_credentials(self, opener):
        with self.assertRaisesRegex(ValueError, "XUTILS_ACTIONS_TOKEN"):
            c.request("fixture/private", "runs/312")
        opener.assert_not_called()

    @patch.dict(os.environ, {"XUTILS_ACTIONS_TOKEN": "synthetic"}, clear=True)
    @patch.object(c, "build_opener")
    def test_only_artifacts_redirect_without_credentials(self, opener):
        def redirect(url):
            return HTTPError("https://api.github.com/", 302, "Found", {"Location": url}, io.BytesIO())

        send = opener.return_value.open
        data = io.BytesIO(b"abc")
        data.status = 200
        target = "https://fixture.blob.core.windows.net/object?temporary"
        send.side_effect = [redirect(target), data]
        self.assertEqual(c.request("fixture/private", "artifacts/12/zip", 3), b"abc")
        api, asset = [x.args[0] for x in send.call_args_list]
        self.assertEqual(api.get_header("Authorization"), "Bearer synthetic")
        self.assertFalse(asset.has_header("Authorization"))
        self.assertEqual(asset.full_url, target)
        self.assertEqual([api.get_method(), asset.get_method()], ["GET", "GET"])
        for link, size in [(target, None), ("https://evil.invalid/", 3), ("http://fixture.blob.core.windows.net/", 3),
                           ("https://user@example.blob.core.windows.net/", 3)]:
            send.side_effect = [redirect(link)]
            with self.assertRaises(ValueError):
                c.request("fixture/private", "artifacts/12/zip", size)
        data = io.BytesIO(b"abcde")
        data.status = 200
        send.side_effect = [data]
        with self.assertRaisesRegex(ValueError, "过大"):
            c.request("fixture/private", "artifacts/12/zip", 3)

    @patch.object(c.subprocess, "check_output")
    def test_local_source_must_be_master_and_clean(self, git):
        sha = "a" * 40
        for outputs in [(sha + "\n" + "b" * 40,), (sha + "\n" + sha, " M scripts/delivery.py")]:
            git.side_effect = outputs
            with self.assertRaises(ValueError):
                c.source_commit()
        git.side_effect = [sha + "\n" + sha, ""]
        self.assertEqual(c.source_commit(), sha)


PAGES = (ROOT / "docs/distribution/pages.yml.in").read_text(encoding="utf-8")


class PagesTemplate(unittest.TestCase):
    def setUp(self):
        repo = "fixture/downloads"
        rendered = PAGES.replace("@REPO@", repo)
        body = textwrap.dedent(rendered.split("python3 -I - <<'PY'\n", 1)[1].split("\n          PY", 1)[0])
        parsed = ast.parse(body)
        # 编译实际模板的定义，跳过生产调用。下方只使用内存响应和测试目录。
        self.assertEqual(ast.unparse(parsed.body.pop()), "stage(os.environ, fetch)")
        self.scope = {}
        exec(compile(parsed, "pages.yml.in", "exec"), self.scope)
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.site = Path(temp.name) / "site"
        self.env = dict(GITHUB_REPOSITORY=repo, GITHUB_REF="refs/heads/main",
                        GITHUB_EVENT_NAME="workflow_dispatch", RELEASE_ID="25", RUNNER_TEMP=temp.name)
        names = ["xutils-2026.12.13-windows-x64.zip", "xutils-2026.12.13-linux-x64.tar.gz",
                 "SHA256SUMS", "xutils-all-2026.12.13-windows-x64.zip",
                 *[f"tool{n}-0.1.0-{ext}" for n in range(30) for ext in ("windows-x64.zip", "linux-x64.tar.gz")],
                 "xutils-2026.12.13-apt-amd64.tar"]
        self.release = dict(id=25, tag_name="xutils-v2026.12.13", draft=False, prerelease=False,
                            assets=[dict(id=n, name=name, state="uploaded") for n, name in enumerate(names, 1)])
        self.calls = []
        self.archive("index.html", "apt/dists/stable/InRelease", "apt/pool/main/x/xutils-tool_1.0.2-1_amd64.deb")

    def archive(self, *names, kind=tarfile.REGTYPE):
        stream = io.BytesIO()
        with tarfile.open(fileobj=stream, mode="w") as archive:
            for name in names:
                member = tarfile.TarInfo(name)
                member.type, member.mode = kind, 0o777
                if kind in (tarfile.SYMTYPE, tarfile.LNKTYPE):
                    member.linkname = "../outside"
                member.size = 4 if kind == tarfile.REGTYPE else 0
                archive.addfile(member, io.BytesIO(b"data"))
        self.payload = stream.getvalue()
        self.release["assets"][-1]["size"] = len(self.payload)
        self.env["SITE_SHA256"] = hashlib.sha256(self.payload).hexdigest()
        self.release["assets"][-1]["digest"] = "sha256:" + self.env["SITE_SHA256"]

    def fetch(self, endpoint, media):
        self.calls.append((endpoint, media))
        if endpoint == "latest":
            return io.BytesIO(json.dumps(dict(self.release, assets=[])).encode())
        if endpoint == "25/assets?per_page=100":
            return io.BytesIO(json.dumps(self.release["assets"]).encode())
        self.assertEqual(endpoint, "assets/65")
        return io.BytesIO(self.payload)

    def stage(self):
        self.scope["stage"](self.env, self.fetch)

    def test_permissions_and_no_source_execution(self):
        self.assertIn("on:\n  workflow_dispatch:", PAGES)
        self.assertIn("REPO = '@REPO@'", PAGES)
        self.assertIn("permissions: {}", PAGES)
        self.assertNotIn("contents: write", PAGES)
        self.assertEqual(PAGES.count("contents: read"), 1)
        stage, deploy = PAGES.split("\n  deploy:")
        self.assertIn("actions/upload-pages-artifact@", stage)
        self.assertNotIn("id-token:", stage)
        for fragment in ("needs: stage", "pages: write", "id-token: write", "actions/deploy-pages@"):
            self.assertIn(fragment, deploy)
        self.assertNotIn("contents:", deploy)
        self.assertNotIn("github.token", deploy)
        for fragment in ("checkout@", "extractall(", "tar -", "subprocess", "gh release",
                         "push:", "pull_request:", "POST", "PUT", "PATCH", "DELETE"):
            self.assertNotIn(fragment, PAGES)
        self.assertIn("method='GET'", PAGES)
        self.assertEqual(self.scope["LIMIT"], 950_000_000)

    def test_reads_only_latest_and_bound_asset(self):
        self.stage()
        self.assertEqual(self.calls, [("latest", "application/vnd.github+json"),
                                      ("25/assets?per_page=100", "application/vnd.github+json"),
                                      ("assets/65", "application/octet-stream")])
        for name in ("index.html", "apt/dists/stable/InRelease", "apt/pool/main/x/xutils-tool_1.0.2-1_amd64.deb"):
            path = self.site / name
            self.assertEqual(path.read_bytes(), b"data")
            if os.name == "posix":
                self.assertEqual(path.stat().st_mode & 0o111, 0)
        with self.assertRaises(FileExistsError):
            self.stage()

    def test_wrong_input_drafts_and_stale_releases_rejected_before_download(self):
        for key, value in [("GITHUB_REF", "refs/heads/dev"), ("GITHUB_REPOSITORY", "other/repo"),
                           ("GITHUB_EVENT_NAME", "push"), ("RELEASE_ID", "25/../1"), ("RELEASE_ID", "0"),
                           ("SITE_SHA256", "A" * 64), ("SITE_SHA256", "a" * 64 + "\n")]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.scope["stage"](dict(self.env, **{key: value}), self.fail)
        valid = deepcopy(self.release)
        for mutation in [dict(id=50), dict(draft=True), dict(draft=0), dict(prerelease=True), dict(tag_name="xutils-v2026.2.30"),
                         dict(tag_name="tool-v2026.12.13"), dict(assets=valid["assets"][:-1]),
                         dict(assets=valid["assets"] + [valid["assets"][-1]]),
                         dict(assets=valid["assets"][:-1] + [dict(valid["assets"][-1], name="other.tar")]),
                         dict(assets=valid["assets"][:-1] + [dict(valid["assets"][-1], state="open")])]:
            self.release = dict(valid, **mutation)
            with self.subTest(mutation=mutation), self.assertRaises(ValueError):
                self.stage()
        self.assertTrue(all(not endpoint.startswith("assets/") for endpoint, _ in self.calls))
        self.assertFalse(self.site.exists())

    def test_reject_untrusted_archive_before_extracting(self):
        self.env["SITE_SHA256"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "审批"):
            self.stage()
        self.release["assets"][-1]["digest"] = "sha256:" + self.env["SITE_SHA256"]
        with self.assertRaisesRegex(ValueError, "校验失败"):
            self.stage()
        self.assertFalse(self.site.exists())
        self.release["assets"][-1]["size"] -= 1
        with self.assertRaisesRegex(ValueError, "声明大小"):
            self.stage()
        self.assertFalse(self.site.exists())

    def test_unsafe_members_and_budget(self):
        for name, kind in [
            ("apt/.hidden", tarfile.REGTYPE), ("apt/../outside", tarfile.REGTYPE),
            ("downloads/old.zip", tarfile.REGTYPE),
            ("apt//a", tarfile.REGTYPE), ("apt/a\\b", tarfile.REGTYPE),
            ("/index.html", tarfile.REGTYPE), ("other/file", tarfile.REGTYPE),
            ("apt/dir", tarfile.DIRTYPE), ("apt/link", tarfile.SYMTYPE),
            ("apt/link", tarfile.LNKTYPE), ("apt/pipe", tarfile.FIFOTYPE),
        ]:
            self.archive(name, kind=kind)
            with self.subTest(name=name, kind=kind), self.assertRaises(ValueError):
                self.stage()
            self.site.rmdir()
        self.archive("index.html", "index.html")
        with self.assertRaises(FileExistsError):
            self.stage()
        self.scope["LIMIT"] = 7
        self.archive("index.html", "apt/two")
        with self.assertRaisesRegex(ValueError, "容量"):
            self.scope["extract"](io.BytesIO(self.payload), self.site.parent / "budget")

    def test_deploy_after_approval_rechecks_latest_and_snapshot(self):
        deploy = PAGES.split("\n  deploy:")[1]
        source = textwrap.dedent(deploy.split("python3 -I - <<'PY'\n")[1].split("\n          PY")[0])
        parsed = ast.parse(source)
        self.assertEqual(ast.unparse(parsed.body.pop()), "confirm(os.environ, public)")
        scope = {}
        exec(compile(parsed, "deploy", "exec"), scope)

        def read(path):
            if path == "latest":
                return self.release
            self.assertEqual(path, "25/assets?per_page=100")
            return self.release["assets"]

        scope["confirm"](self.env, read)
        self.release["id"] = 26
        with self.assertRaisesRegex(ValueError, "过期"):
            scope["confirm"](self.env, read)
        self.release["id"] = 25
        self.release["assets"][-1]["digest"] = "sha256:" + "0"*64
        with self.assertRaisesRegex(ValueError, "快照"):
            scope["confirm"](self.env, read)

    def test_redirect_drops_api_token(self):
        request = self.scope["Request"]("https://api.github.com/repos/fixture/downloads/releases/assets/65")
        request.add_unredirected_header("Authorization", "Bearer synthetic")
        redirect = self.scope["AssetRedirect"]().redirect_request
        redirected = redirect(request, None, 302, "found", {}, "https://release-assets.githubusercontent.com/a")
        self.assertFalse(redirected.has_header("Authorization"))
        for url in ("https://example.invalid/", "http://release-assets.githubusercontent.com/a"):
            with self.assertRaises(ValueError):
                redirect(request, None, 302, "found", {}, url)

if __name__ == "__main__":
    unittest.main()
