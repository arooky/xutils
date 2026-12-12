"""只读审计 Go 双平台门禁、独立实物和有序复验记录。"""
import argparse
from collections import Counter, defaultdict
from dataclasses import dataclass
import hashlib
import json
from pathlib import Path
import re
import sys


PREFIX = "github.com/xutils/xutils-go/internal/"
PLATFORMS = ("windows", "linux")
HEAP = (PREFIX + "logx/core", "TestLargeNoMatchStreamingKeepsLiveHeapBounded")
CATEGORIES = ("platform", "artifact_verified", "artifact_pending", "both_skipped", "unknown")
# 仅在完整包名、测试名、方向、理由同时相符时认可。新增跳过不能靠名称包含 Windows 等字样豁免。
RULES = {}


def rule(platform, packages, name, reason):
    for package in packages.split():
        RULES[(PREFIX + package, name)] = (platform, reason)


rule("windows", "emptyx/core", "TestScanTopLevelPermission", "Windows ACL 无法稳定造出顶层 Lstat 权限失败，跳过")
rule("windows", "emptyx/core", "TestScanPartialPermissionUnix", "Windows ACL 权限夹具不稳定")
rule("windows", "emptyx/core", "TestScanFifoNotEmptyFile",
     "Windows 临时目录无法稳定创建 fifo/socket；非普通文件不报空只在 Unix 实跑")
rule("windows", "recentx/cli emptyx/cli logx/cli cli", "TestUnixParentAfterLink", "Unix 逐段路径解析")
rule("windows", "urlx/cli", "TestCompletionZshConsumer", "Zsh PTY 在 Linux 实跑")
rule("windows", "dnsx/cli waitx/cli driftx/cli retryx/cli", "TestCompletionZshConsumer", "Zsh真实消费在Linux门禁执行")
rule("windows", "cli", "TestSizexCompletionConsumers/zsh", "Zsh PTY 在 Linux 原生验收")
rule("windows", "logx/cli", "TestLogxCompletionConsumers/zsh", "Zsh PTY 在 Linux 原生验收")
rule("windows", "portcheck/cli", "TestExecUnixSignals", "当前平台不是 Unix，无法向进程实发 SIGINT/SIGTERM；130/143 信号链路未验证")
rule("windows", "exitx/cli", "TestRealRunnerUnixSignalExitCode",
     "Windows 的 WaitStatus.Signaled 恒为 false，TerminateProcess 只产生退出码。Go 在 Unix 信号终止时 ExitCode() 返回 -1 "
     "的路径未在本机验证。本测试不把 -1 当成 Windows 状态码，也不套用 128+signal。")
rule("linux", "emptyx/core", "TestMatchExcludeWindowsSlash", "仅 Windows 覆盖 \\ 归一")
rule("linux", "emptyx/core", "TestScanWindowsCaseAndSlashDedup", "大小写与正斜杠去重是 Windows 路径比较")
rule("linux", "emptyx/core", "TestScanSlashOnWindows", "仅 Windows 覆盖 / 分隔符")
rule("linux", "recentx/core", "TestMatchExcludeWindowsSlash", "仅 Windows 覆盖 / 与 \\")
rule("linux", "recentx/core", "TestScanWindowsSlash", "仅 Windows 覆盖 / 与 \\")
rule("linux", "recentx/core", "TestScanCtimeOrder",
     "Unix ctime 是 inode 元数据变更时间，不能设成指定时刻，也不是 birth time。不使用 sleep 伪造先后")
rule("linux", "recentx/cli", "TestWindowsSlashCLI", "仅 Windows")
rule("linux", "logx/core", "TestExpandExcludeWindowsSep", "仅 Windows 验收 \\ glob")
rule("linux", "logx/core", "TestLoadWindowsSlash", "仅 Windows 验收 / 分隔符")
rule("linux", "waitx/core", "TestProbeFileWindowsSeparators", "仅 Windows 路径分隔符")
rule("linux", "exitx/cli", "TestRunWindowsHighBitKeepsSignedView",
     "Unix 进程退出码只有 8 位，os.Exit 不能表达 0xC0000005 / 0xFFFFFFFF。字面量位模式已在全平台测试；这条 run 路径未在 Unix 验证。")
rule("artifact", "exitx/cli", "TestReleaseArtifact",
     "专属Release验收需显式设置EXITX_TEST_BINARY与EXITX_TEST_HELPER；不把内部构建当dist")
