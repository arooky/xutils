"""项目开发入口。例：build whichx，test retryx --dry-run。路径相对仓库根。"""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tomllib
from uuid import uuid4

from ci import CPP, DOTNET, GO, ROOT, dotnet_test_project, go_test_packages, module

STACKS = {"dotnet": DOTNET, "go": GO, "cpp": CPP}
TOOLS = set().union(*STACKS.values())
WORK = ROOT / os.environ.get("XUTILS_DEV_WORK", ".ci-local/dev")
PYTHON = [sys.executable, "-B"]
GO_VERSION = json.loads((ROOT / "scripts/go-quality.json").read_bytes())["goVersion"]


def local_go():
    if not shutil.which("go"):
        return "未找到 go"
    result = subprocess.run(["go", "env", "GOVERSION"], cwd=ROOT / "xutils-go",
                            env=dict(os.environ, GOTOOLCHAIN="local"), timeout=15,
                            capture_output=True, text=True)
    return result.stdout.strip() if not result.returncode else "无法读取 Go 版本"


def check():
    if TOOLS != module("version-index").TOOLS or sum(map(len, STACKS.values())) != len(TOOLS):
        raise ValueError("三栈产品登记与版本索引不一致")
    with (ROOT / "mise.toml").open("rb") as stream:
        tools = tomllib.load(stream)["tools"]
    if "go" + tools["go"] != GO_VERSION:
        raise ValueError("mise.toml 的 Go 版本与 go-quality.json 不一致")
    sdk = module("dotnet-toolchain").policy(ROOT)
    actual = local_go()
    print(f"已核对 {len(TOOLS)} 个工具和项目版本策略。以下为环境信息，未执行构建。")
    print(f"Python {sys.version.split()[0]}（需要 3.12+，mise 选择 {tools['python']}）")
    print(f"Go 需要 {GO_VERSION}，本机 {actual}" + ("，请按 go-quality.md 准备" if actual != GO_VERSION else ""))
    print(f".NET SDK {sdk['sdk']} / runtime {sdk['runtime']}，按需准备到 {WORK / 'dotnet'}")
    for name in ("git", "pwsh", "cmake", "ninja"):
        print(f"{name} = {shutil.which(name) or '未找到'}")
    print(f"VCPKG_ROOT = {os.environ.get('VCPKG_ROOT') or '未设置'}")


def plan(action, target):
    if target == "repository":
        path = WORK / f"repository-{uuid4().hex}"
        runner = PYTHON + ["scripts/regression.py"]
        yield ROOT, runner + ["run", "--profile", target, "--evidence", str(path)]
        yield ROOT, runner + ["verify", "--evidence", str(path)]
        return

    stack = target if target in STACKS else next(s for s, tools in STACKS.items() if target in tools)
    single = target != stack
    if action == "test":
        yield ROOT, ["pwsh", "-NoProfile", "-File", "samples/generate.ps1"]
    if stack == "dotnet":
        driver = PYTHON + ["scripts/dotnet-toolchain.py", "--work", str(WORK / "dotnet")]
        project = ROOT / "xutils-dotnet/XUtils.slnx"
        if single:
            project = DOTNET[target]
            if action == "test":
                project = dotnet_test_project(target)
        yield ROOT, driver + ["prepare"]
        yield ROOT, driver + ["run", "--", action, str(project), "-c", "Release"]
    elif stack == "go":
        if action == "build":
            args = ["-o", "dist/", "./cmd/" + (target if single else "...")]
        elif single:
            args = go_test_packages(target)
        else:
            args = ["./..."]
        yield ROOT / "xutils-go", ["go", action, *args]
    else:
        cpp = ROOT / "xutils-cpp"
        yield cpp, ["cmake", "--preset", "default"]
        # 单品测试仍构建整套辅助程序，避免遗漏独立注册的 CTest 用例。
        targets = ["--target", target] if single and action == "build" else []
        yield cpp, ["cmake", "--build", "--preset", "default", *targets]
        if action == "test":
            pattern = ["-R", f"^{target}_"] if single else []
            yield cpp, ["ctest", "--preset", "default", "--no-tests=error", *pattern]


def main(argv):
    if sys.version_info < (3, 12):
        raise ValueError("开发任务需要 Python 3.12+")
    routes = {"package": ["scripts/delivery.py", "prepare"], "preview": ["scripts/delivery.py", "preview"]}
    if argv and argv[0] in routes:
        return subprocess.run(PYTHON + routes[argv[0]] + argv[1:], cwd=ROOT).returncode

    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    commands.add_parser("check", help="只读核对工具登记、版本策略并显示环境")
    commands.add_parser("sync-apt", help="从 APT 模板更新 README 和安装指南的首次配置步骤")
    commands.add_parser("package", help="生成便携包，参数见 package --help")
    commands.add_parser("preview", help="生成本地交付预览，参数见 preview --help")
    for action in ("build", "test", "build-all"):
        cmd = commands.add_parser(action)
        cmd.add_argument("--dry-run", action="store_true", help="只打印工作目录和参数，不执行")
        if action != "build-all":
            options = set(STACKS) | TOOLS
            if action == "test":
                options.add("repository")
            cmd.add_argument("target", choices=sorted(options))
    args = parser.parse_args(argv)
    if args.action == "sync-apt":
        import delivery
        delivery.sync_apt_docs(write=True)
        return 0
    if args.action == "check":
        check()
        return 0
    targets = list(STACKS) if args.action == "build-all" else [args.target]
    if not args.dry_run and any(t == "go" or t in GO for t in targets):
        actual = local_go()
        if actual != GO_VERSION:
            raise ValueError(f"需要 {GO_VERSION}，本机 {actual}。请按 docs/development/go-quality.md 准备")
    for target in targets:
        for cwd, command in plan("build" if args.action == "build-all" else args.action, target):
            if args.dry_run:
                print(json.dumps({"cwd": str(cwd), "argv": command}, ensure_ascii=False))
                continue
            env = dict(os.environ, GOTOOLCHAIN="local") if command[0] == "go" else None
            result = subprocess.run(command, cwd=cwd, env=env)
            if result.returncode:
                return result.returncode
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        print(f"开发任务失败：{error}", file=sys.stderr)
        sys.exit(1)
