"""以本机指定实物验证机器接口的格式、业务状态和错误输出。依赖支持 Draft 2020-12 的 jsonschema 4.x。"""
import argparse
from copy import deepcopy
import json
import os
from pathlib import Path
import subprocess
import sys
import socket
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
        run("compare", "record", "record", "--json")
        run("--json", "--out", "new", "--", sys.executable, "-I", "-c", "print('no')")
        changed = run("compare", "record", "new", "--text-diff", "--json", code=1)
        check(changed["error"]["code"] == "different" and changed["result"]["stdout"]["content_changed"], "输出差异")
        reject({**changed, "result": {**changed["result"], "equal": True}})
        changed["result"]["stdout"].pop("content_changed")
        reject(changed)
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
        grouped = run(*common, "--stats", "--group-by", "service", "--top", "1", "-", text=data)
        stats = grouped["result"]["stats"]["by_field"]
        check(stats["distinct"] == 2 and stats["omitted"] == 1 and len(stats["groups"]) == 1, "分组及未展示条数")
        stats["groups"][0]["count"] = 0
        reject(grouped)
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
        (cwd / "a").write_bytes(b'{"api":[1,null]}')
        (cwd / "b").write_bytes(b'{"api":[2,"secret",false]}')
        opts = ("--structure", "--json", "--pointer", "/api")
        run("diff", "a", "a", *opts)
        row = run("diff", "a", "b", *opts, code=1)
        check("secret" not in json.dumps(row) and [(x["pointer"], x["kind"]) for x in row["result"]["changes"]]
              == [("/api/1", "type_changed"), ("/api/2", "added")], "按数组下标定位")
        row["result"]["changes"][1]["before_type"] = "string"
        reject(row)
    elif tool == "kvx":
        (cwd / "example.env").write_bytes(b"PORT=80\nNAME=\n")
        (cwd / "target.env").write_bytes(b"PORT=secret\nOTHER=1\n")
        cmd = ("check", "--template", "example.env", "--type", "PORT:integer", "--reject-extra", "--json")
        run(*cmd, "example.env")
        bad = run(*cmd, "target.env", code=1)
        result = bad["result"]
        check("secret" not in json.dumps(bad) and result["missing"] and result["extra"]
              and result["type_mismatches"], "模板检查不披露原值")
        result["valid"] = True
        reject(bad)
    elif tool == "envx":
        (cwd / "test.env").write_bytes(b"A=secret\nB=\n")
        args = ("--json", "--file", "test.env")
        run(*args)
        run(*args, "A")
        checked = run(*args, "--check", "--non-empty", "A", "B", "C", code=1)
        items = checked["result"]["checks"]
        check([(x["state"], x["passed"]) for x in items] ==
              [("non_empty", True), ("empty", False), ("missing", False)], "三态")
        items[0]["value"] = "secret"
        reject(checked)
        run("--json", "--file", "missing", "A", code=4)
    elif tool == "driftx":
        rules = cwd / "requirements.json"
        requirement = {"schema": "driftx.requirements.v1", "env": [{"name": "XR_SELECTED", "state": "unset"}]}
        # 用当前进程已有的合成变量是否存在确定预期，只观察状态。
        value = os.getenv("XR_SELECTED")
        state = "unset" if value is None else ("empty" if value == "" else "nonempty")
        requirement["env"][0]["state"] = state
        rules.write_text(json.dumps(requirement), encoding="utf-8")
        verified = run("verify", "--json", rules.name)
        check(verified["result"]["satisfied"] and verified["result"]["failed"] == 0, "环境要求")
        verified["result"]["checks"][0]["value"] = "secret"
        reject(verified)
        requirement["env"][0]["state"] = "nonempty" if state == "unset" else "unset"
        rules.write_text(json.dumps(requirement), encoding="utf-8")
        unmet = run("verify", "--json", rules.name, code=1)
        check(unmet["result"]["checks"][0]["status"] == "env_" + state, "变量状态不符")
        unmet["result"]["checks"][0]["status"] = "version_timeout"
        reject(unmet)
        rules.write_bytes(b'{"schema":"driftx.requirements.v1","env":null}')
        run("verify", "--json", rules.name, code=3)
        (cwd / "vars.txt").write_bytes(b"XR_SELECTED\n")
        run("snapshot", "--scope", "env", "--env-state-only", "--vars-file", "vars.txt", "--json", "states.json")
        checked = run("check", "--use-snapshot-scope", "--json", "states.json")
        result = checked["result"]
        check(result["use_snapshot_scope"] and result["scope"] == ["env"] and not result["probe_version"]
              and result["diff"]["env_comparison"] == "state_only", "复用采集范围")
        result["scope"] = 42
        reject(checked)
        (cwd / "bad.json").write_bytes(b'{"schema":"one","schema":"two"}')
        run("check", "--use-snapshot-scope", "--json", "bad.json", code=3)
    elif tool == "recentx":
        (cwd / "item").touch()
        row = run("--json", "--since", "2000-01-01T00:00:00Z", "--group-by", "extension", ".")
        result = row["result"]
        check(result["count"] == len(result["files"]) == sum(g["count"] for g in result["groups"]) == 1, "分组计数")
        result["since"] = "yesterday"
        reject(row)
        run("--json", "--until", "25:00", ".", code=3)
    elif tool == "emptyx":
        (cwd / "item").touch()
        (cwd / "empty").mkdir()
        row = run("--json", ".")
        result = row["result"]
        check(result["empty_dirs"] == result["empty_files"] == 1 and len(result["items"]) == 2, "空目录和文件")
        result["items"][0]["kind"] = "device"
        reject(row)
        run("--json", "missing", code=4)
    elif tool == "sizex":
        (cwd / "item").write_bytes(b"abc")
        row = run("--json", "--read0", "-", text="item\0")
        check(row["result"]["paths"][0]["bytes"] == 3, "文件大小")
        row["result"]["paths"][0]["bytes"] = -1
        reject(row)
        run("--json", "--read0", "-", text="item\0\0", code=3)
        run("--json", "missing", code=4)
    elif tool == "pidofx":
        name = Path(sys.executable).name if os.name == "nt" else Path("/proc/self/comm").read_text().strip()
        simple = run("--json", "--parent", name)["result"]["processes"]
        check(all("ppid_status" not in item for item in simple), "默认无诊断")
        row = run("--json", "--parent", "--diagnostics", name)
        rows = row["result"]["processes"]
        check(len(rows) == row["result"]["match_count"] and any(x["pid"] == os.getpid() for x in rows), "当前进程")
        check(all("ppid_status" in item for item in rows), "显式诊断")
        rows[0]["ppid"] = None
        reject(row)
        run("--json", "xr-not-running-8137", code=1)
    elif tool == "ownx":
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen()
            port = str(listener.getsockname()[1])
            plain = run("--json", "port", port)
            check("diagnostics" not in plain, "默认无诊断")
            row = run("--json", "--diagnostics", "port", port)
            check(row["diagnostics"]["observation"] == "observed"
                  and any(x["pid"] == os.getpid() for x in row["result"]["listeners"]), "仅观察本机临时监听")
            row["diagnostics"]["scope"] = "process_listeners"
            reject(row)
            run("--json", "--diagnostics", "pid", str(os.getpid()))
    elif tool == "whichx":
        row = run("--json", "git")
        check(row["result"]["selected"] == row["result"]["candidates"][0]["path"], "首条路径")
        row["result"]["candidates"][0]["path_index"] = 0
        reject(row)
        run("--json", "xr-does-not-exist-8137", code=1)
    print(f"{version} 通过 {positive} 份实际输出，拒绝 {negative} 份损坏或错用的输出")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--schemas", type=Path, default=Path(__file__).resolve().parents[2] / "docs/schemas")
    p.add_argument("--bin", type=Path, required=True)
    tools = ["logx", "runx", "diffline", "jsoncheck", "envx", "kvx", "driftx",
             "recentx", "emptyx", "sizex", "pidofx", "ownx", "whichx"]
    p.add_argument("--tool", choices=tools, action="append")
    args = p.parse_args()
    for tool in args.tool or tools:
        exe = (args.bin / (tool + (".exe" if os.name == "nt" else ""))).resolve(strict=True)
        with tempfile.TemporaryDirectory(prefix="xutils-contract-") as tmp:
            contract(tool, exe, args.schemas, Path(tmp))


if __name__ == "__main__":
    main()
