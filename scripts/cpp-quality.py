#!/usr/bin/env python3
"""在当前 x64 平台构建并实跑 C++ 质量门禁。"""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import platform
import shlex
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "xutils-cpp"
TOOLS = ("hashx", "headx", "encx", "proctree", "watchfile", "pidofx", "ownx")
_version_spec = importlib.util.spec_from_file_location('version_index', ROOT / 'scripts/version-index.py')
versions = importlib.util.module_from_spec(_version_spec)
_version_spec.loader.exec_module(versions)


def run(args, **kwargs):
    print(shlex.join(list(map(str, args))), flush=True)
    return subprocess.run(args, cwd=SOURCE, check=True, **kwargs)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def release_smoke(build, report):
    artifacts = []
    for tool in TOOLS:
        folder = build / "apps" / tool
        binary = folder / (tool + (".exe" if os.name == "nt" else ""))
        before = digest(binary)
        for option in ("version", "help"):
            with (report / f"{tool}-{option}.stdout").open("wb") as out, (report / f"{tool}-{option}.stderr").open("wb") as err:
                run([binary, "--" + option], stdout=out, stderr=err)
        issues = []
        expected_version = versions.extract(tool, 'cpp',
            (SOURCE / "apps" / tool / "CMakeLists.txt").read_text(encoding="utf-8-sig"), issues)
        if issues or (report / f"{tool}-version.stdout").read_text(encoding="utf-8").strip() != tool + " " + expected_version:
            raise ValueError(f"{tool} 产物版本与构建来源不符")
        if (report / f"{tool}-help.stdout").stat().st_size < 100:
            raise ValueError(f"{tool} 帮助输出缺失")
        smoke_report = report / f"{tool}-smoke.json"
        with (report / f"{tool}-smoke.stdout").open("wb") as out, (report / f"{tool}-smoke.stderr").open("wb") as err:
            run(["pwsh", "-NoProfile", "-File", ROOT / "scripts/smoke.ps1", "-Tool", tool,
                 "-Json", "-ReportPath", smoke_report, "-BinariesRoot", folder], stdout=out, stderr=err)
        data = json.loads(smoke_report.read_bytes())
        counts = data["summary"]
        if (data["tool"] != tool or Path(data[tool]).resolve() != binary or digest(binary) != before
                or counts["failed"] != 0 or counts["skipped"] != 0 or counts["passed"] <= 0):
            raise ValueError(f"{tool} smoke 来源、实跑或结果不符合要求")
        artifacts.append(dict(tool=tool, version=expected_version, sha256=before, summary=counts,
                              dlls={path.name: digest(path) for path in folder.glob("*.dll")}))
    (report / "artifacts.json").write_text(json.dumps(artifacts, ensure_ascii=False, indent=2), encoding="utf-8")


def check_suite(planned, actual, linux, sanitized):
    expected = {tool + "_tests" for tool in TOOLS}
    expected.update(("encx_atomic_failure_tests", "encx_backup_plan"))
    expected.add("pidofx_command_line")
    expected.update(("watchfile_help_tasks", "watchfile_prepared_diff", "watchfile_then_control", "watchfile_overflow"))
    for tool in ("hashx", "headx"):
        expected.update((tool + "_completion_tests", tool + "_bash_completion_tests"))
    for mode in ("limited", "full", "json", "quiet", "dot", "pretty", "human", "mixed", "ancestors", "duplicate"):
        expected.add("proctree_deep_" + mode)
    if linux:
        expected.add("encx_read_race_tests")
    if sanitized:
        expected.update(("sanitizer_clean", "sanitizer_asan", "sanitizer_ubsan"))
    missing = expected - planned
    if missing:
        raise ValueError(f"缺少必需 CTest：{sorted(missing)}")
    cases = actual.findall("testcase")
    ran = {case.attrib["name"] for case in cases if case.get("status") == "run"
           and not any(case.find(tag) is not None for tag in ("failure", "error", "skipped"))}
    if ran != planned or len(cases) != len(planned):
        raise ValueError(f"CTest 实跑与登记不符：{sorted(planned ^ ran)}")


def run_tests(build, config, report, linux, sanitized):
    ctest = ["ctest", "--test-dir", build, "-C", config]
    listing = run(ctest + ["--show-only=json-v1"], stdout=subprocess.PIPE)
    (report / "tests.json").write_bytes(listing.stdout)
    planned = {test["name"] for test in json.loads(listing.stdout)["tests"]}
    env = os.environ.copy()
    if sanitized:
        # 子进程的双流可能由产品测试捕获，即使父测试返回成功也要检查运行库原件。
        env["ASAN_OPTIONS"] = f"halt_on_error=1:detect_leaks=1:log_path={report}/diagnostic-asan"
        env["UBSAN_OPTIONS"] = f"halt_on_error=1:print_stacktrace=1:log_path={report}/diagnostic-ubsan"
        env["XUTILS_UBSAN_REPORT"] = str(report / "diagnostic-ubsan-hook")
        env.pop("LSAN_OPTIONS", None)
    try:
        run(ctest + ["--output-on-failure", "--no-tests=error", "--timeout", "300",
                     "--output-junit", report / "ctest.xml"], env=env)
    finally:
        log = build / "Testing/Temporary/LastTest.log"
        if log.is_file():
            shutil.copyfile(log, report / "LastTest.log")
    if list(report.glob("diagnostic-*")):
        raise ValueError(f"测试子进程出现 sanitizer 报告，请检查 {report}")
    check_suite(planned, ET.parse(report / "ctest.xml").getroot(), linux, sanitized)


