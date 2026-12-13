"""开发任务的离线契约测试。不安装工具、不生成产品、不发布。"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tomllib
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
import dev


class DevelopmentTests(unittest.TestCase):
    def invoke(self, *args, code=0):
        # 仓库根以外，且不依赖 PATH 中已有 mise 或产品编译器。
        env = dict(os.environ, PATH="", XUTILS_DEV_WORK=".ci-local/开发 工作区")
        proc = subprocess.run([sys.executable, "-B", str(ROOT / "scripts/dev.py"), *args],
                              cwd=ROOT / "docs", env=env, capture_output=True,
                              encoding="utf-8", timeout=30)
        self.assertEqual(proc.returncode, code, proc.stderr)
        return proc.stdout

    def test_project_settings(self):
        config = tomllib.loads((ROOT / "mise.toml").read_text(encoding="utf-8"))
        self.assertFalse(config["settings"]["auto_install"])
        self.assertEqual(config["tools"], {"go": dev.GO_VERSION.removeprefix("go"), "python": "3.13"})
        self.assertEqual(config["env"], {"XUTILS_DEV_WORK": "{{config_root}}/.ci-local/dev"})
        self.assertEqual(set(config["tasks"]), {"build", "build-all", "test", "check", "package", "preview"})
        for name, task in config["tasks"].items():
            self.assertEqual(task["run"], "python3 -B scripts/dev.py " + name)
            self.assertEqual(task["run_windows"], "python -B scripts/dev.py " + name)

    def test_cli_outside_root(self):
        self.assertIn("30 个工具", self.invoke("check"))
        for action, project in [("build", "Whichx"), ("test", "Whichx.Tests")]:
            rows = [json.loads(line) for line in self.invoke(action, "whichx", "--dry-run").splitlines()]
            self.assertTrue(all(Path(row["cwd"]) == ROOT for row in rows))
            self.assertIn(str(ROOT / ".ci-local/开发 工作区/dotnet"), rows[-1]["argv"])
            self.assertEqual(Path(rows[-1]["argv"][-3]).name, project + ".csproj")
        self.invoke("build", "../whichx", code=2)

    def test_product_selection(self):
        for name in dev.TOOLS:
            with self.subTest(name=name):
                _, build = list(dev.plan("build", name))[-1]
                _, test = list(dev.plan("test", name))[-1]
                if name in dev.DOTNET:
                    self.assertEqual(Path(build[-3]), dev.DOTNET[name])
                    self.assertTrue(Path(test[-3]).is_file())
                    self.assertEqual(Path(test[-3]).stem.lower(), name + ".tests")
                elif name in dev.GO:
                    self.assertEqual(build[-1], "./cmd/" + name)
                    for item in test[2:]:
                        self.assertTrue((ROOT / "xutils-go" / item.removesuffix("/...")).is_dir())
                    self.assertIn("./internal/" + ("core" if name == "sizex" else name) + "/...", test)
                else:
                    self.assertEqual(build[-2:], ["--target", name])
                    self.assertEqual(test[-2:], ["-R", f"^{name}_"])
                    self.assertIn("--no-tests=error", test)
                    cmake = ROOT / f"xutils-cpp/tests/{name}/CMakeLists.txt"
                    self.assertIn("add_test(NAME " + name + "_", cmake.read_text(encoding="utf-8"))

    def test_all_stacks(self):
        rows = [json.loads(line) for line in self.invoke("build-all", "--dry-run").splitlines()]
        self.assertTrue(any(str(ROOT / "xutils-dotnet/XUtils.slnx") in row["argv"] for row in rows))
        self.assertTrue(any("./cmd/..." in row["argv"] for row in rows))
        self.assertEqual(rows[-1]["argv"], ["cmake", "--build", "--preset", "default"])

    def test_block_before_running(self):
        with patch.object(dev, "local_go", return_value="go0"), patch.object(subprocess, "run") as run:
            with self.assertRaisesRegex(ValueError, "go0"):
                dev.main(["build-all"])
            run.assert_not_called()
        with patch.object(subprocess, "run") as run:
            run.return_value.returncode = 37
            self.assertEqual(dev.main(["build", "whichx"]), 37)
            self.assertEqual(run.call_count, 1)
            self.assertEqual(run.call_args.args[0][-1], "prepare")

    def test_forward_arguments(self):
        for name, route, args in [
            ("package", ["scripts/portable-release.py"], ["--bundle", "a b", "--output", "c d"]),
            ("preview", ["scripts/delivery.py", "preview"],
             ["--portable", "a b", "--out", "c d", "--date", "2026.12.13", "--sha256", "b" * 64]),
        ]:
            with patch.object(subprocess, "run") as run:
                run.return_value.returncode = 3
                self.assertEqual(dev.main([name, *args]), 3)
                run.assert_called_once_with([sys.executable, "-B", *route, *args], cwd=ROOT)


if __name__ == "__main__":
    unittest.main()