rule("artifact", "retryx/cli", "TestArtifact_CompleteContract", "须由发布门禁显式指定 RETRYX_TEST_BINARY")
rule("artifact", "urlx/cli", "TestArtifactAcceptance", "专属产物组须显式设置 URLX_TEST_BINARY；普通module门禁另跑本组")
rule("artifact", "recentx/core", "TestOptimizedProduct", "发布产物矩阵需显式RECENTX_ACCEPT_BINARY；module测试不冒称产物验收")
rule("artifact", "waitx/cli", "TestOptimizedBinaryAcceptance", "优化产物门禁须显式传 WAITX_TEST_BINARY，不以临时调试构建代替")


class Invalid(Exception):
    """仅包含预定义的安全诊断。"""


class Failed(Exception):
    """上游门禁或事件实际失败。"""


def require(condition, message="报告结构无效"):
    if not condition:
        raise Invalid(message)


def distinct(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "重复 JSON 成员")
        result[key] = value
    return result


def load(path):
    require(not str(path).startswith(("//", "\\\\")), "只接受本机报告")
    if not path.exists():
        raise FileNotFoundError()
    require(path.is_file() and not path.is_symlink(), "只接受普通文件")
    result = json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=distinct)
    require(isinstance(result, dict))
    return result


def digest(value, length=64):
    require(isinstance(value, str) and re.fullmatch("[0-9a-f]{%d}" % length, value), "摘要字段格式无效")
    return value


def fingerprint(parts):
    return hashlib.sha256(json.dumps(parts, ensure_ascii=True).encode("ascii")).hexdigest()


def identity(package, name):
    require(all(isinstance(v, str) and v for v in (package, name)), "测试标识无效")
    return package, name


@dataclass
class Evidence:
    platform: str
    scope: str
    passed: set
    skipped: dict
    products: set


def command(report, name):
    require(isinstance(report["commands"], list))
    rows = [c for c in report["commands"] if c["name"] == name]
    require(len(rows) == 1, "缺失或重复的执行记录")
    require(type(rows[0]["exitCode"]) is int)
    if rows[0]["exitCode"] != 0:
        raise Failed()
    return rows[0]


def events(base, relative, sha, counts, skips, platform, scope, products):
    path = base / relative
    if not path.exists():
        raise FileNotFoundError()
    require(path.is_file() and path.resolve().is_relative_to(base.resolve()) and not path.is_symlink(),
            "事件文件须位于报告目录内")
    require(isinstance(counts, dict) and isinstance(skips, list))
    require(set(counts) <= {"pass", "skip"} and all(type(n) is int and n >= 0 for n in counts.values()))
    optimized = scope == "optimized"
    expected = {}
    for entry in skips:
        if optimized:
            require(entry["Action"] == "skip")
            key = identity(entry["Package"], entry["Test"])
        else:
            key = identity(entry["package"], entry["test"])
            require(isinstance(entry["output"], str))
        require(key not in expected, "报告中的跳过项重复")
        expected[key] = entry

    raw = hashlib.sha256()
    passed, skipped, output = set(), set(), defaultdict(list)
    with path.open("rb") as stream:
        for line in stream:
            raw.update(line)
            if not line.strip():
                continue
            event = json.loads(line, object_pairs_hook=distinct)
            action = event["Action"]
            if action in ("fail", "build-fail") or "DATA RACE" in event.get("Output", ""):
                raise Failed()
            if not event.get("Test"):
                continue
            key = identity(event["Package"], event["Test"])
            if action == "output" and key in expected:
                output[key].append(event["Output"])
            if action in ("pass", "skip"):
                require(key not in passed and key not in skipped, "单次门禁出现重复测试终态")
                (passed if action == "pass" else skipped).add(key)
    require(raw.hexdigest() == digest(sha), "事件文件摘要不符")
    require(len(passed) == counts["pass"] > 0 and len(skipped) == counts.get("skip", 0)
            and skipped == expected.keys(), "测试终态与报告的计数或明细不符")
    reasons = {}
    for key in skipped:
        log = "".join(output[key])
        if not optimized:
            require(expected[key]["output"] == log, "跳过事件与报告输出不符")
        messages = re.findall(r"\.go:\d+:\s*([^\r\n]+)", log)
        reasons[key] = messages[0].strip() if len(messages) == 1 else None
    return Evidence(platform, scope, passed, reasons, products)

