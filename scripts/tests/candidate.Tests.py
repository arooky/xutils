"""在本地模拟 GitHub Actions 的运行状态、工件与下载。"""
import io
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import candidate as c

d = c.d
p = c.p
fixture = d.ci.module("tests/verify-download.Tests").fixture


class CandidateTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        self.out = root / "download"
        self.digest = fixture(root)
        stream = io.BytesIO()
        with zipfile.ZipFile(stream, "w") as archive:
            for path in (root / "release").iterdir():
                archive.write(path, path.name)
        self.raw = stream.getvalue()
        cfg = d.project()
        origin = dict(full_name=cfg["repo"], id=cfg["source_id"], owner=dict(id=cfg["owner_id"]),
                      private=True, fork=False)
        self.run = dict(id=28, repository=origin, head_repository=origin, head_sha="a"*40,
                        head_branch="release", run_attempt=3, event="workflow_dispatch",
                        path=c.WORKFLOW, status="completed", conclusion="success")
        self.item = dict(name="release", id=11, expired=False, size_in_bytes=len(self.raw),
                         digest="sha256:" + p.sha(self.raw), workflow_run=dict(id=28, head_sha="a"*40))

    def request(self, repo, endpoint, size=None):
        if endpoint == "runs/28":
            return self.run
        if endpoint == "runs/28/artifacts?name=release&per_page=2":
            return dict(total_count=1, artifacts=[self.item])
        self.assertEqual((endpoint, size), ("artifacts/11/zip", len(self.raw)))
        return self.raw

    def test_private_rerun_then_offline(self):
        with (patch.object(d, "project", return_value=d.project()), patch.object(d, "TOOLS", {"example"}),
              patch.object(c, "request", self.request)):
            self.assertEqual(c.download(self.out, "28"), self.digest)
            self.item["expired"] = True
            with patch.object(c, "request", side_effect=AssertionError("不应联网")):
                self.assertEqual(d.check(self.out, self.digest)["commit"], "a"*40)

    def test_wrong_source_failed_and_expired(self):
        with patch.object(c, "request", self.request):
            for obj, values in ((self.run, dict(path="other")), (self.run, dict(conclusion="failure")),
                                (self.run, dict(head_sha="b"*40)), (self.run, dict(event="push")),
                                (self.run["repository"], dict(fork=True)), (self.item, dict(expired=True)),
                                (self.item, dict(digest="sha256:"+"f"*64))):
                with patch.dict(obj, values), self.assertRaises(ValueError):
                    c.download(self.out, "28")
                self.assertFalse(self.out.exists())
            with self.assertRaisesRegex(ValueError, "指定摘要"):
                c.download(self.out, "28", "c"*64)
            self.assertFalse(self.out.exists())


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


if __name__ == "__main__":
    unittest.main()
