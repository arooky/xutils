"""一次生成目录，同时核对三款工具的结果和每轮资源消耗。"""

import argparse
import hashlib
import json
from pathlib import Path
import platform
import runpy
import statistics
import subprocess
import tempfile
import traceback


TIMER = runpy.run_path(str(Path(__file__).with_name("resource-baselines.py")))
check, digest = TIMER["check"], TIMER["digest"]
CASES = {
    "serial": ("sizex", ["--jobs", "1"]),
    "parallel": ("sizex", ["--jobs", "4"]),
    "empty": ("emptyx", []),
    "lines": ("linex", ["--extensions", "txt"]),
    "lines-all": ("linex", []),
}


def prepare(root, count):
    """摘要按创建顺序记录相对名、类型和实际写入内容，不受随机根目录影响。"""
    signature = hashlib.sha256()
    expected = dict(files=0, dirs=1, bytes=0, empty=[], paths=[])

    def create(path, data=None):
        signature.update(path.relative_to(root).as_posix().encode() + b"\0")
        if data is None:
            path.mkdir()
            signature.update(b"D")
            expected["dirs"] += 1
        else:
            check(path.write_bytes(data) == len(data), "样本写入不完整")
            signature.update(b"F" + len(data).to_bytes(8) + data)
            expected["files"] += 1
            expected["bytes"] += len(data)
            expected["paths"].append(str(path.relative_to(root.parent)))
            if not data:
                expected["empty"].append((str(path.relative_to(root.parent)), "file"))

    # 故意逆序创建，只有一部分名字通过 Linex 的扩展名过滤。
    for i in reversed(range(count)):
        suffix = "txt" if i % 50 == 0 else "bin"
        create(root / f"data-{i:07d}-扫描样本.{suffix}", b"" if i % 500 == 0 else b"x\n\n")
    for i in reversed(range(128)):
        path = root / f"empty-{i:03d}"
        create(path)
        expected["empty"].append((str(path.relative_to(root.parent)), "dir"))
    branch = root
    for _ in range(24):
        branch /= "s"
        create(branch)
        create(branch / "line.txt", b"x\n\n")
    for i in range(16):
        path = root / f"group-{i:02d}"
        create(path)
        for n in range(64):
            create(path / f"part-{n:02d}.txt", b"x\n\n")
    expected["paths"].sort()
    expected["text"] = [path for path in expected["paths"] if path.endswith(".txt")]
    expected["empty"].sort()
    expected["sha256"] = signature.hexdigest()
    return expected


def validate(tool, envelope, fixture, *, all_files=False):
    check(envelope["tool"] == tool and envelope["ok"] is True and envelope["error"] is None,
          f"{tool} 返回了错误")
    row = envelope["result"]
    if tool == "sizex":
        item, = row["paths"]
        check(not item["errors"] and item["type"] == "dir" and item["hardlinks_deduped"] == 0
              and all(item[k] == fixture[k] for k in ("files", "dirs", "bytes")), "目录数量或体积错误")
    elif tool == "emptyx":
        items = [(v["path"], v["kind"]) for v in row["items"]]
        check(not row["errors"] and items == fixture["empty"] and row["empty_dirs"] == 128
              and row["empty_files"] == len(items) - 128, "空项顺序、种类或计数错误")
    else:
        empty = {path for path, kind in fixture["empty"] if kind == "file"}
        paths = fixture["paths" if all_files else "text"]
        written = sum(path not in empty for path in paths)
        check(not row["errors"] and [item["path"] for item in row["items"]] == paths
              and row["files"] == len(paths) and row["lines"] == written * 2
              and row["empty"] == row["nonempty"] == written and row["longest"] == 1,
              "文本路径顺序、行数或汇总错误")
        for item in row["items"]:
            n = int(item["path"] not in empty)
            check(item["lines"] == 2 * n and item["empty"] == item["nonempty"] == item["longest"] == n,
                  f"行内容统计错误 {item['path']}")
    return row


def run(root, report, fixture, repeat):
    expected = {}
    for round_no in range(repeat):
        order = ("baseline", "candidate") if round_no % 2 == 0 else ("candidate", "baseline")
        for name, (tool, options) in CASES.items():
            args = ["--json", *options, root.name]
            for label in order:
                binary = report["binaries"][tool][label]
                prefix = f"{round_no + 1}-{name}-{label}"
                report["current"] = dict(case=name, label=label, prefix=prefix, argv=[binary["path"], *args])
                envelope, row = TIMER["measure"](root.parent, prefix, binary, args, 0)
                result = validate(tool, envelope, fixture, all_files=name == "lines-all")
                # 串行和并行还须相互等价，包括文件系统实际报告的分配体积。
                key = tool if tool == "sizex" else name
                check(result == expected.setdefault(key, result), f"{prefix} 结果有差异")
                check(row["ms"] > 0 and row["peak_bytes"] > 0, f"{prefix} 缺少资源读数")
                report["samples"].append(dict(**report.pop("current"), **row, round=round_no + 1,
                                              streams={k: digest(root.parent / (prefix + "." + k))
                                                       for k in ("stdout", "stderr")}))
    for name in CASES:
        for label in ("baseline", "candidate"):
            samples = [r for r in report["samples"] if r["case"] == name and r["label"] == label]
            check(len(samples) == repeat, f"{name} 样本缺失")
            report["medians"].setdefault(name, {})[label] = {
                k: statistics.median(r[k] for r in samples) for k in ("ms", "peak_bytes")}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("bin", "baseline", "out"):
        parser.add_argument("--" + key, type=Path, required=True)
    parser.add_argument("--count", type=int, default=50_000, help="同级文件数，默认 50000")
    parser.add_argument("--repeat", type=int, default=3, help="每款每种工作负载的执行轮数，最少 3")
    args = parser.parse_args()
    if args.count < 1 or args.repeat < 3:
        parser.error("同级文件数必须为正数，必须测量至少三轮")
    output = args.out.resolve()
    output.mkdir(parents=True)
    report = dict(platform=platform.platform(), count=args.count, repeat=args.repeat, cwd=str(output),
                  binaries={}, samples=[], medians={}, passed=False)
    try:
        for tool in sorted({name for name, _ in CASES.values()}):
            entry = report["binaries"][tool] = {
                "baseline": TIMER["identify"](args.baseline, tool),
                "candidate": TIMER["identify"](args.bin, tool)}
            check(entry["baseline"]["sha256"] != entry["candidate"]["sha256"], f"{tool} 前后为同一程序")
        with tempfile.TemporaryDirectory(prefix="tree-", dir=output) as folder:
            # 子进程以证据目录为工作目录，路径和输出统一使用相对名字。
            root = Path(folder)
            report["root"] = root.name
            fixture = prepare(root, args.count)
            report["fixture"] = {k: fixture[k] for k in ("sha256", "files", "dirs", "bytes")}
            run(root, report, fixture, args.repeat)
        for entry in report["binaries"].values():
            for binary in entry.values():
                check(digest(Path(binary["path"])) == binary["sha256"], "测量期间实物已变化")
        report["sha"] = subprocess.check_output(
            ["git", "rev-parse", "HEAD"], cwd=Path(__file__).resolve().parents[2], timeout=15, text=True).strip()
        report["files"] = {path.name: digest(path) for path in output.iterdir() if path.is_file()}
        report["passed"] = True
        print(json.dumps(report["medians"], ensure_ascii=False))
    except Exception as error:
        report["failure"] = str(error)
        traceback.print_exc()
    finally:
        with (output / "summary.json").open("x", encoding="utf-8") as f:
            json.dump(report, f, ensure_ascii=False, indent=2)
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
