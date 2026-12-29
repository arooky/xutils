#!/usr/bin/env python3
"""质量入口的缺项、用法与子进程失败传播；可附 Linux 插桩夹具。"""
import argparse
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

DRIVER = Path(__file__).resolve().parents[1] / "cpp-quality.py"
spec = importlib.util.spec_from_file_location("cpp_quality", DRIVER)
quality = importlib.util.module_from_spec(spec)
spec.loader.exec_module(quality)


class GateTests(unittest.TestCase):
    def test_strict_smoke_uses_its_own_report_and_rejects_skips(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            old = root / "scripts/smoke-report.json"
            old.parent.mkdir()
            old.write_bytes(b"previous")
            binary = root / "apps/ownx" / ("ownx.exe" if sys.platform == "win32" else "ownx")
            binary.parent.mkdir(parents=True)
            binary.write_bytes(b"fixture")
            (binary.parent / "CMakeLists.txt").write_text('set(OWNX_VERSION_VALUE "1.2.3")\n'
                'target_compile_definitions(ownx PRIVATE OWNX_VERSION="${OWNX_VERSION_VALUE}")\n')

            def fake_run(args, *, stdout, stderr):
                if args[0] == binary:
                    stdout.write(b"ownx 1.2.3" if args[1] == "--version" else b"h"*120)
                else:
                    output = args[args.index("-ReportPath")+1]
                    self.assertEqual(output, root / "ownx-smoke.json")
                    output.write_text(json.dumps(dict(tool="ownx", ownx=str(binary),
                                                      summary=dict(passed=1, failed=0, skipped=1))))

            with patch.multiple(quality, TOOLS=("ownx",), ROOT=root, SOURCE=root, run=fake_run):
                with self.assertRaisesRegex(ValueError, "smoke"):
                    quality.release_smoke(root, root)
            self.assertEqual(old.read_bytes(), b"previous")
            self.assertTrue((root / "ownx-smoke.json").is_file())

    def test_release_version_uses_active_tool_declaration_and_rejects_invalid_source(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            folder = root / 'apps/ownx'
            folder.mkdir(parents=True)
            binary = folder / ('ownx.exe' if sys.platform == 'win32' else 'ownx')
            binary.write_bytes(b'fixture')
            declaration = 'set(OWNX_VERSION_VALUE "1.2.3")\n'
            injection = 'target_compile_definitions(ownx PRIVATE OWNX_VERSION="${OWNX_VERSION_VALUE}")\n'

            def fake_run(args, *, stdout, stderr):
                if args[0] == binary:
                    stdout.write(b'ownx 1.2.3' if args[1] == '--version' else b'h' * 120)
                else:
                    args[args.index('-ReportPath')+1].write_text(json.dumps(dict(
                        tool='ownx', ownx=str(binary), summary=dict(passed=1, failed=0, skipped=0))))

            for source, valid in [
                ('# set(OWNX_VERSION_VALUE "0.0.1")\n' + declaration + injection, True),
                ('set(OTHER_VERSION_VALUE "9.9.9")\n' + declaration + injection, True),
                (declaration * 2 + injection, False),
                (declaration, False),
                (declaration.replace('1.2.3', '1.2.4') + injection, False),
            ]:
                with self.subTest(source=source):
                    (folder / 'CMakeLists.txt').write_text(source, encoding='utf-8')
                    with patch.multiple(quality, TOOLS=('ownx',), ROOT=root, SOURCE=root, run=fake_run):
                        if valid:
                            quality.release_smoke(root, root)
                            self.assertEqual(json.loads((root / 'artifacts.json').read_bytes())[0]['version'], '1.2.3')
                        else:
                            with self.assertRaisesRegex(ValueError, '产物版本'):
                                quality.release_smoke(root, root)

    def test_report_directory_is_exclusive(self):
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "report"
            report.mkdir()
            original = report / "report.json"
            original.write_bytes(b"original evidence")
            result = subprocess.run([sys.executable, DRIVER, "release", "--build-dir", directory,
                                     "--report-dir", report], capture_output=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertEqual(original.read_bytes(), b"original evidence")

    def test_failure_report_does_not_claim_success(self):
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "report"
            result = subprocess.run([sys.executable, DRIVER, "quality-debug", "--smoke", "--build-dir", directory,
                                     "--report-dir", report], capture_output=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertFalse(json.loads((report / "report.json").read_bytes())["passed"])

    def test_usage(self):
        for args in (["typo", "--build-dir", "."], ["release"]):
            result = subprocess.run([sys.executable, DRIVER, *args], capture_output=True)
            self.assertEqual(result.returncode, 2)

    def test_missing_tests(self):
        with self.assertRaisesRegex(ValueError, "缺少必需.*encx_backup_plan"):
            quality.check_suite({"hashx_tests"}, ET.Element("testsuite"), True, False)
        with self.assertRaisesRegex(ValueError, "缺少必需.*pidofx_command_line"):
            quality.check_suite({"pidofx_tests"}, ET.Element("testsuite"), False, False)
        with self.assertRaisesRegex(ValueError, "缺少必需.*watchfile_overflow"):
            quality.check_suite({"watchfile_tests"}, ET.Element("testsuite"), False, False)
        with self.assertRaisesRegex(ValueError, "缺少必需.*watchfile_then_control"):
            quality.check_suite({"watchfile_tests", "watchfile_help_tasks", "watchfile_prepared_diff"},
                                ET.Element("testsuite"), False, False)

    def test_empty_ctest(self):
        with tempfile.TemporaryDirectory() as directory:
            build = Path(directory)
            (build / "CTestTestfile.cmake").touch()
            with self.assertRaises(subprocess.CalledProcessError):
                quality.run_tests(build, "Debug", build, False, False)

    def test_failed_ctest(self):
        with tempfile.TemporaryDirectory() as directory:
            build = Path(directory)
            (build / "CTestTestfile.cmake").write_text('add_test(failing cmake -E false)\n', encoding="utf-8")
            with self.assertRaises(subprocess.CalledProcessError) as error:
                quality.run_tests(build, "Debug", build, False, False)
            self.assertNotEqual(error.exception.returncode, 0)


def masked_child(probe, mode, diagnostic):
    # 父进程有意吞掉测试夹具的非零码，要求质量入口仍因子进程的报告而失败。
    with tempfile.TemporaryDirectory() as directory:
        build = Path(directory)
        command = [sys.executable, "-c", "import subprocess,sys; subprocess.run(sys.argv[1:], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)", probe, mode]
        args = " ".join(f"[==[{arg}]==]" for arg in command)
        (build / "CTestTestfile.cmake").write_text(f"add_test(masked {args})\n", encoding="utf-8")
        try:
            quality.run_tests(build, "Debug", build, True, True)
        except ValueError as error:
            if "sanitizer 报告" not in str(error):
                raise
        else:
            raise RuntimeError(f"门禁漏报 {mode}")
        logs = list(build.glob("diagnostic-*"))
        if not any(diagnostic.lower() in log.read_bytes().lower() for log in logs):
            raise RuntimeError(f"报告种类不符：{mode}")
        print(f"负控制 {mode}：CTest 父进程退出 0，质量入口按实际检测报告拒绝")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--probe", type=Path, help="本次 Linux 检测构建中的 xutils_sanitizer_control")
    args = parser.parse_args()
    result = unittest.main(argv=[__file__], exit=False).result
    if not result.wasSuccessful():
        sys.exit(1)
    if args.probe:
        probe = args.probe.resolve(strict=True)
        subprocess.run([probe, "clean"], check=True)
        masked_child(probe, "asan", b"AddressSanitizer: heap-buffer-overflow")
        masked_child(probe, "ubsan", b"signed integer overflow")