def gate(args, report=None):
    linux = sys.platform.startswith("linux")
    if (not linux and os.name != "nt") or platform.machine().lower() not in ("amd64", "x86_64"):
        raise ValueError("本门禁只支持原生 Windows/Linux x64")
    sanitized = args.profile == "linux-sanitizers"
    if sanitized and not linux:
        raise ValueError("ASan+UBSan 门禁要求 Linux")
    if args.smoke and args.profile != "release":
        raise ValueError("发布 smoke 只接受普通 Release 配置")
    build = args.build_dir.resolve()
    cache = args.deps_dir.resolve() if args.deps_dir else build / "deps"
    config = "Release" if args.profile == "release" else "Debug"
    configure = ["cmake", "--preset", args.profile, "-B", build,
                 "-DVCPKG_TARGET_TRIPLET=" + ("x64-linux" if linux else "x64-windows"),
                 "-DVCPKG_INSTALLED_DIR=" + str(cache / "installed"),
                 f"-DVCPKG_INSTALL_OPTIONS=--x-buildtrees-root={cache / 'buildtrees'};--x-packages-root={cache / 'packages'}"]
    if args.bash:
        if not args.bash.is_file():
            raise ValueError("指定 Bash 文件不存在")
        configure += ["-D" + tool + "_BASH=" + str(args.bash.resolve()) for tool in ("HASHX", "HEADX")]
    if not (Path(os.environ.get("VCPKG_ROOT", "")) / "scripts/buildsystems/vcpkg.cmake").is_file():
        raise ValueError("请设置 VCPKG_ROOT 到已核实的 vcpkg")
    # 夹具生成器同时用于命令级测试和真实 smoke。
    run(["pwsh", "-NoProfile", "-File", ROOT / "samples/generate.ps1"])
    run(configure)
    run(["cmake", "--build", build])
    report = report or Path(tempfile.mkdtemp(prefix="quality-", dir=build))
    print(f"本次报告目录 {report}", flush=True)
    if sanitized:
        commands = json.loads((build / "compile_commands.json").read_bytes())
        if not commands or any("-fsanitize=address,undefined" not in item["command"].split() for item in commands):
            raise ValueError("项目编译单元缺少 ASan+UBSan 插桩")
    run_tests(build, config, report, linux, sanitized)
    for name in ("CMakeCache.txt", "compile_commands.json", "vcpkg-manifest-install.log"):
        if (build / name).is_file():
            shutil.copyfile(build / name, report / name)
    if sanitized:
        run([sys.executable, ROOT / "scripts/tests/cpp-quality.Tests.py", "--probe",
             build / "tests/quality/xutils_sanitizer_control"])
    if config == "Release":
        exe = build / "apps/hashx" / ("hashx" if linux else "hashx.exe")
        run([sys.executable, "-E", ROOT / "xutils-cpp/tests/hashx/acceptance.py", "--executable", exe,
             "--repo", ROOT, "--out", report / "hashx", "--resource"])
    if args.smoke:
        release_smoke(build, report)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=("quality-debug", "release", "linux-sanitizers"))
    parser.add_argument("--build-dir", type=Path, required=True, help="当前配置专属 Ninja 构建目录")
    parser.add_argument("--deps-dir", type=Path, help="同任务、同平台的私有 vcpkg 目录")
    parser.add_argument("--bash", type=Path, help="用于补全测试的本平台 Bash")
    parser.add_argument("--report-dir", type=Path, help="全新证据目录，含可复查原件清单")
    parser.add_argument("--smoke", action="store_true", help="普通 Release 追加七工具版本、帮助和严格 smoke")
    args = parser.parse_args()
    report = None
    result = dict(schema=1, passed=False, profile=args.profile, platform=platform.system().lower())
    code = 0
    try:
        result["sha"] = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT).decode().strip()
        if args.report_dir:
            requested_report = args.report_dir.resolve()
            requested_report.mkdir(parents=True, exist_ok=False)
            report = requested_report
        report = gate(args, report)
        result["passed"] = True
    except subprocess.CalledProcessError as error:
        result["reason"] = str(error)
        code = error.returncode if error.returncode > 0 else 1
    except (ValueError, OSError, KeyError, TypeError, ET.ParseError) as error:
        result["reason"] = str(error)
        print(str(error), file=sys.stderr)
        code = 1
    if report is not None and report.is_dir():
        result["files"] = {path.relative_to(report).as_posix(): digest(path)
                           for path in sorted(report.rglob("*")) if path.is_file() and path.name != "report.json"}
        (report / "report.json").write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return code


if __name__ == "__main__":
    sys.exit(main())