def check_header(report, platform):
    require(report["platform"].lower().split("-", 1)[0] == platform, "报告平台不匹配")
    if report["status"] == "failed":
        raise Failed()
    require(report["status"] == "passed", "报告未完成")


def module(path, platform):
    report = load(path)
    check_header(report, platform)
    require(report["schema"] == 1 and report["target"] == platform + "/amd64", "不支持的报告版本或目标")
    source = digest(report["source"]["sha"], 40)
    require(report["test"]["excluded"] is None and report["race"]["excluded"] == HEAP[1],
            "普通或 race 排除项变化")
    layers = []
    for scope in ("test", "race"):
        row = report[scope]
        evidence = events(path.parent, scope + ".stdout", command(report, scope)["stdoutHash"],
                          row["counts"], row["skips"], platform, scope, set())
        if scope == "test" and HEAP not in evidence.passed:
            raise Failed()
        layers.append(evidence)
    return source, layers


def optimized(path, platform, source):
    report = load(path)
    check_header(report, platform)
    require(report["sourceSha"] == source, "实物报告提交不一致")
    products = set()
    require(isinstance(report["artifacts"], list) and report["artifacts"], "缺少实物记录")
    for item in report["artifacts"]:
        name = item["tool"]
        require(isinstance(name, str) and name and name not in products and item["sourceSha"] == source,
                "实物身份不一致")
        digest(item["sha256"])
        products.add(name)
    result = command(report, "artifact-tests")
    return events(path.parent, "commands/artifact-tests/stdout.bin", result["files"]["stdout.bin"],
                  report["tests"], report["skips"], platform, "optimized", products)


def classify(layers):
    """按身份去重，分别保留原始观察量和对端通过证据。"""
    skipped = defaultdict(list)
    passed = defaultdict(set)
    observations = []
    for layer in layers:
        slot = layer.platform, layer.scope
        observations.append(dict(platform=layer.platform, scope=layer.scope, passed=len(layer.passed),
                                 skipped=len(layer.skipped)))
        for key in layer.passed:
            # 其他工具的实物验收不能替代当前产品的测试。
            tool = "sizex" if key[0] == PREFIX + "cli" else key[0].removeprefix(PREFIX).split("/")[0]
            if layer.scope != "optimized" or tool in layer.products:
                passed[key].add(slot)
        for key, reason in layer.skipped.items():
            skipped[key].append((slot, reason))

    records = []
    counts = dict.fromkeys(CATEGORIES, 0)
    for key, rows in sorted(skipped.items()):
        slots = {slot for slot, _ in rows}
        sides = {side for side, _ in slots}
        expected, text = RULES.get(key, (None, None))
        matches = expected is not None and all(note == text for _, note in rows)
        missing = []
        if slots & passed[key]:
            group = "unknown"
        elif matches and expected == "artifact" and all(scope != "optimized" for _, scope in slots):
            missing = sorted(side for side in sides if (side, "optimized") not in passed[key]
                             and (side, "dedicated") not in passed[key])
            group = "artifact_pending" if missing else "artifact_verified"
        elif len(sides) == 2:
            group = "both_skipped"
        elif matches and sides == {expected}:
            other = "windows" if expected == "linux" else "linux"
            missing = sorted(other + "/" + scope for _, scope in slots if (other, scope) not in passed[key])
            group = "unknown" if missing else "platform"
        else:
            group = "unknown"
        counts[group] += 1
        item = dict(id=fingerprint(key), category=group, skipped=[a + "/" + b for a, b in sorted(slots)],
                    passed=[a + "/" + b for a, b in sorted(passed[key])], missing=missing)
        if key in RULES:
            item.update(package=key[0].removeprefix(PREFIX), test=key[1])
        records.append(item)
    return dict(observations=observations, raw_skips=sum(r["skipped"] for r in observations),
                unique_tests=len(records), categories=counts, cases=records)


