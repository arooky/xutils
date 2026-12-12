"""用同一优化程序做有限规模的交替对照，所有样本先核对业务结果。"""
import argparse
from collections import Counter
from datetime import datetime, timedelta, timezone
import errno
import hashlib
import json
import os
from pathlib import Path
import platform
import runpy
import signal
import statistics
import subprocess
import sys
import tempfile
import time


WINDOWS = os.name == "nt"
resources = runpy.run_path(str(Path(__file__).with_name("resource-baselines.py")))
require = resources["check"]
digest = resources["digest"]
VERSIONS = {"logx": "0.15.0", "sizex": "0.9.2"}
METRICS = ("ms", "peak_bytes", "stdout_bytes", "stderr_bytes")
LIMIT = 65536
EPOCH = datetime(2026, 1, 1, tzinfo=timezone.utc)
PRIVATE = "SYNTHETIC_MESSAGE_931"


def summarize(values):
    center = statistics.median(values)
    return dict(median=center, mad=statistics.median(abs(v-center) for v in values))


class Trial:
    def __init__(self, root, args, report):
        self.cwd = root
        self.report = report
        self.rounds = args.rounds
        self.deadline = time.monotonic() + 240
        self.env = {k: v for k, v in os.environ.items() if k.upper() in
                    ("SYSTEMROOT", "WINDIR", "PATH", "COMSPEC", "PATHEXT", "LANG", "LC_ALL")}
        scratch = root/"scratch"
        scratch.mkdir()
        self.env.update(GOMAXPROCS="4", NO_COLOR="1", TZ="UTC", HOME=str(root), USERPROFILE=str(root),
                        TMP=str(scratch), TEMP=str(scratch), TMPDIR=str(scratch))
        self.bin = args.bin.resolve()

    def select(self, tool):
        self.report["stage"] = tool+" 程序身份"
        self.tool = tool
        self.identity = resources["identify"](self.bin, tool)
        require(self.identity["version"] == VERSIONS[tool], "优化程序版本不符")
        self.report["tools"][tool] = self.identity

    def run(self, args, code=0, data=b""):
        command = [self.identity["path"], *args]
        peak_file = self.cwd/"peak"
        if not WINDOWS:
            command = ["/usr/bin/time", "-q", "-f", "%M", "-o", peak_file, "--", *command]
        left = self.deadline - time.monotonic()
        require(left > 0, "超过 240 秒总预算")
        start = time.perf_counter_ns()
        with subprocess.Popen(command, cwd=self.cwd, env=self.env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, start_new_session=not WINDOWS) as process:
            try:
                out, err = process.communicate(input=data, timeout=min(30, left))
            except subprocess.TimeoutExpired:
                if WINDOWS:
                    process.kill()
                else:
                    try:
                        os.killpg(process.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                process.communicate(timeout=5)
                raise
            elapsed = (time.perf_counter_ns()-start) / 1e6
            peak = resources["windows_peak"](process) if WINDOWS else int(peak_file.read_bytes()) * 1024
        require(peak > 0 and elapsed > 0, "缺少资源数据")
        require(process.returncode == code, f"实际退出码 {process.returncode}，预期 {code}")
        require(PRIVATE.encode() not in out and PRIVATE.encode() not in err, "不应回显消息")
        require(code or not err, "成功不应有诊断")
        doc = json.loads(out)
        require(doc["tool"] == self.tool and doc["version"] == self.identity["version"]
                and doc["ok"] is (code == 0), "报告身份或状态")
        if code == 3:
            require(doc["result"] is None and doc["error"]["code"] == "invalid_input", "超限必须拒绝整份统计")
        elif code == 1:
            require(doc["error"]["code"] == "partial_failure" and err, "部分失败缺少诊断")
        else:
            require(doc["error"] is None, "成功报告含错误")
        require(not any((self.cwd/"scratch").iterdir()), "暂存目录未清理")
        row = dict(argv=args, exit=code, ms=elapsed, peak_bytes=peak, stdout_bytes=len(out),
                   stderr_bytes=len(err), warnings=err.count("警告".encode()),
                   stdout_sha256=hashlib.sha256(out).hexdigest(), stderr_sha256=hashlib.sha256(err).hexdigest())
        return doc["result"], row

    def pair(self, name, variants, verify, data=b""):
        record = dict(name=name, samples=[], order=[], summary={})
        self.report["pairs"].append(record)
        for i in range(-1, self.rounds):
            sample = {}
            order = list(variants)
            if i % 2:
                order.reverse()
            for label in order:
                self.report["stage"] = f"{name}/{label}/{i+1}"
                args, code = variants[label]
                result, row = self.run(args, code, data)
                verify(label, result, row)
                sample[label] = row
            if i == -1:
                record["warmup"] = sample
            else:
                record["order"].append(order)
                record["samples"].append(sample)
        a, b = variants
        for metric in METRICS:
            before = [s[a][metric] for s in record["samples"]]
            after = [s[b][metric] for s in record["samples"]]
            record["summary"][metric] = {a: summarize(before), b: summarize(after),
                                         "paired_delta": summarize([y-x for x, y in zip(before, after)])}
        print(name, json.dumps(record["summary"]["ms"], ensure_ascii=False), flush=True)


def stamp(seconds):
    return (EPOCH+timedelta(seconds=seconds)).isoformat().replace("+00:00", "Z")


def log_lines(path, records):
    with path.open("w", encoding="utf-8", newline="\n") as stream:
        for when, key in records:
            entry = dict(service=key, msg=PRIVATE)
            if when is not None:
                entry["time"] = when
            stream.write(json.dumps(entry, separators=(",", ":"))+"\n")


def grouped(counter, top=None):
    rank = sorted(counter.items(), key=lambda item: (-item[1], item[0]))
    shown = rank[:top]
    return dict(distinct=len(rank), omitted=sum(counter.values())-sum(n for _, n in shown),
                groups=[dict(type="string", value=k, count=n) for k, n in shown])


LOG = ["--json", "--input-format", "jsonl", "--stats"]
FIELD = ["--group-by", "service"]


def logx(trial):
    source = trial.cwd/"events.jsonl"
    groups = [Counter({f"k{b:02}-{j:04}": 1+j % 3 for j in range(1024)}) for b in range(16)]
    untimed = Counter({"k03-0000": 19})
    counts = sum(groups, untimed)

    def records():
        for i in reversed(range(16)):
            for key, n in reversed(groups[i].items()):
                for j in range(n):
                    yield stamp(i*600+j), key
        for key in untimed.elements():
            yield None, key

    log_lines(source, records())
    size = source.stat().st_size
    trial.report["log_fixture"] = dict(events=sum(counts.values()), distinct=len(counts), bytes=size,
                                       sha256=digest(source))
    expected = {}
    variants = {}
    for label, top in (("all", None), ("top10", 10)):
        expected[label] = dict(by_field=dict(field="service", top=top, **grouped(counts, top)),
                               by_time=dict(seconds=300, untimed=19, buckets=[
                                   dict(start=stamp(i*600), count=sum(c.values()), by_field=grouped(c, top))
                                   for i, c in enumerate(groups)]))
        variants[label] = ([*LOG, "--bucket", "5m", *FIELD, *(["--top", str(top)] if top else []), source.name], 0)

    def verify(label, result, row):
        require(result["scanned"] == result["matched"] == sum(counts.values()) and not result["events"],
                "扫描量、命中量或消息回显")
        for field, value in expected[label].items():
            require(result["stats"][field] == value, f"{field} 桶、计数或排名不完整")

    trial.pair("log-groups", variants, verify)
    log_limits(trial)
    bucket_bytes(trial)


def log_limits(trial):
    source = trial.cwd/"limits.jsonl"
    plain = [*LOG, "--bucket", "1s"]
    ranked = [*plain, *FIELD, "--top", "1"]

    def boundary(name, rows, args, extra, verify):
        trial.report["stage"] = "限制/"+name
        log_lines(source, rows)
        result, accepted = trial.run([*args, source.name])
        require(verify(result), "等号边界不符")
        with source.open("a", encoding="utf-8", newline="\n") as stream:
            stream.write(json.dumps(dict(time=extra[0], service=extra[1], msg=PRIVATE))+"\n")
        _, refused = trial.run([*args, source.name], 3)
        trial.report["boundaries"][name] = dict(accepted=accepted, rejected=refused)

    epoch = stamp(0)
    boundary("buckets", ((stamp(i), "a") for i in range(LIMIT)), plain, (stamp(LIMIT), "a"),
             lambda r: len(r["stats"]["by_time"]["buckets"]) == LIMIT and r["matched"] == LIMIT)
    boundary("groups", ((epoch, str(i)) for i in range(LIMIT)), ranked, (epoch, "next"),
             lambda r: r["stats"]["by_field"]["distinct"] == LIMIT)
    # 相同组在不同桶中重复出现，只增加桶内累计数，不增加全局基数。
    boundary("bucket-groups", ((t, str(i)) for t in (epoch, stamp(1)) for i in range(LIMIT//2)),
             ranked, (stamp(2), "0"), lambda r: r["stats"]["by_field"]["distinct"] == LIMIT//2
             and [b["by_field"]["distinct"] for b in r["stats"]["by_time"]["buckets"]] == [LIMIT//2]*2)
    # 每个分组值均为 ASCII，4,096 × 1,024 字节，追加一个字节的组值越界。
    boundary("value-bytes", ((epoch, str(i).zfill(1024)) for i in range(4096)), ranked, (epoch, "x"),
             lambda r: r["stats"]["by_field"]["distinct"] == 4096)


def optional_link(trial, kind, link, target):
    try:
        if kind == "symlink":
            link.symlink_to(target, target_is_directory=True)
        else:
            link.hardlink_to(target)
        return True
    except OSError as error:
        # 只能把平台或文件系统不支持、调用者缺少链接权限计为跳过。
        if error.errno not in (errno.EACCES, errno.EPERM, errno.ENOSYS, errno.ENOTSUP) and \
                getattr(error, "winerror", None) not in (1, 50, 1314):
            raise
        trial.report["skips"][kind] = dict(errno=error.errno, winerror=getattr(error, "winerror", None))
        return False


def bucket_bytes(trial):
    # 两个桶共用相同的 2 MiB 值，在第三个桶追加一个字节。只有桶内值总量越界。
    trial.report["stage"] = "限制/bucket-value-bytes"
    path = trial.cwd/"bucket-values.jsonl"
    times = (stamp(0), stamp(1))
    log_lines(path, ((t, str(i).zfill(1024)) for t in times for i in range(2048)))
    args = [*LOG, "--bucket", "1s", *FIELD, "--top", "1", path.name]
    result, accepted = trial.run(args)
    stats = result["stats"]
    require(stats["by_field"]["distinct"] == 2048 and result["matched"] == 4096
            and [b["by_field"]["distinct"] for b in stats["by_time"]["buckets"]] == [2048, 2048],
            "跨桶值字节等号边界不符")
    with path.open("a", encoding="utf-8", newline="\n") as stream:
        stream.write(json.dumps(dict(time=stamp(2), service="x", msg=PRIVATE))+"\n")
    _, rejected = trial.run(args, 3)
    trial.report["boundaries"]["bucket-value-bytes"] = dict(accepted=accepted, rejected=rejected)


def sizex(trial):
    trial.report["stage"] = "创建目录样本"
    root = trial.cwd/"tree"
    root.mkdir()
    # 预期只来自夹具定义，不通过第二次遍历反推实际结果。
    totals, files = {}, {}
    for branch in range(32):
        directory = root/f"d{branch:02}"
        directory.mkdir()
        size = 0
        for index in range(24):
            path = directory/f"f{index:02}"
            length = (branch % 11 + 1) * (index+1)
            path.write_bytes(b"x"*length)
            files[str(path.relative_to(trial.cwd))] = length
            size += length
        totals[str(directory.relative_to(trial.cwd))] = (size, 24, 1, 0)
    directory = root
    for _ in range(48):
        directory /= "z"
        directory.mkdir()
        (directory/"f").write_bytes(b"deep")
    totals[str(Path("tree")/"z")] = (48*4, 48, 48, 0)
    hard = optional_link(trial, "hardlink", root/"d31"/"ref", root/"d00"/"f00")
    if hard:
        key = str(Path("tree")/"d31")
        totals[key] = (totals[key][0], 25, 1, 1)
    expected = tuple(map(sum, zip(*totals.values())))
    expected = (expected[0], expected[1], expected[2]+1, expected[3])
    trial.report["size_fixture"] = dict(files=expected[1], dirs=expected[2], bytes=expected[0],
                                        depth=48, hardlinks=expected[3])
    args = ["--json", "--dedupe-hardlinks", "--max-depth", "1", "--sort", "--jobs"]
    hashes = set()

    def summary(row):
        return tuple(row[k] for k in ("bytes", "files", "dirs", "hardlinks_deduped"))

    def verify_tree(label, result, row):
        require(len(result["paths"]) == 1, "目录报告数")
        tree = result["paths"][0]
        require(summary(tree) == expected and not tree["errors"], "遍历汇总或硬链接计数")
        children = [(item["path"], summary(item)) for item in tree["children"]]
        require(children == sorted(totals.items(), key=lambda pair: -pair[1][0]), "分支排序或硬链接首次归属")
        hashes.add(row["stdout_sha256"])
        require(len(hashes) == 1, "并行与串行输出不一致")

    trial.pair("size-jobs", {"jobs1": ([*args, "1", "tree"], 0), "jobs4": ([*args, "4", "tree"], 0)}, verify_tree)
    order = list(files)
    # 步长与长度互质，跨排序分块保留大量不同路径间的同大小并列。
    listing = [order[i*131 % len(order)] for i in range(4416)]
    raw = ("\0".join(listing)+"\0").encode()
    trial.report["size_fixture"].update(list_records=len(listing), list_sha256=hashlib.sha256(raw).hexdigest())
    wanted = [(name, files[name]) for name in listing]
    ranked = sorted(wanted, key=lambda pair: -pair[1])

    def verify_sort(label, result, row):
        values = [(p["path"], p["bytes"]) for p in result["paths"]]
        require(values == (ranked if label == "sorted" else wanted), "外排结果或同值次序")

    trial.pair("size-sort", {"input": (["--json", "--read0", "-"], 0),
                             "sorted": (["--json", "--read0", "--sort", "-"], 0)}, verify_sort, raw)
    size_errors(trial)


def size_errors(trial):
    folder = trial.cwd/"warnings"
    folder.mkdir()
    for i in range(32):
        (folder/f"d{i:02}").mkdir()

    def verify(label, result, row):
        root = result["paths"][0]
        limited = label == "limited"
        require(root["dirs"] == (1 if limited else 33) and root["bytes"] == root["files"] == 0,
                "受限遍历结果")
        errors = root["errors"]
        require(len(errors) == row["warnings"] == (2 if limited else 0)
                and all(item["code"] == "max_visited_exceeded" for item in errors), "限额警告和错误数")
        if limited:
            require(errors[0]["path"] == str(Path("warnings")/"d00") and errors[1]["path"] == "warnings"
                    and "31" in errors[1]["message"], "首项和余下目录警告")

    trial.pair("size-warnings", {"normal": (["--json", "-L", "warnings"], 0),
                                 "limited": (["--json", "-L", "--max-visited", "1", "warnings"], 1)}, verify)
    trial.report["stage"] = "符号链接处理"
    links = trial.cwd/"links"
    (links/"a").mkdir(parents=True)
    (links/"a"/"f").write_bytes(b"hello")
    if optional_link(trial, "symlink", links/"b", "a"):
        for mode, flags, files, dirs in (("nofollow", [], 1, 2), ("follow", ["-L"], 2, 3)):
            result, row = trial.run(["--json", *flags, "links"])
            path = result["paths"][0]
            require(path["files"] == files and path["dirs"] == dirs and not path["errors"], "符号链接计数")
            if flags:
                require(path["bytes"] == 10, "跟随目录链接应重复计入内容")
            trial.report["boundaries"][mode] = row
    if WINDOWS or os.geteuid() == 0:
        trial.report["skips"]["permission"] = "Windows 不修改 ACL" if WINDOWS else "root 可绕过模式位"
        return
    trial.report["stage"] = "真实目录权限"
    locked = folder/"d00"
    (locked/"secret").write_bytes(b"hidden")
    (folder/"d01"/"readable").write_bytes(b"visible")
    locked.chmod(0)
    try:
        if os.access(locked, os.R_OK | os.X_OK):
            trial.report["skips"]["permission"] = "本机访问权限可绕过 000 模式"
            return
        for jobs in ("1", "4"):
            result, row = trial.run(["--json", "--jobs", jobs, "warnings"], 1)
            root = result["paths"][0]
            errors = root["errors"]
            require(root["files"] == 1 and root["bytes"] == 7 and row["warnings"] == len(errors) == 1
                    and errors[0]["code"] == "permission_denied" and errors[0]["path"] == "warnings/d00",
                    "无权限目录未正确隔离")
            trial.report["boundaries"]["permission-jobs"+jobs] = row
    finally:
        locked.chmod(0o700)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, required=True, help="可信的本机优化程序目录")
    parser.add_argument("--out", type=Path, required=True, help="新建 JSON 证据文件")
    parser.add_argument("--rounds", type=int, choices=(4, 6, 8), default=6, help="正式对照轮数")
    parser.add_argument("--group", choices=("logx", "sizex", "all"), default="all", help="只测指定工具")
    args = parser.parse_args()
    start = time.monotonic()
    report = dict(schemaVersion=1, started=datetime.now(timezone.utc).isoformat(), platform=platform.platform(),
                  arch=platform.machine(), cpu_count=os.cpu_count(), python=platform.python_version(),
                  gomaxprocs=4, peak_method=resources["PEAK"], tools={}, pairs=[], boundaries={}, skips={},
                  group=args.group, rounds=args.rounds, passed=False, stage="初始化")
    with args.out.open("x", encoding="utf-8") as output:
        try:
            with tempfile.TemporaryDirectory(prefix="xutils-go-") as folder:
                trial = Trial(Path(folder), args, report)
                for tool in VERSIONS if args.group == "all" else [args.group]:
                    trial.select(tool)
                    (logx if tool == "logx" else sizex)(trial)
                    require(digest(Path(trial.identity["path"])) == trial.identity["sha256"], "测量期间程序变化")
                report["stage"] = "清理临时夹具"
            report.update(stage="完成", passed=True)
        except Exception as error:
            report["failure"] = type(error).__name__ + " " + str(error)
            print(report["stage"], report["failure"], file=sys.stderr)
        finally:
            report["elapsed_seconds"] = time.monotonic()-start
            json.dump(report, output, ensure_ascii=False, indent=2)
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
