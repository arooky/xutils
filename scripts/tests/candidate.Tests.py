"""离线核对当前项目仓库的手动候选来源，仅使用模拟 API 数据。"""
from copy import deepcopy
import hashlib
import io
import os
from pathlib import Path
import sys
import tempfile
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
            'repo="fixture/private"\nsource_id=735\nowner_id=222\n', encoding="utf-8")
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

    def test_same_repository_after_opening(self):
        for key in ("repository", "head_repository"):
            self.run_data[key]["private"] = False
        self.assertEqual(c.verify(c.download(self.out, "312", self.pinned), "312", self.pinned)["repository"], self.repo)

    def test_source_and_artifact_identity(self):
        for block, changes in [
            (self.workflow, dict(id=71, path=".github/workflows/ci.yml")),
            (self.run_data, dict(id=12, event="push", head_branch="topic", head_sha="f" * 40, run_attempt=2,
                                 status="in_progress", conclusion="failure", path=".github/workflows/fork.yml")),
            (self.run_data, dict(id=312.0, workflow_id=77.0, run_attempt=True)),
            (self.run_data["repository"], dict(id=13, owner=dict(id=14), private=None, fork=True)),
            (self.run_data["head_repository"], dict(id=13, owner=dict(id=14), private=None, fork=True)),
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


if __name__ == "__main__":
    unittest.main()