def history(path):
    data = load(path)
    require(isinstance(data["cases"], list))
    seen, issues = set(), []
    for row in data["cases"]:
        platform, scope, name = row["platform"], row["scope"], row["id"]
        require(platform in PLATFORMS and scope in ("test", "race", "optimized", "dotnet"))
        require(isinstance(name, str) and name)
        identity_hash = fingerprint((platform, scope, name))
        require(identity_hash not in seen, "复验历史身份重复")
        seen.add(identity_hash)
        attempts = row["attempts"]
        require(isinstance(attempts, list) and len(attempts) >= 2)
        proofs = set()
        failures = []
        for attempt in attempts:
            state = attempt["status"]
            require(state in ("passed", "failed"))
            context = digest(attempt["sourceSha"], 40), digest(attempt["setupSha256"])
            proof = digest(attempt["evidenceSha256"])
            require(proof not in proofs, "不能复用同一份复验原件")
            proofs.add(proof)
            if state == "failed":
                failures.append(context)
        if not failures:
            continue
        if state == "failed":
            label = "unresolved"
        elif context in failures:
            label = "flaky_candidate"
        else:
            label = "changed_context"
        issues.append(dict(id=identity_hash, platform=platform, scope=scope, attempts=len(attempts),
                           failures=len(failures), classification=label))
    return dict(provided=True, cases=len(seen), issues=issues)


DEDICATED = {key[0].removeprefix(PREFIX).split("/")[0]: key for key, (kind, _) in RULES.items()
             if kind == "artifact" and key[0].split("/")[-2] in ("exitx", "retryx", "urlx")}


def dedicated(report_path, index):
    """只认可目标包的同名父测试，不能用整组的最终退出码覆盖其他包的终态。"""
    report = load(report_path)
    tools = report["binaries"]
    require(isinstance(tools, dict) and tools and set(tools) <= DEDICATED.keys())
    require(set(report["results"]) == tools.keys() and type(report["rc"]) is int)
    helper = digest(report["helper"])
    for tool, value in tools.items():
        require(digest(value) == index["tools"][tool]["sha256"], "专属实物哈希与独立留存索引不符")
    path = report_path.parent / "stdout.bin"
    if not path.exists():
        raise FileNotFoundError()
    require(path.is_file() and not path.is_symlink() and path.resolve().parent == report_path.parent.resolve())
    checksum = hashlib.sha256()
    terminal, packages, failures, skips = {}, {}, set(), []
    package_map = {DEDICATED[name][0]: name for name in tools}
    with path.open("rb") as stream:
        for line in stream:
            checksum.update(line)
            if not line.strip():
                continue
            row = json.loads(line, object_pairs_hook=distinct)
            action = row["Action"]
            if action in ("build-fail",) or "DATA RACE" in row.get("Output", ""):
                raise Failed()
            if action not in ("fail", "pass", "skip"):
                continue
            tool = package_map.get(row["Package"])
            require(tool is not None, "专属运行出现未声明的包")
            if action == "fail":
                failures.add(tool)
            if action == "skip":
                skips.append(row.get("Test"))
            if not row.get("Test"):
                require(tool not in packages)
                packages[tool] = action
            elif row["Test"] == DEDICATED[tool][1]:
                require(tool not in terminal)
                terminal[tool] = action
    require(digest(report["stdoutHash"]) == checksum.hexdigest(), "专属测试事件摘要不符")
    require(report["skips"] == skips and not skips, "专属运行出现跳过或明细不符，须复核")
    require(set(terminal) == set(tools) and packages == terminal, "专属父测试与包终态不一致")
    require(report["rc"] == int(bool(failures)), "专属执行状态与事件不一致")
    for name, state in terminal.items():
        require(report["results"][name] == [state] and (state == "fail") == (name in failures),
                "专属测试结果与事件不一致")
    return terminal, helper, checksum.hexdigest()


def supplements(args, source, layers):
    history_rows, details = [], []
    used = set()
    for platform in PLATFORMS:
        inputs = getattr(args, "dedicated_" + platform)
        prior = getattr(args, "prior_" + platform)
        setup = getattr(args, "setup_failure_" + platform)
        if setup:
            status = load(setup)
            require(type(status["exitCode"]) is int and status["exitCode"] != 0, "准备失败原件必须有非零退出码")
            history_rows.append(dict(platform=platform, scope="dedicated", classification="setup_failed"))
        if not inputs:
            require(prior is None, "留存索引缺少对应的专属报告")
            continue
        require(args.dedicated_source == source and prior, "专属证据须给出匹配的源码提交和留存索引")
        index = load(prior)
        attempts = defaultdict(list)
        for path in inputs:
            rows, helper, proof = dedicated(path, index)
            require(proof not in used, "重复的专属事件原件")
            used.add(proof)
            for name, state in rows.items():
                attempts[name].append((state, helper))
        verified = set()
        for name, runs in sorted(attempts.items()):
            state, last_helper = runs[-1]
            key = DEDICATED[name]
            details.append(dict(platform=platform, tool=name, outcomes=[s for s, _ in runs]))
            if state == "pass":
                verified.add(key)
            failed = [h for s, h in runs if s == "fail"]
            if failed:
                label = "unresolved" if state == "fail" else (
                    "changed_context" if name == "exitx" and last_helper not in failed else "flaky_candidate")
                history_rows.append(dict(platform=platform, scope="dedicated", tool=name, classification=label,
                                         failures=len(failed), attempts=len(runs)))
        layers.append(Evidence(platform, "dedicated", verified, {}, set()))
    return details, history_rows


