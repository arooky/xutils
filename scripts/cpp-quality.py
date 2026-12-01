#!/usr/bin/env python3
"""在当前 x64 平台构建并实跑 C++ 质量门禁。"""
import argparse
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


def run(args, **kwargs):
    print(shlex.join(list(map(str, args))), flush=True)
    return subprocess.run(args, cwd=SOURCE, check=True, **kwargs)


def check_suite(planned, actual, linux, sanitized):
    expected = {tool + "_tests" for tool in TOOLS}
    expected.add("encx_atomic_failure_tests")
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


def gate(args):
    linux = sys.platform.startswith("linux")
    if (not linux and os.name != "nt") or platform.machine().lower() not in ("amd64", "x86_64"):
        raise ValueError("本门禁只支持原生 Windows/Linux x64")
    sanitized = args.profile == "linux-sanitizers"
    if sanitized and not linux:
        raise ValueError("ASan+UBSan 门禁要求 Linux")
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
    report = Path(tempfile.mkdtemp(prefix="quality-", dir=build))
    print(f"本次报告目录 {report}", flush=True)
    if sanitized:
        commands = json.loads((build / "compile_commands.json").read_bytes())
        if not commands or any("-fsanitize=address,undefined" not in item["command"].split() for item in commands):
            raise ValueError("项目编译单元缺少 ASan+UBSan 插桩")
    run_tests(build, config, report, linux, sanitized)
    if config == "Release":
        exe = build / "apps/hashx" / ("hashx" if linux else "hashx.exe")
        run([sys.executable, "-E", ROOT / "xutils-cpp/tests/hashx/acceptance.py", "--executable", exe,
             "--repo", ROOT, "--out", report / "hashx", "--resource"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=("quality-debug", "release", "linux-sanitizers"))
    parser.add_argument("--build-dir", type=Path, required=True, help="当前配置专属 Ninja 构建目录")
    parser.add_argument("--deps-dir", type=Path, help="同任务、同平台的私有 vcpkg 目录")
    parser.add_argument("--bash", type=Path, help="用于补全测试的本平台 Bash")
    try:
        gate(parser.parse_args())
    except subprocess.CalledProcessError as error:
        return error.returncode if error.returncode > 0 else 1
    except (ValueError, OSError, ET.ParseError) as error:
        print(str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
