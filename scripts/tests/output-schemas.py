"""以本机指定实物验证四种机器接口。依赖支持 Draft 2020-12 的 jsonschema 4.x。"""
import argparse
from copy import deepcopy
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from jsonschema import Draft202012Validator


def check(condition, detail):
    if not condition:
        raise AssertionError(detail)


def contract(tool, executable, schemas, cwd):
    schema = json.loads((schemas / f"{tool}-output.schema.json").read_text(encoding="utf-8"))
    Draft202012Validator.check_schema(schema)
    check(schema["$schema"] == "https://json-schema.org/draft/2020-12/schema", tool)

    def local_only(value):
        if isinstance(value, dict):
            for key, item in value.items():
                if key in ("$ref", "$dynamicRef"):
                    check(item.startswith("#/"), item)
                local_only(item)
        if isinstance(value, list):
            for item in value:
                local_only(item)

    local_only(schema)
    validator = Draft202012Validator(schema)
    version = subprocess.check_output([executable, "--version"], cwd=cwd, timeout=10).decode().strip()
    positive = negative = 0

    def reject(value, model=validator):
        nonlocal negative
        check(not model.is_valid(value), f"{tool} 未拦截损坏样例 {negative + 1}")
        negative += 1

    def run(*args, text="", code=0, lines=0):
        nonlocal positive
        proc = subprocess.run([executable, *args], cwd=cwd, timeout=20,
                              input=text.encode(), capture_output=True)
        check(proc.returncode == code, (args, proc.returncode, proc.stderr[:300]))
        if code >= 2 and proc.stderr:
            check(proc.stderr.startswith((tool + ":").encode()), (args, proc.stderr[:300]))
        else:
            check(not proc.stderr, (args, proc.stderr[:300]))
        if lines:
            rows = [json.loads(row) for row in proc.stdout.splitlines()]
            check(len(rows) == lines, len(rows))
            model = Draft202012Validator({**schema, "$ref": "#/$defs/line"})
        else:
            rows = [json.loads(proc.stdout)]
            model = validator
        for row in rows:
            model.validate(row)
            check(f"{row['tool']} {row['version']}" == version, version)
            positive += 1
            reject({**row, "ok": 0}, model)
            reject({k: v for k, v in row.items() if k != "result"}, model)
            reject({**row, "tool": "other"}, model)
        return rows[-1]

    if tool == "runx":
        cmd = [sys.executable, "-I", "-c", "print('ok')"]
        dry = run("--json", "--dry-run", "--tail-bytes", "2", "--", *cmd)
        check("stdout_tail" not in dry["result"] and dry["result"]["exit_code"] is None, "预演")
        saved = run("--json", "--out", "record", "--tail-bytes", "2", "--", *cmd)
        reject({**saved, "result": {**saved["result"], "stdout_tail": None}})
        run("show", "record", "--json")
        run("output", "record", "--stream", "stdout", "--json")
        fail = run("--json", "--", sys.executable, "-I", "-c", "raise SystemExit(3)", code=1)
        check(fail["result"]["exit_code"] == 3 and fail["error"]["code"] == "nonzero_exit", "退出码")
        reject({**fail, "error": None})
        run("--json", "--", str(cwd / "absent-bin"), code=4)
    elif tool == "logx":
        data = '{"level":"ERROR","msg":"bad","service":"api"}\n{"msg":"ok"}\n'
        common = ("--json", "--input-format", "jsonl")
        run(*common, "--field", "service=api", "-", text=data)
        stats = run(*common, "--stats", "-", text=data)
        reject(stats, Draft202012Validator({**schema, "$ref": "#/$defs/line"}))
        check(stats["result"]["matched"] == 2, "统计")
        line = run(*common, "-f", "-", text=data, lines=2)
        damaged = deepcopy(line)
        damaged["result"]["events"][0]["line"] = 0
        reject(damaged)
        run(*common, "-", text="[]\n", code=3)
    elif tool == "diffline":
        (cwd / "left").write_bytes(b"a\nb\n")
        run("--json", "left", "left")
        diff = run("--json", "left", "-", text="a\nc\n", code=1)
        reject({**diff, "result": None})
        diff["result"]["hunks"][0]["kind"] = "add"
        reject(diff)
        run("--json", "left", "absent", code=4)
    elif tool == "jsoncheck":
        data = '{"ok":null}'
        run("--json", "-", text=data)
        run("--json", "--get", "/ok", "-", text=data)
        result = run("--json", "--assert", "/ok", "--assert", "null:/ok", "-", text=data)
        result["result"]["assertions"][0].pop("passed")
        reject(result)
        fail = run("--json", "--assert", "/missing", "--assert", "number:/ok",
                   "--assert", "object:", "-", text=data, code=1)
        check(fail["error"]["code"] == "assertion_failed", "业务结果")
        fail["result"]["assertions"][0]["actual_type"] = "null"
        reject(fail)
        run("--json", "absent", code=4)
    print(f"{version} 通过 {positive} 份实际输出，拒绝 {negative} 份损坏或错用的输出")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--schemas", type=Path, default=Path(__file__).resolve().parents[2] / "docs/schemas")
    p.add_argument("--bin", type=Path, required=True)
    tools = ["logx", "runx", "diffline", "jsoncheck"]
    p.add_argument("--tool", choices=tools, action="append")
    args = p.parse_args()
    for tool in args.tool or tools:
        exe = (args.bin / (tool + (".exe" if os.name == "nt" else ""))).resolve(strict=True)
        with tempfile.TemporaryDirectory(prefix="xutils-contract-") as tmp:
            contract(tool, exe, args.schemas, Path(tmp))


if __name__ == "__main__":
    main()
