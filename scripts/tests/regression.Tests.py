"""用临时 Git 仓库和本平台真实子进程验收持续回归入口。"""
import argparse
import copy
import hashlib
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import time
import unittest

RUNNER = Path(__file__).resolve().parents[1] / "regression.py"
BASE = dict(id="success", group="合成", purpose="运行真实子进程", trigger="契约变更",
            platforms=["windows", "linux"], prerequisite="Python、Git 与本地临时目录",
            tools=[], inputs={}, argv=["{python}", "probe.py", "success"], timeout_seconds=15, result=None)
PROBE = """import os, subprocess, sys, time, json, hashlib
from pathlib import Path
mode = sys.argv[1]
if mode == 'timer':
    time.sleep(2.5)
    Path(sys.argv[2]).write_text('未被清理')
elif mode == 'timeout':
    subprocess.Popen([sys.executable, __file__, 'timer', sys.argv[2]])
    print('后代已启动', flush=True)
    time.sleep(20)
else:
    os.write(1, bytes([0, 13, 10, 255]))
    os.write(2, '中文错误流'.encode())
    if mode == 'fail': sys.exit(17)
    if mode == 'broken': Path(sys.argv[2]).write_bytes(b'{')
    if mode == 'arg': assert sys.argv[2] == '中文 空格 & $()'
    if mode in ('manifest', 'negative-result'):
        report = Path(sys.argv[2])
        (report.parent/'data.bin').write_bytes(b'child evidence')
        report.write_text(json.dumps(dict(ok=mode=='manifest', sha=subprocess.check_output(['git','rev-parse','HEAD']).decode().strip(), files={'data.bin':hashlib.sha256(b'child evidence').hexdigest()})))
"""


def fixture(root):
    scripts = root / "scripts"
    scripts.mkdir(parents=True)
    shutil.copy2(RUNNER, scripts / "regression.py")
    (root / "probe.py").write_text(PROBE, encoding="utf-8")
    checks = [copy.deepcopy(BASE)]
    for name, fields in [
        ("fail", dict(argv=["{python}", "probe.py", "fail"])),
        ("timeout", dict(argv=["{python}", "probe.py", "timeout", "{evidence}/marker"], timeout_seconds=1)),
        ("missing", dict(tools=["xutils-deliberately-absent-program"])),
        ("external", dict(inputs={"exe": "executable"}, argv=["{python}", "probe.py", "external", "{exe}"])),
        ("inapplicable", dict(platforms=["linux" if os.name == "nt" else "windows"])),
        ("bad-result", dict(result=dict(path="absent.json", key="ok", equals=True))),
        ("broken-result", dict(argv=["{python}", "probe.py", "broken", "{evidence}/result.json"],
                               result=dict(path="result.json", key="ok", equals=True))),
        ("argument", dict(argv=["{python}", "probe.py", "arg", "中文 空格 & $()"])),
        ("manifest", dict(argv=["{python}", "probe.py", "manifest", "{evidence}/result.json"],
                          result=dict(path="result.json", key="ok", equals=True, manifest=True))),
        ("negative-result", dict(argv=["{python}", "probe.py", "negative-result", "{evidence}/result.json"],
                                 result=dict(path="result.json", key="ok", equals=True))),
    ]:
        checks.append({**copy.deepcopy(BASE), **fields, "id": name})
    config = scripts / "regression-checks.json"
    config.write_text(json.dumps(dict(schema=1, checks=checks), ensure_ascii=False), encoding="utf-8")
    for args in (["init", "-q"], ["add", "."],
                 ["-c", "user.name=回归", "-c", "user.email=test@example.invalid",
                  "-c", "commit.gpgSign=false", "commit", "-qm", "建立合成夹具"]):
        subprocess.run(["git", *args], cwd=root, check=True, capture_output=True)
    return config


def cli(root, *args):
    return subprocess.run([sys.executable, str(root / "scripts/regression.py"), *map(str, args)],
                          cwd=root.parent, capture_output=True, timeout=40,
                          env=dict(os.environ, PYTHONUTF8="1", PYTHONDONTWRITEBYTECODE="1"))