def audit(args):
    source, windows = module(args.windows, "windows")
    other, linux = module(args.linux, "linux")
    require(source == other, "双平台模块报告源提交不一致")
    layers = windows + linux
    paths = set()
    for platform, files in (("windows", args.optimized_windows), ("linux", args.optimized_linux)):
        for path in files:
            require(path.resolve() not in paths, "优化报告不可重复传入")
            paths.add(path.resolve())
            layers.append(optimized(path, platform, source))
    supplements_seen, previous = supplements(args, source, layers)
    result = classify(layers)
    result["dedicated"] = supplements_seen
    result["source_sha"] = source
    result["race_excluded"] = HEAP[1]
    notes = history(args.history) if args.history else dict(provided=False, cases=0, issues=[])
    notes["issues"].extend(previous)
    result["history"] = notes
    categories = result["categories"]
    if categories["both_skipped"] or categories["unknown"] or any(
            issue["classification"] == "unresolved" for issue in notes["issues"]):
        return 1, result
    if categories["artifact_pending"] or notes["issues"]:
        return 10, result
    return 0, result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("windows", type=Path, help="Windows 的 go-quality 报告")
    parser.add_argument("linux", type=Path, help="Linux 的 go-quality 报告")
    parser.add_argument("--optimized-windows", action="append", type=Path, default=[], help="Windows 优化产物报告，可重复")
    parser.add_argument("--optimized-linux", action="append", type=Path, default=[], help="Linux 优化产物报告，可重复")
    parser.add_argument("--dedicated-source", help="经运行器锁定的专属测试源码提交")
    for platform in PLATFORMS:
        parser.add_argument("--dedicated-" + platform, action="append", type=Path, default=[],
                            help="按时间传入的独立专属报告，可重复")
        parser.add_argument("--prior-" + platform, type=Path, help="对应平台的留存实物索引")
        parser.add_argument("--setup-failure-" + platform, type=Path, help="未产生测试报告的准备失败状态")
    parser.add_argument("--history", type=Path, help="按执行顺序整理的复验索引")
    parser.add_argument("--json", action="store_true", help="输出机器结果")
    args = parser.parse_args()
    try:
        code, report = audit(args)
    except Failed:
        code, report = 1, {"error": "门禁或事件包含失败，或缺少普通资源预算通过证据"}
    except Invalid as exc:
        code, report = 3, {"error": str(exc)}
    except OSError as exc:
        code = 4 if isinstance(exc, FileNotFoundError) else 5 if isinstance(exc, PermissionError) else 3
        report = {"error": "无法读取报告或固定位置的事件原件"}
    except (ValueError, TypeError, KeyError, AttributeError, RecursionError):
        code, report = 3, {"error": "证据格式无效"}
    report.update(exit_code=code, status={0: "clear", 1: "blocked", 10: "review"}.get(code, "invalid"))
    if args.json:
        print(json.dumps(report, ensure_ascii=False, sort_keys=True))
    elif "error" in report:
        print(report["error"], file=sys.stderr)
    else:
        print(f"共 {report['raw_skips']} 次跳过，去重后 {report['unique_tests']} 项")
        labels = ("平台条件", "专属实物已覆盖", "专属实物待验", "双方跳过", "未知或缺证")
        for name, label in zip(CATEGORIES, labels):
            print(label, report["categories"][name])
        for case in report["cases"]:
            if case["category"] not in ("platform", "artifact_verified"):
                print(case.get("package", ""), case.get("test", case["id"]), " ".join(case["missing"]))
        print("需复核的历史项", len(report["history"]["issues"]) if args.history or report["history"]["issues"] else "未提供历史")
    return code


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
