"""离线检查交付审核工作流，用模拟响应运行与远端相同的来源校验。"""
import ast
from copy import deepcopy
from datetime import date
import hashlib
import io
import json
import os
import tarfile
from pathlib import Path
import re
import subprocess
import tempfile
import textwrap
import unittest

ROOT = Path(__file__).resolve().parents[2]
WORKFLOW = (ROOT / ".github/workflows/release.yml").read_text(encoding="utf-8")
CI = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")


def validator():
    # 只编译纯校验函数，不运行令牌读取、文件操作或网络请求。
    code = textwrap.dedent(WORKFLOW.split("python -I - <<'PY'\n", 1)[1].split("\n          PY", 1)[0])
    parsed = ast.parse(code)
    parsed.body = [item for item in parsed.body
                   if isinstance(item, ast.FunctionDef) and item.name in ("require", "validate")]
    scope = {"date": date, "re": re}
    exec(compile(parsed, "release.yml", "exec"), scope)
    return scope["validate"]


class ReviewWorkflow(unittest.TestCase):
    def setUp(self):
        self.validate = validator()
        self.config = dict(source_id=735, owner_id=222)
        self.env = dict(GITHUB_REPOSITORY_ID="735", GITHUB_REPOSITORY_OWNER_ID="222",
                        GITHUB_SHA="a" * 40, MODE="preview", SUITE_DATE="2026.12.13",
                        CANDIDATE_RUN="312", DIGEST="b" * 64)
        repo = dict(id=735, owner=dict(id=222), private=True, fork=False)
        path = ".github/workflows/ci.yml"
        self.run_info = dict(id=312, event="workflow_dispatch", status="completed", conclusion="success",
                             workflow_id=77, path=path, repository=repo, head_repository=deepcopy(repo),
                             head_branch="master", head_sha="a" * 40)
        self.artifact = dict(id=7654, name="portable-release", expired=False,
                             workflow_run=dict(id=312, repository_id=735, head_repository_id=735,
                                               head_branch="master", head_sha="a" * 40))
        self.workflow = dict(id=77, path=path)
        self.result = dict(total_count=1, artifacts=[self.artifact])
        self.responses = {
            "workflows/ci.yml": self.workflow,
            "runs/312": self.run_info,
            "runs/312/artifacts?name=portable-release&per_page=2": self.result,
        }

    def check(self):
        return self.validate(self.env, self.config, self.responses.__getitem__)

    def test_pinned_candidate(self):
        self.assertEqual(self.check(), 7654)
        self.env["MODE"] = "prepare"
        self.assertEqual(self.check(), 7654)

    def test_invalid_input_fails_before_api(self):
        for name, bad in [("GITHUB_REPOSITORY_ID", "123"), ("GITHUB_REPOSITORY_OWNER_ID", "123"),
                          ("MODE", "publish"), ("CANDIDATE_RUN", "../other"), ("CANDIDATE_RUN", "0"),
                          ("GITHUB_SHA", "master"), ("DIGEST", "a" * 64 + "\nunsafe=1"),
                          ("SUITE_DATE", "2026.02.10"), ("SUITE_DATE", "2026.2.30")]:
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.validate(dict(self.env, **{name: bad}), self.config, self.fail)

    def test_every_source_binding_is_required(self):
        for block, changes in [
            (self.workflow, dict(id=12, path="another.yml")),
            (self.run_info, dict(id=12, event="push", head_branch="topic", head_sha="f" * 40,
                                 status="in_progress", conclusion="failure", path=".github/workflows/fork.yml")),
            (self.run_info["repository"], dict(id=13, owner=dict(id=14), private=False, fork=True)),
            (self.run_info["head_repository"], dict(id=13, owner=dict(id=14), private=False, fork=True)),
            (self.artifact, dict(expired=True, id="7654\nanother=true", name="another")),
            (self.artifact["workflow_run"], dict(id=7, repository_id=43, head_repository_id=13,
                                                  head_sha="5" * 40, head_branch="test")),
            (self.result, dict(total_count=2, artifacts=[])),
        ]:
            for key, value in changes.items():
                old = block[key]
                try:
                    block[key] = value
                    with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                        self.check()
                finally:
                    block[key] = old
        self.result.update(total_count=2, artifacts=[self.artifact, deepcopy(self.artifact)])
        with self.assertRaises(ValueError):
            self.check()

    def test_manual_private_read_only(self):
        self.assertIn("\non:\n  workflow_dispatch:\n    inputs:", WORKFLOW)
        self.assertIn("options: [preview, prepare]\n        default: preview", WORKFLOW)
        self.assertIn("permissions:\n  contents: read\n  actions: read", WORKFLOW)
        self.assertEqual(WORKFLOW.count("permissions:"), 1)
        for token in ("push:", "pull_request:", "workflow_run:", ": write", "publish.py", "gh release",
                      "git push", "continue-on-error", "upload-pages-artifact"):
            self.assertNotIn(token, WORKFLOW)
        self.assertNotIn("release.yml", CI)
        self.assertNotIn("workflow_dispatches", CI)
        self.assertIn('test "$GITHUB_REF" = refs/heads/master', WORKFLOW)
        self.assertIn('test "$PRIVATE" = true', WORKFLOW)
        self.assertIn('test "$FORK" = false', WORKFLOW)
        self.assertIn("open('distribution.toml', 'rb')", WORKFLOW)
        self.assertIn("persist-credentials: false", WORKFLOW)
        self.assertIn("build_opener(NoRedirect)", WORKFLOW)
        self.assertIn("artifact-ids: ${{ needs.verify.outputs.artifact_id }}", WORKFLOW)
        self.assertIn("run-id: ${{ inputs.candidate_run }}", WORKFLOW)
        self.assertEqual(WORKFLOW.count("needs: verify"), 2)
        self.assertEqual(WORKFLOW.count("runs-on: ubuntu-24.04"), 3)
        self.assertEqual(WORKFLOW.count("uses: actions/upload-artifact@"), 1)
        for token in ("name: review", "path: ${{ runner.temp }}/review/", "retention-days: 3",
                      "include-hidden-files: false", "if-no-files-found: error"):
            self.assertIn(token, WORKFLOW)
        packages = CI.split("\n  packages:", 1)[1].split("\n  consumer:", 1)[0]
        self.assertLess(packages.index("portable-release.py"), packages.index("sha256sum portable/SHA256SUMS"))
        self.assertIn("GITHUB_STEP_SUMMARY", packages)

    def test_signing_is_isolated(self):
        preview, prepare = WORKFLOW.split("\n  prepare:", 1)
        for forbidden in ("secrets.", "--production", "xutils-signing", "XUTILS_APT_KEY"):
            self.assertNotIn(forbidden, preview)
        self.assertIn("if: inputs.action == 'preview'", preview)
        self.assertIn("if: inputs.action == 'prepare'\n    environment: xutils-signing", prepare)
        self.assertLess(prepare.index("- *digest"), prepare.index("secrets.XUTILS_APT_KEY"))
        self.assertLess(prepare.index("trap cleanup EXIT"), prepare.index("--import"))
        self.assertLess(prepare.index("unset XUTILS_APT_KEY"), prepare.index("--import"))
        self.assertLess(prepare.index("--production"), prepare.index("- *upload"))
        for task in (preview, prepare):
            self.assertIn("python -B scripts/delivery.py preview", task)
            self.assertIn('--date "$SUITE_DATE" --sha256 "$DIGEST" --registry-sha256 "$REGISTRY_DIGEST" '
                          '--out "$RUNNER_TEMP/review"', task)

    def test_registry_digest_optional_and_checked_before_download(self):
        field = WORKFLOW.split("      registry_sha256:", 1)[1].split("      candidate_run:", 1)[0]
        self.assertIn("type: string", field)
        self.assertIn("required: false", field)
        self.assertEqual(WORKFLOW.count("${{ inputs.registry_sha256 }}"), 1)
        self.assertIn("REGISTRY_DIGEST: ${{ inputs.registry_sha256 }}", WORKFLOW)
        self.assertLess(WORKFLOW.index('test -z "$REGISTRY_DIGEST"'), WORKFLOW.index("id: source"))
        self.assertIn('test -z "$REGISTRY_DIGEST" || [[ "$REGISTRY_DIGEST" =~ ^[0-9a-f]{64}$ ]]', WORKFLOW)
        self.assertEqual(WORKFLOW.count('--registry-sha256 "$REGISTRY_DIGEST"'), 2)

    @unittest.skipUnless(os.name == "posix", "Linux CI 验证 Bash 拒绝非法登记摘要")
    def test_registry_gate_and_preview_arguments(self):
        gate = WORKFLOW.split("        run: |\n", 1)[1].split("      - &checkout", 1)[0]
        preview = WORKFLOW.split("  preview:\n", 1)[1].split("        run: |\n", 2)[2].split("      - &upload", 1)[0]
        env = dict(PATH="/usr/bin:/bin", PRIVATE="true", FORK="false", GITHUB_EVENT_NAME="workflow_dispatch",
                   GITHUB_REF="refs/heads/master", RUNNER_TEMP="/tmp/unused", SUITE_DATE="2026.12.13", DIGEST="b" * 64)
        for digest in ("", "a1" * 32, "A" * 64, "a" * 63, "a" * 65, "a" * 64 + "\n", "a" * 63 + "!"):
            env["REGISTRY_DIGEST"] = digest
            accepted = digest in ("", "a1" * 32)
            with self.subTest(digest=digest):
                result = subprocess.run(["bash", "-e", "-c", textwrap.dedent(gate)], env=env, timeout=5)
                self.assertEqual(result.returncode == 0, accepted)
                if accepted:
                    stub = 'python() { printf "%s\\n" "$@"; }\n'
                    args = subprocess.check_output(["bash", "-eu", "-c", stub + textwrap.dedent(preview)],
                                                   env=env, text=True, timeout=5).splitlines()
                    self.assertEqual(args[args.index("--registry-sha256") + 1], digest)
                    self.assertNotIn("--production", args)

    @unittest.skipUnless(os.name == "posix", "Linux CI 执行 Bash 清理负例")
    def test_signing_cleanup_on_import_or_build_failure(self):
        body = WORKFLOW.split("\n  prepare:", 1)[1].split("        run: |\n", 1)[1].split("      - *upload", 1)[0]
        stubs = """
gpg() { test -z "${XUTILS_APT_KEY+x}" && test -d "$GNUPGHOME" && cat >/dev/null && return "$IMPORT"; }
gpgconf() { test -d "$GNUPGHOME" && printf 'cleanup'; }
python() {
  test -z "${XUTILS_APT_KEY+x}" && test -d "$GNUPGHOME" &&
  test "${10}" = --registry-sha256 && test "${11}" = "$REGISTRY_DIGEST" &&
  test "${14}" = --production && return "$BUILD"
}
"""
        with tempfile.TemporaryDirectory() as temp:
            for fail_import, fail_build, registry in [(0, 0, ""), (0, 0, "c" * 64), (2, 0, ""), (0, 3, "c" * 64)]:
                env = dict(PATH="/usr/bin:/bin", RUNNER_TEMP=temp, XUTILS_APT_KEY="synthetic",
                           XUTILS_APT_FINGERPRINT="a" * 40, DIGEST="b" * 64, SUITE_DATE="2026.12.13",
                           REGISTRY_DIGEST=registry, IMPORT=str(fail_import), BUILD=str(fail_build))
                result = subprocess.run(["bash", "-c", stubs + textwrap.dedent(body)], env=env,
                                        capture_output=True, timeout=10, text=True)
                self.assertEqual(result.returncode, fail_import or fail_build, result.stderr)
                self.assertEqual(result.stdout, "cleanup")
                self.assertFalse(list(Path(temp).iterdir()))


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
                        GITHUB_EVENT_NAME="workflow_dispatch", DRAFT_ID="25", RUNNER_TEMP=temp.name)
        names = ["xutils-2026.12.13-windows-x64.zip", "xutils-2026.12.13-linux-x64.tar.gz",
                 "SHA256SUMS", "pages-stage.tar"]
        self.release = dict(id=25, tag_name="xutils-v2026.12.13", draft=True,
                            assets=[dict(id=n, name=name, state="uploaded") for n, name in enumerate(names, 1)])
        self.calls = []
        self.archive("index.html", "apt/dists/stable/InRelease", "downloads/tool/1.0.2/a.zip")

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

    def fetch(self, endpoint, media):
        self.calls.append((endpoint, media))
        if endpoint == "25":
            return io.BytesIO(json.dumps(self.release).encode())
        self.assertEqual(endpoint, "assets/4")
        return io.BytesIO(self.payload)

    def stage(self):
        self.scope["stage"](self.env, self.fetch)

    def test_permissions_and_no_source_execution(self):
        self.assertIn("on:\n  workflow_dispatch:", PAGES)
        self.assertIn("REPO = '@REPO@'", PAGES)
        self.assertIn("permissions: {}", PAGES)
        self.assertEqual(PAGES.count("contents: write"), 1)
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

    def test_reads_only_draft_and_bound_asset(self):
        self.stage()
        self.assertEqual(self.calls, [("25", "application/vnd.github+json"), ("assets/4", "application/octet-stream")])
        for name in ("index.html", "apt/dists/stable/InRelease", "downloads/tool/1.0.2/a.zip"):
            path = self.site / name
            self.assertEqual(path.read_bytes(), b"data")
            if os.name == "posix":
                self.assertEqual(path.stat().st_mode & 0o111, 0)
        with self.assertRaises(FileExistsError):
            self.stage()

    def test_input_and_draft_rejected_before_download(self):
        for key, value in [("GITHUB_REF", "refs/heads/dev"), ("GITHUB_REPOSITORY", "other/repo"),
                           ("GITHUB_EVENT_NAME", "push"), ("DRAFT_ID", "25/../1"), ("DRAFT_ID", "0"),
                           ("SITE_SHA256", "A" * 64), ("SITE_SHA256", "a" * 64 + "\n")]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.scope["stage"](dict(self.env, **{key: value}), self.fail)
        valid = deepcopy(self.release)
        for mutation in [dict(id=50), dict(draft=False), dict(draft=1), dict(tag_name="xutils-v2026.2.30"),
                         dict(tag_name="tool-v2026.12.13"), dict(assets=valid["assets"][:3]),
                         dict(assets=valid["assets"] + [valid["assets"][-1]]),
                         dict(assets=valid["assets"][:3] + [dict(valid["assets"][-1], name="other.tar")]),
                         dict(assets=valid["assets"][:3] + [dict(valid["assets"][-1], state="open")])]:
            self.release = dict(valid, **mutation)
            with self.subTest(mutation=mutation), self.assertRaises(ValueError):
                self.stage()
        self.assertTrue(all(endpoint == "25" for endpoint, _ in self.calls))
        self.assertFalse(self.site.exists())

    def test_reject_untrusted_archive_before_extracting(self):
        self.env["SITE_SHA256"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "校验失败"):
            self.stage()
        self.assertFalse(self.site.exists())
        self.release["assets"][-1]["size"] -= 1
        with self.assertRaisesRegex(ValueError, "声明大小"):
            self.stage()
        self.assertFalse(self.site.exists())

    def test_unsafe_members_and_budget(self):
        for name, kind in [
            ("apt/.hidden", tarfile.REGTYPE), ("downloads/../outside", tarfile.REGTYPE),
            ("downloads//a", tarfile.REGTYPE), ("downloads/a\\b", tarfile.REGTYPE),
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
        self.archive("index.html", "downloads/two")
        with self.assertRaisesRegex(ValueError, "容量"):
            self.scope["extract"](io.BytesIO(self.payload), self.site.parent / "budget")

    def test_redirect_drops_api_token(self):
        request = self.scope["Request"]("https://api.github.com/repos/fixture/downloads/releases/assets/4")
        request.add_unredirected_header("Authorization", "Bearer synthetic")
        redirect = self.scope["AssetRedirect"]().redirect_request
        redirected = redirect(request, None, 302, "found", {}, "https://release-assets.githubusercontent.com/a")
        self.assertFalse(redirected.has_header("Authorization"))
        for url in ("https://example.invalid/", "http://release-assets.githubusercontent.com/a"):
            with self.assertRaises(ValueError):
                redirect(request, None, 302, "found", {}, url)

if __name__ == "__main__":
    unittest.main()