class CiSelection(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        runner = runpy.run_path(str(RUNNER))
        cls.select = staticmethod(runner["ci_checks"])
        checks, profiles = runner["catalog"]()
        cls.checks = {c["id"]: c for c in checks}
        cls.full = next(p["checks"] for p in profiles if p["id"] == "ci-contract")

    def test_daily_scope(self):
        self.assertEqual(self.select([]), [])
        self.assertEqual(self.select(["AGENTS.md", ".gitignore"]), [])
        for home in ("README.md", "CHANGELOG.md", "docs/user/README.md", "docs/user/tasks.md",
                     "docs/development/README.md", "docs/workflow/distribution.md"):
            self.assertEqual(self.select([home]), ["delivery"])
        self.assertEqual(self.select(["docs/tools/hashx.md"]), ["version-source", "delivery"])
        self.assertEqual(self.select(["xutils-dotnet/src/Pathx/Program.cs"]), ["version-source"])
        self.assertEqual(self.select(["xutils-go/internal/cliio/io.go", "xutils-cpp/apps/hashx/src/main.cpp"]),
                         ["version-source", "cli-versions"])
        self.assertEqual(self.select(["docs/user/install.md", "docs/distribution/index.html.in",
                                      "docs/user/tools/linex.md", "docs/schemas/linex-output.schema.json"]), ["delivery"])
        self.assertEqual(self.select(["scripts/tests/dev.Tests.py", "mise.toml"]), ["dev"])
        self.assertEqual(self.select(["scripts/tests/candidate.Tests.py"]), ["candidate"])
        self.assertEqual(self.select(["scripts/candidate.py"]), ["delivery", "candidate"])
        self.assertEqual(self.select(["scripts/linux-x64.tsv"]), ["package-index-linux", "package-index"])
        self.assertEqual(self.select(["scripts/channels/windows.py"]), ["windows-channel", "delivery"])
        self.assertEqual(self.select(["scripts/tests/scoop-lifecycle.ps1"]), ["windows-channel", "delivery"])
        self.assertEqual(self.select(["scripts/tests/apt-lifecycle.sh"]), ["linux-channel", "delivery"])

    def test_policy_and_shared_inputs(self):
        for path, expected in {
            "global.json": "dotnet-checkout dotnet-preparation",
            "xutils-dotnet/Directory.Build.targets": "version-contract dotnet-preparation",
            "scripts/go-quality.json": "go-parser dev", "xutils-cpp/vcpkg.json": "cpp-contract",
            "scripts/version-index.py": "version-contract version-source cli-versions-self verify-download",
            "scripts/tests/portable-release.Tests.py": "portable-release package-index verify-download",
            "scripts/openssl-runtime-paths.patch": "build-paths privacy",
            "scripts/channels/privacy.py": "build-paths privacy ci-contract delivery",
        }.items():
            with self.subTest(path=path):
                selected = self.select([path])
                self.assertLessEqual(set(expected.split()), set(selected))
                self.assertLessEqual(set(selected), self.checks.keys())
                self.assertTrue(set(self.full) - set(selected), '局部输入不应退回完整集合')
        for path in ["scripts/regression.py", "scripts/regression-checks.json", "scripts/new-check.py",
                     ".github/workflows/ci.yml", ".github/actions/toolchain/action.yml"]:
            self.assertEqual(self.select([path]), self.full)

    def test_full_contract_contains_offline_guards(self):
        self.assertEqual(self.select(None), self.full)
        for name in ("portable-release", "dev", "verify-download", "windows-channel", "linux-channel",
                     "delivery", "build-paths", "privacy", "candidate", "package-index",
                     "version-diff", "distribution-delta", "xutils-local"):
            self.assertIn(name, self.full)
            self.assertIn(f"scripts/tests/{name}.Tests.py", self.checks[name]["argv"])
        for platform in ("win", "linux"):
            name = "package-index-" + platform
            self.assertIn(name, self.full)
            self.assertEqual(self.checks[name]["argv"][1:], ["scripts/package-index.py", "--platform", platform + "-x64"])
        for name in self.full:
            self.assertIn("linux", self.checks[name]["platforms"])
            self.assertEqual(self.checks[name]["inputs"], {})
            self.assertNotIn("scripts/regression.py", self.checks[name]["argv"])

    def test_version_and_distribution_checks_are_selected(self):
        for path in ("scripts/xutils-local.py", "scripts/tests/xutils-local.Tests.py"):
            self.assertEqual(self.select([path]), ["xutils-local"])
        for path in ("distribution.toml", "scripts/release-package.py", "scripts/tests/release-setup.Tests.py"):
            self.assertIn("xutils-local", self.select([path]))
        for name in ("version-diff", "distribution-delta"):
            with self.subTest(check=name):
                self.assertIn(name, self.select([f"scripts/tests/{name}.Tests.py"]))
        self.assertEqual(self.select(["scripts/version-diff.py"]), ["version-diff"])
        for path, expected in {
            "scripts/installed-status.py": {"version-contract"},
            "scripts/version-index.py": {"version-diff"},
            "scripts/package-index.py": {"version-diff"},
            "scripts/build-distribution.py": {"distribution-delta"},
            "scripts/consume-distribution.py": {"distribution-delta"},
            "scripts/tests/portable-release.Tests.py": {"version-diff"},
        }.items():
            with self.subTest(path=path):
                self.assertLessEqual(expected, set(self.select([path])))

    def test_checker_self_tests_are_selected_without_products(self):
        for script in ('daily-help', 'daily-examples', 'go-skip-audit'):
            name = script + '-contract'
            with self.subTest(script=script):
                self.assertIn(name, self.full)
                self.assertEqual(self.checks[name]['inputs'], {})
                self.assertEqual(self.checks[name]['tools'], [])
                self.assertEqual(self.checks[name]['argv'], ['{python}', f'scripts/tests/{script}.Tests.py'])
                for suffix in ('.py', '.Tests.py'):
                    self.assertEqual(self.select([f'scripts/tests/{script}{suffix}']), [name])
        self.assertEqual(set(self.select(['scripts/tests/daily-help.json'])),
                         {'daily-help-contract', 'daily-examples-contract'})
        self.assertLessEqual({'cpp-contract', 'execution-boundaries-contract'},
                             set(self.select(['scripts/version-index.py'])))
        self.assertEqual(set(self.select(['scripts/go-quality.py'])), {'go-parser', 'go-skip-audit-contract'})


class RunnerContract(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="xreg-")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / "中文 源码"
        self.config = fixture(self.root)
        self.out = self.root.parent / "验收 原件"

    def invoke(self, expected, *args):
        result = cli(self.root, *args)
        self.assertEqual(result.returncode, expected, (result.stdout, result.stderr))
        return result

    def run_checks(self, expected, *names, extra=()):
        self.invoke(expected, "run", "--check", *names, "--evidence", self.out, *extra)
        return json.loads((self.out / "report.json").read_bytes())

    def profiles(self):
        data = json.loads(self.config.read_bytes())
        data.update(schema=2, profiles=[dict(id="local", purpose="本平台必要集合", trigger="入口变化",
                    checks=["success", "argument", "inapplicable"], limitations=["合成契约，不是产品验收"]),
                    dict(id="foreign", purpose="另一平台", trigger="平台检查", checks=["inapplicable"], limitations=["平台限定"])])
        self.config.write_text(json.dumps(data), encoding="utf-8")

    def save_report(self, report):
        path = self.out / "report.json"
        path.write_text(json.dumps(report), encoding="utf-8")
        (self.out / "report.sha256").write_text(hashlib.sha256(path.read_bytes()).hexdigest(), encoding="ascii")

    def dotnet_fixture(self):
        source = RUNNER.parents[1]
        registered = json.loads((source / "scripts/regression-checks.json").read_bytes())
        checks = {item["id"]: item for item in registered["checks"]}
        profiles = {item["id"]: item for item in registered["profiles"]}
        for name in ("repository", "ci-contract"):
            self.assertIn("dotnet-checkout", profiles[name]["checks"])
            self.assertNotIn("dotnet-build", profiles[name]["checks"])
        self.assertEqual(profiles["dotnet"]["checks"], ["dotnet-checkout", "dotnet-build"])
        self.assertEqual(checks["dotnet-checkout"]["inputs"], {})
        self.assertEqual(checks["dotnet-checkout"]["tools"], ["git"])
        self.assertNotIn("--dotnet", checks["dotnet-checkout"]["argv"])
        self.assertEqual(checks["dotnet-build"]["inputs"], {"dotnet": "executable", "dotnet-cache": "directory"})
        self.assertIn("--sdk-only", checks["dotnet-build"]["argv"])
        # 复制真实登记项和守护到合成仓库；日常集合只保留本次相关项，避免重跑其他栈。
        local_profiles = [dict(profiles[name], checks=["dotnet-checkout"]) for name in ("repository", "ci-contract")]
        local_profiles.append(profiles["dotnet"])
        self.config.write_text(json.dumps(dict(schema=2, checks=[checks[name] for name in profiles["dotnet"]["checks"]],
                                              profiles=local_profiles)), encoding="utf-8")
        for relative in (".gitattributes", "global.json", "scripts/dotnet-sdk.json", "scripts/tests/dotnet-build.Tests.py",
                         "xutils-dotnet/Directory.Build.props", "xutils-dotnet/Directory.Build.targets", "xutils-dotnet/nuget.config"):
            target = self.root / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source / relative, target)

    def test_local_interfaces_are_opt_in(self):
        repo = Path(__file__).resolve().parents[2]
        cfg = json.loads((repo / "scripts/regression-checks.json").read_bytes())
        checks = {row["id"]: row for row in cfg["checks"]}
        profiles = {row["id"]: row["checks"] for row in cfg["profiles"]}
        self.assertEqual(profiles["local-cli"], ["cli-versions", "cli-versions-self"])
        self.assertIn("--self-test", checks["cli-versions-self"]["argv"])
        for name in ("path-pipes", "output-schemas", "task-chains", "structured-fuzz", "daily-examples"):
            self.assertIn(name, profiles["local-interfaces"])
            self.assertEqual(checks[name]["inputs"], {"products": "directory"})
            self.assertNotIn(name, profiles["ci-contract"])
        self.assertEqual(checks["resource-baselines"]["inputs"]["baseline"], "directory")
        self.assertEqual(checks["directory-scale"]["inputs"], {"products": "directory", "baseline": "directory"})
        for profile in ("ci-contract", "local-interfaces"):
            self.assertNotIn("directory-scale", profiles[profile])

    def test_dotnet_catalog_and_light_profile_need_no_sdk(self):
        self.dotnet_fixture()
        plan = json.loads(self.invoke(0, "plan", "--profile", "dotnet").stdout)
        self.assertEqual(plan["coverage"]["required"], ["dotnet-checkout", "dotnet-build"])
        self.assertIn("{dotnet}", plan["checks"][1]["argv"])
        self.assertIn("{dotnet-cache}", plan["checks"][1]["argv"])
        self.assertFalse(self.out.exists())
        self.invoke(0, "run", "--profile", "repository", "ci-contract", "--evidence", self.out)
        report = json.loads((self.out / "report.json").read_bytes())
        self.assertEqual(report["selected"], ["dotnet-checkout"])
        self.assertEqual(report["coverage"]["status"], "complete")
        self.assertEqual({row["id"]: row["status"] for row in report["checks"]},
                         {"dotnet-checkout": "passed", "dotnet-build": "not-run"})
        self.invoke(0, "verify", "--evidence", self.out)
        self.out = self.root.parent / "诊断子集"
        report = self.run_checks(1, "dotnet-checkout", extra=("--profile", "dotnet"))
        self.assertEqual(report["coverage"]["omitted"], ["dotnet-build"])
        self.assertEqual(report["coverage"]["status"], "incomplete")
        self.invoke(1, "verify", "--evidence", self.out)

    def test_dotnet_sdk_missing_inputs_and_bad_host_fail(self):
        self.dotnet_fixture()
        cache = self.root.parent / "SDK 缓存"
        cache.mkdir()
        for index, inputs in enumerate(((), ("--input", "dotnet=" + sys.executable),
                                       ("--input", "dotnet-cache=" + str(cache)),
                                       ("--input", "dotnet=" + str(cache), "--input", "dotnet-cache=" + str(cache)))):
            self.out = self.root.parent / f"缺前提{index}"
            report = self.run_checks(1, "dotnet-build", extra=inputs)
            row = next(row for row in report["checks"] if row["id"] == "dotnet-build")
            self.assertEqual((row["status"], row["exit_code"], row["files"]), ("missing", None, {}))
            self.invoke(1, "verify", "--evidence", self.out)
        self.out = self.root.parent / "错误 SDK host"
        report = self.run_checks(1, "dotnet-build", extra=("--input", "dotnet=" + sys.executable,
                                                          "--input", "dotnet-cache=" + str(cache)))
        row = next(row for row in report["checks"] if row["id"] == "dotnet-build")
        self.assertEqual((row["status"], row["exit_code"]), ("failed", 1))
        self.assertIn("必须使用仓库固定 SDK", (self.out / "dotnet-build/stderr.bin").read_text(encoding="utf-8"))
        self.assertEqual(list(cache.iterdir()), [], "失败后也要清理本次独占缓存")
        self.invoke(1, "verify", "--evidence", self.out)

    def test_dotnet_tool_precondition_and_explicit_sdk_mode(self):
        self.dotnet_fixture()
        data = json.loads(self.config.read_bytes())
        data["checks"][0]["tools"].append("xutils-deliberately-absent-program")
        self.config.write_text(json.dumps(data), encoding="utf-8")
        report = self.run_checks(1, "dotnet-checkout")
        row = next(row for row in report["checks"] if row["id"] == "dotnet-checkout")
        self.assertEqual((row["status"], row["exit_code"]), ("missing", None))
        data["checks"][0]["tools"].remove("xutils-deliberately-absent-program")
        self.config.write_text(json.dumps(data), encoding="utf-8")
        (self.root / ".gitattributes").write_text("* text=auto\n", encoding="utf-8")
        self.out = self.root.parent / "检出契约损坏"
        report = self.run_checks(1, "dotnet-checkout")
        row = next(row for row in report["checks"] if row["id"] == "dotnet-checkout")
        self.assertEqual((row["status"], row["exit_code"]), ("failed", 1))
        self.invoke(1, "verify", "--evidence", self.out)
        script = self.root / "scripts/tests/dotnet-build.Tests.py"
        for arguments in (("--sdk-only",), ("--cache", str(self.root))):
            child = subprocess.run([sys.executable, str(script), *arguments], capture_output=True, timeout=10,
                                   env=dict(os.environ, PYTHONUTF8="1"))
            self.assertEqual(child.returncode, 2, (child.stdout, child.stderr))
            self.assertIn("SDK 守护不能退化", child.stderr.decode("utf-8"))

    def test_list_plan_read_only(self):
        self.assertGreater(len(json.loads(self.invoke(0, "list").stdout)), 1)
        plan = self.invoke(0, "plan", "--check", "timeout", "argument", "--evidence", self.out)
        self.assertEqual(json.loads(plan.stdout)[0]["id"], "timeout")
        self.assertFalse(self.out.exists())

    def test_selected_processes_source_and_bytes(self):
        report = self.run_checks(1, "fail", "argument", "success")
        self.assertEqual(report["selected"], ["fail", "argument", "success"])
        self.assertEqual(report["counts"], dict(passed=2, failed=1, timeout=0, missing=0, inapplicable=0,
                                                **{"not-run": len(report["checks"]) - 3}))
        self.assertFalse(report["dirty"])
        self.assertEqual(report["sha"], subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=self.root).decode().strip())
        rows = {row["id"]: row for row in report["checks"]}
        self.assertEqual(rows["fail"]["exit_code"], 17)
        self.assertEqual(rows["success"]["exit_code"], 0)
        self.assertIsNone(rows["timeout"]["exit_code"])
        for filename, data in (("stdout.bin", bytes([0, 13, 10, 255])), ("stderr.bin", "中文错误流".encode())):
            self.assertEqual((self.out / "fail" / filename).read_bytes(), data)
            self.assertEqual(rows["fail"]["files"][filename], hashlib.sha256(data).hexdigest())
        self.invoke(1, "verify", "--evidence", self.out)
        self.invoke(1, "run", "--check", "success", "--evidence", self.out)

    def test_timeout_owns_descendants(self):
        report = self.run_checks(1, "timeout", "success")
        self.assertEqual((report["counts"]["timeout"], report["counts"]["passed"]), (1, 1))
        self.assertIn("后代已启动", (self.out / "timeout/stdout.bin").read_text(encoding="utf-8"))
        time.sleep(2.7)
        self.assertFalse((self.out / "timeout/marker").exists())

    def test_preconditions_platform_and_external_path(self):
        report = self.run_checks(1, "missing", "external", "inapplicable")
        self.assertEqual((report["counts"]["missing"], report["counts"]["inapplicable"], report["counts"]["passed"]),
                         (2, 1, 0))
        self.out = self.root.parent / "输入验收"
        (self.root / "未提交输入.txt").touch()
        report = self.run_checks(0, "external", extra=("--input", "exe=" + sys.executable))
        self.assertTrue(report["dirty"])
        self.assertIn(sys.executable, next(row for row in report["checks"] if row["id"] == "external")["argv"])

    def test_invalid_selection_and_catalog(self):
        for args in (("run", "--evidence", self.out), ("run", "--check", "--evidence", self.out),
                     ("plan", "--check", "unknown"), ("run", "--check", "success", "success", "--evidence", self.out),
                     ("run", "--check", "success", "--input", "exe=abc", "--evidence", self.out)):
            self.assertNotEqual(cli(self.root, *args).returncode, 0)
            self.assertFalse(self.out.exists())
        for broken in ("{", '{"schema":1,"checks":[]}', '{"schema":1,"schema":1,"checks":[]}',
                       json.dumps(dict(schema=1, checks=[{**BASE, "timeout_seconds": False}]))):
            self.config.write_text(broken, encoding="utf-8")
            self.invoke(1, "list")
            self.invoke(1, "run", "--check", "success", "--evidence", self.out)
            self.assertFalse(self.out.exists())

    def test_corrupt_report_or_stream_fails(self):
        self.run_checks(0, "success")
        self.invoke(0, "verify", "--evidence", self.out)
        stream = self.out / "success/stdout.bin"
        original = stream.read_bytes()
        stream.write_bytes(b"modified")
        self.invoke(1, "verify", "--evidence", self.out)
        stream.write_bytes(original)
        path = self.out / "report.json"
        report = json.loads(path.read_bytes())
        report["schema"] = 1
        for row in report["checks"]:
            del row["result_path"]
        path.write_text(json.dumps(report), encoding="utf-8")
        (self.out / "report.sha256").write_text(hashlib.sha256(path.read_bytes()).hexdigest(), encoding="ascii")
        self.invoke(0, "verify", "--evidence", self.out)
        report.pop("sha")
        path.write_text(json.dumps(report), encoding="utf-8")
        (self.out / "report.sha256").write_text(hashlib.sha256(path.read_bytes()).hexdigest(), encoding="ascii")
        self.invoke(1, "verify", "--evidence", self.out)

    def test_missing_child_report_is_failure(self):
        report = self.run_checks(1, "bad-result", "broken-result", "negative-result")
        for row in report["checks"]:
            if row["id"] in ("bad-result", "broken-result", "negative-result"):
                self.assertEqual((row["status"], row["exit_code"]), ("failed", 0))

    def test_profile_plan_and_complete(self):
        self.profiles()
        self.assertEqual(len(json.loads(self.invoke(0, "list", "--profiles").stdout)), 2)
        plan = json.loads(self.invoke(0, "plan", "--profile", "local").stdout)
        self.assertEqual(plan["coverage"]["required"], ["success", "argument"])
        self.assertEqual(plan["coverage"]["inapplicable"][0]["id"], "inapplicable")
        self.assertFalse(self.out.exists())
        self.invoke(0, "run", "--profile", "local", "--evidence", self.out)
        report = json.loads((self.out / "report.json").read_bytes())
        self.assertEqual(report["selected"], ["success", "argument"])
        self.assertEqual(report["coverage"]["status"], "complete")
        self.invoke(0, "verify", "--evidence", self.out)

    def test_partial_profile_is_incomplete(self):
        self.profiles()
        report = self.run_checks(1, "success", extra=("--profile", "local"))
        self.assertEqual(report["counts"]["passed"], 1)
        self.assertEqual(report["coverage"]["omitted"], ["argument"])
        self.assertEqual(report["coverage"]["status"], "incomplete")
        self.invoke(1, "verify", "--evidence", self.out)

    def test_unknown_empty_and_inapplicable_profiles(self):
        self.profiles()
        for names in (("unknown",), ("foreign",), ("local", "local"), ()):
            self.assertNotEqual(cli(self.root, "run", "--profile", *names, "--evidence", self.out).returncode, 0)
            self.assertFalse(self.out.exists())

    def test_profile_report_cannot_drop_required_items(self):
        self.profiles()
        self.invoke(0, "run", "--profile", "local", "--evidence", self.out)
        original = json.loads((self.out / "report.json").read_bytes())
        for kind in ("required", "selected", "row", "platform"):
            report = copy.deepcopy(original)
            if kind == "required": report["coverage"]["required"].remove("argument")
            if kind == "selected": report["selected"].remove("argument")
            if kind == "row": report["checks"] = [row for row in report["checks"] if row["id"] != "argument"]
            if kind == "platform": report["system"] = "unsupported"
            self.save_report(report)
            self.invoke(1, "verify", "--evidence", self.out)
        self.save_report(original)
        snapshot = self.out / "catalog.json"
        snapshot.write_bytes(snapshot.read_bytes() + b' ')
        self.invoke(1, "verify", "--evidence", self.out)

    def test_manifest_and_child_success_rechecked(self):
        report = self.run_checks(0, "manifest")
        row = next(row for row in report["checks"] if row["id"] == "manifest")
        self.assertIn("data.bin", row["files"])
        child = self.out / "manifest/result.json"
        data = json.loads(child.read_bytes())
        data["ok"] = False
        child.write_text(json.dumps(data), encoding="utf-8")
        row["files"]["result.json"] = hashlib.sha256(child.read_bytes()).hexdigest()
        self.save_report(report)
        self.invoke(1, "verify", "--evidence", self.out)
        data["ok"] = True
        child.write_text(json.dumps(data), encoding="utf-8")
        row["files"]["result.json"] = hashlib.sha256(child.read_bytes()).hexdigest()
        self.save_report(report)
        self.invoke(0, "verify", "--evidence", self.out)
        valid = child.read_bytes()
        data["sha"] = "0" * 40
        child.write_text(json.dumps(data), encoding="utf-8")
        row["files"]["result.json"] = hashlib.sha256(child.read_bytes()).hexdigest()
        self.save_report(report)
        self.invoke(1, "verify", "--evidence", self.out)
        child.write_bytes(valid)
        row["files"]["result.json"] = hashlib.sha256(valid).hexdigest()
        self.save_report(report)
        (self.out / "manifest/data.bin").unlink()
        self.invoke(1, "verify", "--evidence", self.out)

    def test_old_reports_do_not_certify_profiles(self):
        report = self.run_checks(0, "success")
        self.assertEqual(report["coverage"]["status"], "unscoped")
        for schema in (2, 1):
            legacy = copy.deepcopy(report)
            legacy["schema"] = schema
            if schema == 1:
                for row in legacy["checks"]: row.pop("result_path")
            self.save_report(legacy)
            result = json.loads(self.invoke(0, "verify", "--evidence", self.out).stdout)
            self.assertEqual(result["coverage"]["status"], "legacy-selection-only")


def failure_probe(evidence):
    with tempfile.TemporaryDirectory(prefix="xreg-control-") as tmp:
        root = Path(tmp) / "负对照"
        fixture(root)
        child = cli(root, "run", "--check", "fail", "success", "--evidence", evidence.resolve())
        sys.stdout.buffer.write(child.stdout)
        sys.stderr.buffer.write(child.stderr)
        return child.returncode


if __name__ == "__main__":
    if sys.argv[1:2] == ["--failure-probe"]:
        parser = argparse.ArgumentParser(description="运行应当非零的独立负对照")
        parser.add_argument("--failure-probe", type=Path, required=True)
        sys.exit(failure_probe(parser.parse_args().failure_probe))
    unittest.main(verbosity=2)
