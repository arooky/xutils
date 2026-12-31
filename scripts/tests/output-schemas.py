"""以本机指定实物验证机器接口的格式、业务状态和错误输出。依赖支持 Draft 2020-12 的 jsonschema 4.x。"""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from copy import deepcopy
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import socket
import tempfile
import zipfile

from jsonschema import Draft202012Validator


def check(condition, detail):
    if not condition:
        raise AssertionError(detail)


def answer_dns(server, rcode, count, *, with_address=False):
    """只回答 none.test 的 A 查询。达到约定次数后保持端口打开，供超时用例使用。"""
    question = b"\x04none\x04test\x00\x00\x01\x00\x01"
    for _ in range(count):
        query, peer = server.recvfrom(4096)
        check(peer[0] == "127.0.0.1" and query[4:6] == b"\x00\x01"
              and query[12:].lower().startswith(question), "回环桩未收到预期的 A 查询")
        # 沿用事务 ID 和原问题。需要有效记录时，在答案段写入 192.0.2.1。
        answer = bytes.fromhex("c00c 0001 0001 0000003c 0004 c0000201") if with_address else b""
        header = query[:2] + bytes((0x81, 0x80 | rcode, 0, 1, 0, int(with_address))) + bytes(4)
        response = header + query[12:12 + len(question)] + answer
        server.sendto(response, peer)


def fresh_repository(cwd):
    """使用两次私有提交。禁用用户配置、签名与钩子，固定作者。"""
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull)
    def git(*args):
        subprocess.run(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                        "-c", "core.hooksPath=hooks-disabled", *args],
                       cwd=cwd, env=env, capture_output=True, timeout=15, check=True)
    git("init", "-q")
    for content in (b"a\nb\n", b"a\nc\nd\n"):
        (cwd / "data").write_bytes(content)
        git("add", "data")
        git("commit", "-qm", "fixture")
    return env


def observe(executable, cwd, *then):
    """同一临时文件触发本机的一个真实事件，禁止无限等待。"""
    target = cwd / "event.txt"
    target.touch()
    with subprocess.Popen([executable, "--once", "--json", "--debounce", "0ms",
                           "--timeout", "6s", target.name, *then], cwd=cwd, stdin=subprocess.DEVNULL,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE) as proc:
        try:
            for i in range(40):
                try:
                    proc.wait(timeout=0.1)
                    break
                except subprocess.TimeoutExpired:
                    target.write_text(str(i), encoding="utf-8")
            stdout, stderr = proc.communicate(timeout=4)
            return subprocess.CompletedProcess(proc.args, proc.returncode, stdout, stderr)
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.communicate()


@contextmanager
def process_name():
    """只修改本校验进程的 Linux comm。尾部的 CR、LF 均是名字本身的一部分。"""
    comm = Path("/proc/self/comm")
    previous = comm.read_bytes().removesuffix(b"\n")
    name = f"px{os.getpid()}\r\n"
    try:
        comm.write_bytes(name.encode())
        check(comm.read_bytes() == name.encode() + b"\n", "未能构造特殊进程名")
        yield name
    finally:
        comm.write_bytes(previous)


def linked_parent(cwd):
    """jump/.. 在 Unix 上落在 real，不能提前折叠到 cwd。"""
    real = cwd / "real"
    (real / "sub").mkdir(parents=True)
    (cwd / "jump").symlink_to("real/sub", target_is_directory=True)
    return real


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

    env = fresh_repository(cwd) if tool in ("gitwhy", "gitrecent") else None

    def run(*args, text="", code=0, lines=0, expected_stderr=None):
        nonlocal positive
        if tool == "watchfile":
            proc = observe(executable, cwd, *args)
        else:
            proc = subprocess.run([executable, *args], cwd=cwd, env=env, timeout=20,
                                  input=text.encode(), capture_output=True)
        check(proc.returncode == code, (args, proc.returncode, proc.stderr[:300]))
        if expected_stderr is not None:
            check(proc.stderr == expected_stderr, (args, proc.stderr[:300]))
        elif tool == "watchfile" and args:
            check(proc.stderr.splitlines() == [b"child-output"], proc.stderr[:300])
        elif code >= 2 and proc.stderr:
            check(proc.stderr.startswith((tool + ":").encode()), (args, proc.stderr[:300]))
        else:
            check(not proc.stderr, (args, proc.stderr[:300]))
        if lines:
            rows = [json.loads(row) for row in proc.stdout.splitlines()]
            check(len(rows) == lines, len(rows))
            model = Draft202012Validator({**schema, "$ref": "#/$defs/line"}) if tool == "logx" else validator
        else:
            rows = [json.loads(proc.stdout)]
            model = validator
        for row in rows:
            try:
                model.validate(row)
            except Exception as exc:
                raise AssertionError(f"{tool} {args} 输出结构不符合契约") from exc
            check(f"{row['tool']} {row['version']}" == version, version)
            positive += 1
            reject({**row, "ok": 0}, model)
            reject({k: v for k, v in row.items() if k != "result"}, model)
            reject({**row, "tool": "other"}, model)
        return rows[-1]

    def malformed(row, field, value):
        check(field in row["result"], (tool, field))
        copy = deepcopy(row)
        copy["result"][field] = value
        reject(copy)

    if tool == "runx":
        cmd = [sys.executable, "-I", "-c", "print('ok')"]
        if os.name == "posix":
            real = linked_parent(cwd)
            mark = cwd / "started"
            run("--json", "--out", "jump/../unexpected", "--", sys.executable, "-I", "-c",
                "import pathlib,sys; pathlib.Path(sys.argv[1]).touch()", str(mark), code=3)
            check(not mark.exists() and not any((p / "unexpected").exists() for p in (real, cwd)),
                  "禁止的目录链接不能被 .. 消去并启动子命令")
        dry = run("--json", "--dry-run", "--tail-bytes", "2", "--", *cmd)
        check("stdout_tail" not in dry["result"] and dry["result"]["exit_code"] is None, "预演")
        saved = run("--json", "--out", "record", "--tail-bytes", "2", "--", *cmd)
        for preview in (("--dry-run",), ()):
            occupied = run("--json", *preview, "--out", "record", "--", *cmd, code=3)
            check(occupied["result"] is None and occupied["error"]["code"] == "invalid_out"
                  and "未启动" in occupied["error"]["message"], "已有记录时必须明确拒绝启动")
        reject({**saved, "result": {**saved["result"], "stdout_tail": None}})
        run("show", "record", "--json")
        context = run("--json", "--context", "--out", "details", "--", *cmd)
        malformed(context, "context", 0)
        same = run("compare", "record", "record", "--json")
        check(all(same["result"][s]["byte_diff"]["first_changed_offset"] is None for s in ("stdout", "stderr")),
              "默认比较报告两路首差，相同则为 null")
        check(all(value is None for value in same["result"]["context"].values()), "未采集上下文时变化未知")
        for container, key in (("stdout", "byte_diff"), ("stderr", "byte_diff"), (None, "context")):
            broken = deepcopy(same)
            parent = broken["result"][container] if container else broken["result"]
            parent.pop(key)
            reject(broken)
        unknown = deepcopy(same)
        unknown["result"]["context"]["platform_changed"] = False
        reject(unknown)
        offsets = run("compare", "record", "record", "--byte-diff", "--json")
        for stream in ("stdout", "stderr"):
            check(offsets["result"][stream]["byte_diff"]["first_changed_offset"] is None, "相同流偏移")
        offsets["result"]["stderr"]["byte_diff"]["first_changed_offset"] = 0
        reject(offsets)
        delta = {"tool": "driftx", "version": "0.11.0", "command": "diff", "ok": True, "error": None,
                 "result": {"left": "hidden", "right": "hidden", "identical": True, "scope": ["path"],
                            "os_changed": False, "arch_changed": False, "tools": [], "env": [],
                            "path": {"equal": True, "reordered": False, "added": [], "removed": []}}}
        (cwd / "delta.json").write_text(json.dumps(delta), encoding="utf-8")
        diag = run("compare", "record", "record", "--drift-report", "delta.json", "--json")
        evidence = diag["result"]["diagnostics"]["drift"]
        check(evidence["identical"] and "hidden" not in json.dumps(diag), "离线诊断仅保留摘要")
        evidence["path_added"] = -1
        reject(diag)
        run("--json", "--out", "new", "--", sys.executable, "-I", "-c", "print('no')")
        changed = run("compare", "record", "new", "--text-diff", "--json", code=1)
        check(changed["error"]["code"] == "different" and changed["result"]["stdout"]["content_changed"], "输出差异")
        reject({**changed, "result": {**changed["result"], "equal": True}})
        changed["result"]["stdout"].pop("content_changed")
        reject(changed)
        # 相同命令只执行两次。stdout 在文本窗口之后不同，二进制 stderr 只有长度差。
        program = ("import sys,pathlib; p=pathlib.Path('launches'); b=p.exists(); "
                   "p.open('ab').write(b'+'); "
                   "sys.stdout.buffer.write(b'a'*65536+(b'B' if b else b'A')+b'private-body'); "
                   "sys.stderr.buffer.write(b'\\x00\\xff'+(b'X' if b else b''))")
        for name in ("first", "second"):
            run("--out", name, "--json", "--", sys.executable, "-I", "-c", program)
        direct = run("compare", "first", "second", "--json", code=1)
        check([direct["result"][s]["byte_diff"]["first_changed_offset"] for s in ("stdout", "stderr")] == [65536, 2]
              and "private-body" not in json.dumps(direct), "仅给两个目录即可定位双流首差，不显示流内容")
        args = ("compare", "first", "second", "--byte-diff", "--text-diff", "--json")
        diff = run(*args, code=1)
        check("private-body" not in json.dumps(diff) and not diff["result"]["argv_changed"], "比较泄露内容或参数不同")
        for stream, pos, status in (("stdout", 65536, "prefix_equal"), ("stderr", 2, "binary")):
            part = diff["result"][stream]
            check(part["byte_diff"]["first_changed_offset"] == pos and part["text_diff"]["status"] == status,
                  "完整字节偏移与文本窗口")
            for value in (None, -1, 2**63):
                broken = deepcopy(diff)
                broken["result"][stream]["byte_diff"]["first_changed_offset"] = value
                reject(broken)
        with (cwd / "second" / "stderr").open("r+b") as stream:
            stream.write(b"!")
        corrupt = run(*args, code=3)
        check(corrupt["result"] is None and corrupt["error"]["code"] == "invalid_record"
              and "private-body" not in json.dumps(corrupt), "损坏记录没有被完整拒绝")
        check((cwd / "launches").read_bytes() == b"++", "离线比较重新执行了命令")
        run("output", "record", "--stream", "stdout", "--json")
        # 只破坏元数据字符串的编码。已捕获的二进制流仍可按原字节比较。
        metadata = cwd / "record" / "run.json"
        original = metadata.read_bytes()
        check(b"print" in original, "缺少待损坏的命令参数")
        metadata.write_bytes(original.replace(b"print", b"pr\xffnt"))
        invalid = run("show", "record", "--json", code=3)
        check(invalid["error"]["code"] == "invalid_record" and invalid["result"] is None,
              "记录元数据不能以替换字符掩盖损坏字节")
        fail = run("--json", "--", sys.executable, "-I", "-c", "raise SystemExit(3)", code=1)
        check(fail["result"]["exit_code"] == 3 and fail["error"]["code"] == "nonzero_exit", "退出码")
        reject({**fail, "error": None})
        run("--json", "--", str(cwd / "absent-bin"), code=4)
    elif tool == "logx":
        control = "中文\x1b[31m\t正文"
        original = run("--json", "-", text=control + "\n")
        check(original["result"]["events"][0]["message"] == control, "JSON 中保留原始消息")
        data = '{"level":"ERROR","msg":"bad","service":"api"}\n{"msg":"ok"}\n'
        common = ("--json", "--input-format", "jsonl")
        run(*common, "--field", "service=api", "-", text=data)
        timed = '{"level":"INFO","service":"api","time":"2026-01-02T12:00:00Z","msg":"ok"}\n'
        run(*common, "--stats", "--bucket", "5m", "--group-by", "service", "--top", "1", "-", text=timed)
        windows = ("--compare-window", "2026-01-01/2026-01-02",
                   "--compare-window", "2026-01-02/2026-01-03")
        comparison = run(*common, "--stats", *windows, "--group-by", "service", "-", text=timed + data)
        summary = comparison["result"]["stats"]["comparison"]
        check(summary["totals"]["count_change_pct"] is None and summary["by_field"]["added"] == 1
              and summary["untimed"] == 2, "比较空基线和无时间命中")
        summary["current"]["seconds"] = 0
        reject(comparison)
        summary["current"]["seconds"] = 86400
        summary["by_field"]["groups"][0]["status"] = "invalid"
        reject(comparison)
        stats = run(*common, "--stats", "-", text=data)
        reject(stats, Draft202012Validator({**schema, "$ref": "#/$defs/line"}))
        check(stats["result"]["matched"] == 2, "统计")
        grouped = run(*common, "--stats", "--group-by", "service", "--top", "1", "-", text=data)
        stats = grouped["result"]["stats"]["by_field"]
        check(stats["distinct"] == 2 and stats["omitted"] == 1 and len(stats["groups"]) == 1, "分组及未展示条数")
        check("ratio_key" not in stats and {"ratio_count", "ratio_pct"}.isdisjoint(stats["groups"][0]),
              "未启用占比时不应出现占比字段")
        stats["groups"][0]["count"] = 0
        reject(grouped)
        requests = (Path(__file__).resolve().parents[2] /
                    "xutils-go/internal/logx/cli/testdata/requests.jsonl").read_text(encoding="utf-8")
        ratio = run(*common, "--stats", "--group-by", "service", "--ratio-field", "status=503", "-", text=requests)
        field = ratio["result"]["stats"]["by_field"]
        check(ratio["result"]["matched"] == 4 and field["ratio_key"] == "status" and field["ratio_key_filtered"] is False
              and [(g["value"], g["ratio_count"], g["count"], g["ratio_pct"]) for g in field["groups"]]
              == [("api", 2, 3, 66.67), ("web", 1, 1, 100)], "按全部命中分组计算占比")
        for key, value in (("ratio_pct", 101), ("ratio_count", -1), ("ratio_count", 0.5),
                           ("ratio_pct", None), ("ratio_count", None)):
            broken = deepcopy(ratio)
            group = broken["result"]["stats"]["by_field"]["groups"][0]
            if value is None:
                group.pop(key)
            else:
                group[key] = value
            reject(broken)
        restricted = run(*common, "--stats", "--group-by", "service", "--ratio-field", "status=503",
                         "--field", "status=503", "--top", "1", "-", text=requests)
        limited = restricted["result"]["stats"]["by_field"]
        check(limited["ratio_key_filtered"] is True and limited["omitted"] == 1 and
              limited["groups"][0]["count"] == limited["groups"][0]["ratio_count"] == 2, "同字段筛选改变分母")
        limited.pop("ratio_key_filtered")
        reject(restricted)
        field.pop("ratio_key")
        reject(ratio)
        pair = run(*common, "--stats", "--group-by", "service", "--group-with", "status",
                   "--top", "1", "-", text=requests)
        pairs = pair["result"]["stats"]["by_pair"]
        check(pairs["fields"] == ["service", "status"] and pairs["distinct"] == 3
              and pairs["omitted"] == 2 and pairs["top"] == 1 and pair["result"]["matched"] == 4
              and "by_field" not in pair["result"]["stats"] and pairs["groups"] == [
                  {"values": [{"type": "string", "value": "api"}, {"type": "number", "value": "503"}], "count": 2}
              ], "双字段排名或未展示命中数")
        broken = deepcopy(pair)
        broken["result"]["stats"]["by_pair"]["fields"] = ["service", "service"]
        reject(broken)
        broken = deepcopy(pair)
        broken["result"]["stats"]["by_pair"]["groups"][0]["values"][1]["value"] = 503
        reject(broken)
        broken = deepcopy(pair)
        broken["result"]["stats"]["by_pair"]["groups"][0]["count"] = 0
        reject(broken)
        pairs["groups"][0]["values"].pop()
        reject(pair)
        run(*common, "--stats", "--group-by", "service", "--group-by", "level", "-", text=data, code=2)
        run(*common, "--level=", "-", text=data, code=3)
        run("--json", "-f", "--timeout=", "-", text=requests, code=3, lines=1)
        run("--json", "--idle-timeout=", "-", text=requests, code=2)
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
        quality = ("--json", "--input-format", "jsonl", "--quality", "--assert", "boolean:/ok")
        good = run(*quality, "-", text='{"ok":true}\n')
        check("oversized_records" not in good["result"], "没有超长记录时应省略计数")
        reject({**good, "result": {**good["result"], "oversized_records": 1}})
        rules = {"schema": "jsoncheck.rules.v1", "assertions": ["boolean:/ok"]}
        rule_schema = json.loads((schemas / "jsoncheck-rules.schema.json").read_text(encoding="utf-8"))
        local_only(rule_schema)
        Draft202012Validator.check_schema(rule_schema)
        rule_model = Draft202012Validator(rule_schema)
        rule_model.validate(rules)
        path = cwd / "规则.json"
        path.write_text(json.dumps(rules), encoding="utf-8")
        file_args = ("--json", "--input-format", "jsonl", "--quality", "--rules", path.name, "-")
        check(run(*file_args, text='{"ok":true}\n') == good, "内联和文件规则不一致")
        check("min_records_met" not in good["result"]
              and {"empty_strings", "enum_mismatches"}.isdisjoint(good["result"]["pointers"][0]),
              "旧规则不应增加未启用的统计字段")
        values = {"schema": rules["schema"], "assertions": ["string:/msg", "string:/service"],
                  "min_records": 1, "non_empty": ["/msg"], "enums": {"/service": ["allowed-value"]}}
        rule_model.validate(values)
        path.write_text(json.dumps(values), encoding="utf-8")
        empty = run(*file_args, text="", code=1)
        check(empty["error"]["code"] == "quality_failed" and empty["result"]["min_records_met"] is False
              and empty["result"]["records"] == empty["result"]["invalid"] == 0
              and not empty["result"]["samples"], "整批不足不能计作失败行")
        malformed(empty, "min_records_met", True)
        passed = run(*file_args, text='{"msg":" ","service":"allowed-value"}\n')
        check(passed["result"]["min_records_met"] is True, "非空字符串允许空格")
        malformed(passed, "min_records_met", False)
        rejected = run(*file_args, text='{"msg":"","service":"hidden-value"}\n', code=1)
        report = rejected["result"]
        check(report["invalid"] == report["assertion_failures"] == 1
              and report["pointers"][0]["empty_strings"] == report["pointers"][1]["enum_mismatches"] == 1
              and sorted(s["code"] for s in report["samples"]) == ["empty_string", "enum_mismatch"]
              and all(v not in json.dumps(rejected) for v in ("allowed-value", "hidden-value")),
              "同一行两个问题只计一次失败，且不暴露输入或枚举值")
        for index, key in enumerate(("empty_strings", "enum_mismatches")):
            broken = deepcopy(rejected)
            broken["result"]["pointers"][index][key] = -1
            reject(broken)
        for invalid in ({**rules, "extra": "hidden"}, {**rules, "assertions": []},
                        {**values, "min_records": -1}, {**values, "non_empty": ["/msg", "/msg"]},
                        {**values, "enums": {"/service": []}}):
            reject(invalid, rule_model)
            path.write_text(json.dumps(invalid), encoding="utf-8")
            failure = run(*file_args, text='{"ok":true}\n', code=3)
            check(failure["result"] is None and failure["error"]["code"] == "invalid_rules"
                  and "hidden" not in json.dumps(failure), "非法规则处理")
            failure["error"]["code"] = "quality_failed"
            reject(failure)
        bad = run(*quality, "--sample-limit", "1", "-", text='{"ok":"hidden"}\n{}\n', code=1)
        check(bad["command"] == "quality" and bad["error"]["code"] == "quality_failed"
              and "hidden" not in json.dumps(bad) and bad["result"]["omitted"] == 1, "聚合与脱敏")
        samples = bad["result"]["samples"]
        check(len(samples) == 1 and samples[0]["record_line"] == 1, "样本限额及物理行号")
        # 复用失败报告逐项破坏计数和记录归属，不需要在常规回归中读入超大文件。
        for invalid_count in (0, -1, True):
            reject({**bad, "result": {**bad["result"], "oversized_records": invalid_count}})
        misplaced = deepcopy(bad)
        misplaced["result"]["samples"][0]["code"] = "input_too_large"
        reject(misplaced)
        samples[0]["record_line"] = 0
        reject(bad)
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
        baseline = run("--baseline", "a", "a", "b", "--json", code=1, lines=2)
        check(baseline["command"] == "baseline" and "secret" not in json.dumps(baseline), "基准结构")
        opts = ("--structure", "--json", "--pointer", "/api")
        run("diff", "a", "a", *opts)
        row = run("diff", "a", "b", *opts, code=1)
        check("secret" not in json.dumps(row) and [(x["pointer"], x["kind"]) for x in row["result"]["changes"]]
              == [("/api/1", "type_changed"), ("/api/2", "added")], "按数组下标定位")
        row["result"]["changes"][1]["before_type"] = "string"
        reject(row)
    elif tool == "kvx":
        def kvx(command, *args, code=0, error=None, text=""):
            row = run(command, "--json", *args, code=code, text=text)
            check(row["command"] == command and row["ok"] == (code == 0)
                  and (row["error"] or {}).get("code") == error
                  and (row["result"] is None) == (code >= 2), (command, code, error))
            if command == "check" or "--keys-only" in args:
                check("secret" not in json.dumps(row), "键比较和检查不得披露配置值")
            return row

        def without(row, field):
            damaged = deepcopy(row)
            del damaged["result"][field]
            reject(damaged)

        (cwd / "example.env").write_bytes(b"PORT=80\nNAME=\n")
        target = "中文 配置.env"
        (cwd / target).write_bytes("\ufeffPORT=secret1\r\nPORT=secret2\r\nOTHER=中文\r\n".encode())
        inspected = kvx("inspect", target)
        result = inspected["result"]
        check(result["count"] == 2 and result["duplicate_count"] == 1 and result["keys"] == ["PORT", "OTHER"]
              and result["entries"][0] == dict(key="PORT", section="", line=2, occurrences=2)
              and all("value" not in e for e in result["entries"]) and "secret" not in json.dumps(inspected),
              "检查保留重复次数，隐藏值")
        revealed = kvx("inspect", "--reveal", target)
        check([e["value"] for e in revealed["result"]["entries"]] == ["secret2", "中文"], "显式查看最后一次赋值")
        del revealed["result"]["entries"][0]["value"]
        reject(revealed)
        without(inspected, "duplicate_count")
        inspected["result"]["entries"][0]["occurrences"] = 0
        reject(inspected)
        kvx("inspect", "absent.env", code=4, error="not_found")
        got = kvx("get", target, "PORT")
        check(got["result"]["value"] == "secret2" and got["result"]["line"] == 2, "查询重复键")
        malformed(got, "line", None)
        missing = kvx("get", target, "NAME", code=1, error="missing_key")
        malformed(missing, "value", "")
        reject({**missing, "result": None})

        same = kvx("diff", target, target)
        without(same, "different")
        malformed(same, "only_left", ["PORT"])
        reject({**same, "result": {**same["result"], "duplicates": []}})
        changed = kvx("diff", "example.env", target, code=1, error="not_identical")
        result = changed["result"]
        check(result["only_left"] == ["NAME"] and result["only_right"] == ["OTHER"]
              and result["different"] == [dict(key="PORT")] and "secret" not in json.dumps(changed), "默认差异隐藏值")
        shown = kvx("diff", "--reveal", "example.env", target, code=1, error="not_identical")
        check(shown["result"]["different"] == [dict(key="PORT", left="80", right="secret2")], "显式差异方向与原值")
        del shown["result"]["different"][0]["right"]
        reject(shown)
        reject({**changed, "result": {**result, "only_left": [], "only_right": [], "different": []}})
        result["different"][0]["right_count"] = 2
        reject(changed)

        keys = ("diff", "--keys-only", target, "-")
        equal = kvx(*keys, text="PORT=secret3\nPORT=secret4\nOTHER=secret5\n")
        check(equal["result"]["duplicates"] == [dict(key="PORT", left_count=2, right_count=2)],
              "次数相同仍列出重复键，忽略值差异")
        without(equal, "duplicates")
        without(equal, "keys_only")
        for field, value in (("left", target), ("different", []), ("value", "secret")):
            reject({**equal, "result": {**equal["result"], field: value}})
        unequal = kvx(*keys, text="PORT=secret3\nOTHER=secret5\n", code=1, error="not_identical")
        check(unequal["result"] == dict(keys_only=True, identical=False, only_left=[], only_right=[],
              duplicates=[dict(key="PORT", left_count=2, right_count=1)]), "仅重复次数不同也算差异")
        malformed(unequal, "duplicates", [dict(key="PORT", left_count=1, right_count=1)])
        unequal["result"]["duplicates"][0]["value"] = "secret"
        reject(unequal)
        kvx(*keys, text="secret-invalid\n", code=3, error="invalid_line")

        cmd = ("check", "--template", "example.env", "--type", "PORT:integer", "--reject-extra")
        kvx(*cmd, "example.env")
        (cwd / "rules.json").write_bytes(b'{"required":["PORT"],"types":{"PORT":"integer"}}')
        rules = ("check", "--rules", "rules.json")
        kvx(*rules, "example.env")
        failed = kvx(*rules, target, code=1, error="check_failed")
        check(failed["result"]["type_mismatches"] == [dict(key="PORT", expected_type="integer")], "类型不符")
        failed["result"]["type_mismatches"][0]["value"] = "secret"
        reject(failed)
        bad = kvx(*cmd, target, code=1, error="check_failed")
        result = bad["result"]
        check(result["missing"] == ["NAME"] and result["extra"] == ["OTHER"] and result["type_mismatches"]
              and result["duplicates"] == [dict(key="PORT", template_count=1, actual_count=2)], "模板检查")
        malformed(bad, "valid", True)
        kvx(*rules, "--non-empty", target, code=2, error="usage")
        (cwd / "rules.json").write_bytes(b'{"required":[],"required":["secret"]}')
        invalid = kvx(*rules, target, code=3, error="invalid_rules")
        reject({**invalid, "command": "diff"})
        reject({**invalid, "result": result})
        reject({**invalid, "error": {**invalid["error"], "value": "secret"}})
    elif tool == "envx":
        (cwd / "test.env").write_bytes(b"A=secret\nB=\n")
        args = ("--json", "--file", "test.env")
        from_stdin = ("--json", "--file", "-")
        sample = "-=synthetic\n--demo=other\n"
        literal = run(*from_stdin, "--", "-", text=sample)
        check(literal["result"]["name"] == "-" and literal["result"]["value"] == "synthetic",
              "单横杠可以作为配置键查询")
        batch = run(*from_stdin, "--check", "--", "-", "--demo", text=sample)
        check([v["name"] for v in batch["result"]["checks"]] == ["-", "--demo"]
              and "synthetic" not in json.dumps(batch), "批查须保留名称并隐藏值")
        listing = run(*from_stdin, text=sample)
        check("synthetic" not in json.dumps(listing), "枚举配置键时不披露值")
        for name in ("", "A\0B"):
            malformed(literal, "name", name)
            for result, field in ((batch, "checks"), (listing, "variables")):
                broken = deepcopy(result)
                broken["result"][field][0]["name"] = name
                reject(broken)
        bad = run(*from_stdin, text="A=one\nA\0B=synthetic\n", code=3)
        check(bad["result"] is None and bad["error"]["code"] == "invalid_line"
              and "synthetic" not in json.dumps(bad), "配置键非法时不能输出部分结果或原文")
        names = run(*args)
        rows = names["result"]["variables"]
        check(len(rows) == 2 and all("value" not in r for r in rows) and "secret" not in json.dumps(names),
              "枚举默认不显示原值")
        rows[0]["value"] = "secret"
        reject(names)
        shown = run(*args, "--reveal")
        check([r["value"] for r in shown["result"]["variables"]] == ["secret", ""], "显式枚举显示变量值")
        run(*args, "A")
        checked = run(*args, "--check", "--non-empty", "A", "B", "C", code=1)
        items = checked["result"]["checks"]
        check([(x["state"], x["passed"]) for x in items] ==
              [("non_empty", True), ("empty", False), ("missing", False)], "三态")
        items[0]["value"] = "secret"
        reject(checked)
        run("--json", "--file", "missing", "A", code=4)
        # 只把合成变量交给清单检查，防止误把宿主环境写入测试输出。
        env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR") if k in os.environ}
        env.update(XR_VALUE="synthetic-check-value", XR_EMPTY="")
        names = "\ufeffXR_VALUE\r\nXR_EMPTY\nXR_MISSING\nXR_VALUE"
        (cwd / "names.txt").write_bytes(names.encode())
        opts = ("--json", "--check", "--names-from")
        checked = run(*opts, "names.txt", "--non-empty", code=1)
        result = checked["result"]
        check(result["summary"] == {"total": 4, "missing": 1, "empty": 1, "passed": 2}
              and checked["error"]["code"] == "check_failed", "清单汇总")
        check([(c["name"], c["state"], c["passed"]) for c in result["checks"]] == [
            ("XR_VALUE", "non_empty", True), ("XR_EMPTY", "empty", False),
            ("XR_MISSING", "missing", False), ("XR_VALUE", "non_empty", True)], "清单顺序与重复项")
        check("synthetic-check-value" not in json.dumps(checked), "检查泄露环境变量值")
        for patch in ({"empty": -1}, {"passed": True}, {"value": "unexpected"}):
            broken = deepcopy(checked)
            broken["result"]["summary"].update(patch)
            reject(broken)
        del result["summary"]["passed"]
        reject(checked)
        ok = run(*opts, "-", text="XR_EMPTY\nXR_VALUE\n")
        check(ok["result"]["summary"] == {"total": 2, "missing": 0, "empty": 1, "passed": 2}, "存在性检查")
        bad = run(*opts, "-", text="XR_VALUE\nBAD=never-print-this\n", code=3)
        check(bad["result"] is None and bad["error"]["code"] == "invalid_name"
              and "never-print-this" not in json.dumps(bad), "全量校验并保护无效行")
        run(*opts, "missing", code=4)
    elif tool == "driftx":
        if os.name == "posix":
            real = linked_parent(cwd)
            (real / "snapshot").symlink_to("state.json")
            (real / "state.json").write_bytes(b"original")
            (cwd / "state.json").write_bytes(b"other")
            for preview in (("--dry-run",), ()):
                conflict = run("snapshot", "--json", *preview, "--scope", "path", "jump/../snapshot", code=3)
                check(conflict["error"]["code"] == "snapshot_conflict" and conflict["result"] is None,
                      "末段链接应报告快照冲突")
            check((cwd / "state.json").read_bytes() == b"other" and (real / "snapshot").is_symlink()
                  and (real / "state.json").read_bytes() == b"original", "链接和两个同名文件都应保留原状")
            run("snapshot", "--json", "--scope", "path", "jump/../fresh.json")
            check(json.loads((real / "fresh.json").read_bytes())["schema"] == "driftx.snapshot.v1"
                  and not (cwd / "fresh.json").exists(), "新快照应写入实际父目录")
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
        env = {"XR_SELECTED": "D04ValueA"}
        if os.name == "nt":
            env["SystemRoot"] = os.environ["SystemRoot"]
        snap = ("snapshot", "--scope", "env", "--vars-file", "vars.txt", "--json")
        default = run(*snap, "states.json")
        baseline = (cwd / "states.json").read_bytes()
        check(json.loads(baseline)["schema"] == "driftx.snapshot.v2"
              and b"D04ValueA" not in baseline and "D04ValueA" not in json.dumps(default), "默认仅记录环境变量状态")
        explicit = run(*snap, "--env-values", "values.json")
        check("D04ValueA" in json.dumps(explicit) and b"D04ValueA" in (cwd / "values.json").read_bytes(),
              "原值采集必须明确请求")
        env["XR_SELECTED"] = "D04ValueB"
        run("check", "--scope", "env", "--vars-file", "vars.txt", "--json", "values.json", code=1)
        for preview in (("--dry-run",), ()):
            conflict = run("snapshot", "--json", *preview, "--scope", "path", "states.json", code=3)
            check(conflict["error"]["code"] == "snapshot_conflict" and conflict["result"] is None
                  and (cwd / "states.json").read_bytes() == baseline, "不能替换已有快照")
            reject({**conflict, "command": "check"})
        for command in ("snapshot", "check"):
            invalid = run(command, "--tools-file=", "--json", "states.json", code=3)
            check(invalid["error"]["code"] == "invalid_path" and invalid["result"] is None, "空工具清单路径")
            check((cwd / "states.json").read_bytes() == baseline, "无效路径不得覆盖快照")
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
        hidden = run("--json", "--command-line", name)
        files = hidden["result"]["processes"]
        check(hidden["result"]["queries"] is None and all("command_line" not in p for p in files),
              "按命令行查找不允许回显")
        files[0]["command_line"] = "not-requested"
        reject(hidden)
        visible = run("--json", "--show-command-line", name)
        check(all("command_line" in p for p in visible["result"]["processes"]), "显式请求命令行")
        malformed(visible, "command_line_unavailable", -1)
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
            if sys.platform == "linux":
                with process_name() as name:
                    items = run("--json", "port", port)["result"]["listeners"]
                    check(any(x["pid"] == os.getpid() and x["name"] == name for x in items),
                          "端口归属必须保留内核换行符之前的进程原名")
            plain = run("--json", "port", port)
            check("diagnostics" not in plain, "默认无诊断")
            listeners = plain["result"]["listeners"]
            check(any(item["pid"] == os.getpid() for item in listeners), "回环监听者已确认")
            # 混合归属保留每条监听证据，未知进程号只能用 null 表达。
            unknown = {**listeners[0], "pid": None, "name": ""}
            listeners.append(unknown)
            plain["result"]["listener_count"] += 1
            validator.validate(plain)
            unknown["pid"] = 0
            reject(plain)
            evidence = run("--json", "--explain", "port", port)
            check(os.getpid() in evidence["diagnostics"]["evidence"]["confirmed_pids"], "归属证据")
            bindings = evidence["diagnostics"]["evidence"]["bindings"]
            check(any(b["address"] == "127.0.0.1" and b["family"] == "ipv4" and b["port"] == int(port)
                      and os.getpid() in b["confirmed_pids"] and b["unresolved"] == 0 for b in bindings),
                  "回环监听地址必须能对应到实际持有者")
            for key, value in (("confirmed_pids", [0]), ("port", 0), ("unresolved", -1)):
                broken = deepcopy(evidence)
                broken["diagnostics"]["evidence"]["bindings"][0][key] = value
                reject(broken)
            row = run("--json", "--diagnostics", "port", port)
            check(row["diagnostics"]["observation"] == "observed"
                  and any(x["pid"] == os.getpid() for x in row["result"]["listeners"]), "仅观察本机临时监听")
            row["diagnostics"]["scope"] = "process_listeners"
            reject(row)
            run("--json", "--diagnostics", "pid", str(os.getpid()))
    elif tool == "whichx":
        row = run("--json", "git")
        check(row["result"]["selected"] == row["result"]["candidates"][0]["path"], "首条路径")
        invalid_index = deepcopy(row)
        invalid_index["result"]["candidates"][0]["path_index"] = 0
        reject(invalid_index)
        run("--json", "xr-does-not-exist-8137", code=1)
        snapshot = cwd / "env.json"
        for content in (r'{"PATH":"one","p\u0061th":"synthetic"}',
                        r'{"path":".","pathext":".EXE","PATH\u0045XT":"synthetic"}'):
            snapshot.write_text(content, encoding="utf-8")
            duplicate = run("--env", snapshot.name, "--json", "git", code=3)
            check(duplicate["error"]["code"] == "invalid_env_file" and duplicate["result"] is None
                  and "synthetic" not in json.dumps(duplicate), "重复字段必须在选择程序前拒绝")
            reject({**duplicate, "result": row["result"]})
        # 使用有效 JSON 和合法尾空白，只让字节上限决定失败。
        payload = b'{"path":"."}'
        with snapshot.open("wb") as stream:
            stream.write(payload)
            stream.write(b" " * (8 * 1024 * 1024 + 1 - len(payload)))
        bad = run("path", "--env", snapshot.name, "--json", code=3)
        check(bad["error"]["code"] == "invalid_env_file", "超限快照不是缺失文件")
        if os.name == "posix":
            # 两个目录都有同名程序。路径、候选元数据和摘要必须取自同一个文件。
            name = "xr-path-identity"
            (cwd / "real/child").mkdir(parents=True)
            (cwd / "link").symlink_to("real/child", target_is_directory=True)
            payload = b"through-link\n"
            target = cwd / "real" / name
            for file, data in [(cwd / name, b"other\n"), (target, payload)]:
                file.write_bytes(data)
                file.chmod(0o700)
            env = {"PATH": "link/..", "LANG": "C"}
            result = run("resolve", "--stat", "--hash", "--json", name)["result"]
            first = result["candidates"][0]
            check(result["selected"] == first["path"] and Path(first["path"]).is_absolute()
                  and Path(first["path"]).samefile(target), "链接后上级目录的实际命中")
            # 快照本身和 PATH 的目录都必须按实际对象读取，不能误用 cwd 的超限同名文件。
            (cwd / "real" / snapshot.name).write_text('{"path":"real"}', encoding="utf-8")
            hit = run("resolve", name, "--env", "link/../env.json", "--json")["result"]
            check(Path(hit["selected"]).samefile(target), "应按快照路径中的真实目录查找")
            check(first["size_bytes"] == len(payload)
                  and first["content_hash"] == hashlib.sha256(payload).hexdigest()[:16], "候选详情来源")
            env = {"PATH": f"{name}/..", "LANG": "C"}
            run("--json", name, code=1)
    elif tool == "pathx":
        malformed(run("normalize", "--json", "./src/../file"), "normalized", 2)
        (cwd / "file").write_bytes(b"ok")
        physical = run("resolve", "--json", "file")
        check(physical["result"]["mode"] == "physical" and not physical["result"]["is_symlink"],
              "物理解析普通文件")
        malformed(physical, "is_symlink", 0)
        for command, args in [("split", ["foo.txt"]), ("relative", [str(cwd), str(cwd / "foo")]),
                              ("join", ["d", "file"]), ("same", ["file", "file"]),
                              ("basename", ["a/b"]), ("dirname", ["a/b"]), ("absolute", ["file"])]:
            run(command, "--json", *args)
    elif tool == "gitrecent":
        row = run("--json")
        check(row["result"]["commit_count"] == 2, "样本提交数")
        malformed(row, "commit_count", -1)
        conflict = run("--staged-content", "data", "--json", code=2)
        check(conflict["error"]["code"] == "usage" and conflict["result"] is None,
              "原始暂存内容不能混入 JSON 输出")
        run("--json", "--group", "directory")
        pair = ("--json", "--net", "--range", "HEAD~1..HEAD")
        net = run(*pair, "--status", "M")
        check(net["result"]["change_count"] == 1, "两端净变化")
        malformed(net, "status", "MM")
        net["result"]["changes"][0]["old_path"] = "unexpected"
        reject(net)
        (cwd / "data").rename(cwd / "moved")
        unstaged = run("--json", "--unstaged")
        check(unstaged["result"]["changes"][0]["status"] == "D", "工作树删除")
        malformed(unstaged, "source", "history")
        new = run("--json", "--untracked")
        check(new["result"]["source"] == "untracked" and new["result"]["changes"][0]["status"] == "?",
              "未跟踪来源")
        new["result"]["changes"][0]["status"] = "A"
        reject(new)
        for args in (["add", "-A"], ["commit", "-qm", "rename"]):
            subprocess.run(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                            "-c", "core.hooksPath=hooks-disabled", *args], env=env, cwd=cwd,
                           check=True, capture_output=True, timeout=15)
            if args[0] == "add":
                staged = run("--json", "--staged", "--renames")
                check(staged["result"]["source"] == "staged"
                      and staged["result"]["changes"][0]["status"] == "R", "暂存改名")
                staged["result"]["range"] = net["result"]["range"]
                reject(staged)
        net = run(*pair, "--renames", "--status", "R")
        change = net["result"]["changes"][0]
        check((change["old_path"], change["path"], change["similarity"]) == ("data", "moved", 100),
              "显式按内容识别重命名")
        malformed(net, "renames", False)
        change["similarity"] = 101
        reject(net)
        run(*pair, "--status", "X", code=3)
    elif tool == "gitwhy":
        latest = run("--json", "data")
        row = run("--json", "--lines", "1:2", "data")
        malformed(row, "start_line", 0)
        row = run("--json", "--compare", "HEAD~1", "--lines", "1:4", "data")
        changes = row["result"]["changes"]
        check([c["status"] for c in changes] == ["unchanged", "changed", "after_only", "missing"], "行归属")
        changes[0]["before"] = None
        reject(row)
        original = run("--json", "--revision", "HEAD", "data")
        check(latest["result"]["sha"] == original["result"]["sha"], "与指定修订的结果一致")
        # 文件名不存在，Git 的模式解释却可以命中 data。
        for opts in [(), ("--history", "2"), ("--revision", "HEAD")]:
            literal = run("--json", *opts, "d[ae]ta", code=4)
            check(literal["result"] is None and literal["error"]["code"] == "no_history", "禁止模式误命中")
    elif tool == "hashx":
        folder = cwd / "tree"
        folder.mkdir()
        (folder / "data").write_bytes(b"abc")
        first = run("--json", "tree/data")
        malformed(first, "files", "data")
        run("compare", "--json", "tree/data", "tree/data")
        manifest = run("manifest", "--json", "tree")
        (cwd / "list.json").write_text(json.dumps(manifest), encoding="utf-8")
        run("verify", "--json", "list.json")
        empty = cwd / "empty"
        empty.mkdir()
        snapshot = run("manifest", "--json", "empty")
        (cwd / "empty.json").write_text(json.dumps(snapshot), encoding="utf-8")
        empty.rmdir()
        missing = run("verify", "--json", "--strict", "empty.json", code=4)
        check(missing["result"] is None and missing["error"]["code"] == "not_found",
              "空清单也必须核实严格扫描的根目录")
        invalid = deepcopy(manifest)
        invalid["result"]["file_count"] = 2
        (cwd / "count.json").write_text(json.dumps(invalid), encoding="utf-8")
        run("verify", "--json", "count.json", code=3)
        wrong = deepcopy(manifest)
        wrong["result"]["files"][0]["size"] += 1
        (cwd / "size.json").write_text(json.dumps(wrong), encoding="utf-8")
        mismatch = run("verify", "--json", "size.json", code=1)
        check(mismatch["result"]["mismatched"] == 1 and
              mismatch["result"]["files"][0]["error"]["code"] == "size_mismatch", "清单大小必须与实读字节相等")
        run("duplicates", "--json", "tree")
        run("diff", "--json", "tree", "tree")
        run("diff", "--json", "--manifests", "list.json", "list.json")
        (folder / "old").mkdir()
        before = run("manifest", "--json", "--directories", "tree")
        check(before["result"]["directories"] == ["old"], "保留空目录")
        (cwd / "before.json").write_text(json.dumps(before), encoding="utf-8")
        run("verify", "--json", "before.json", "--strict")
        (folder / "old").rename(folder / "new")
        (folder / "data").rename(folder / "other")
        after = run("manifest", "--directories", "--json", "tree")
        (cwd / "after.json").write_text(json.dumps(after), encoding="utf-8")
        (cwd / "tree").rename(cwd / "moved")
        diff = run("diff", "--manifests", "before.json", "after.json", "--renames", "--json", code=1)
        result = diff["result"]
        check(result["added_directories"] == ["new"] and result["removed_directories"] == ["old"]
              and result["rename_candidates"][0]["removed"] == ["data"], "独立于原目录的离线比较")
        malformed(diff, "changed_count", -1)
        run("diff", "--manifests", "list.json", "after.json", "--json", code=3)
        run("--json", "missing", code=4)
    elif tool in ("headx", "encx", "linex"):
        (cwd / "data").write_bytes("中文\n".encode())
        row = run("--json", "data")
        malformed(row, "files", -1)
        if tool == "headx":
            hidden = row["result"]["files"][0]
            check(hidden["magic"] is None and hidden["text"]["preview"] is None, "默认隐藏开头字节和首行")
            preview = run("--preview", "--json", "data")
            visible = preview["result"]["files"][0]
            check(visible["text"]["preview"] == "中文" and visible["magic"] == "中文\n".encode().hex(),
                  "明示预览可读回")
            visible["magic"] = "00" * 9
            reject(preview)
            # 保留本地文件头，只改中央目录或末尾的磁盘编号。
            with zipfile.ZipFile(cwd / "one.zip", "w") as archive:
                archive.writestr("item", b"x")
            with zipfile.ZipFile(cwd / "empty.zip", "w"):
                pass
            data = (cwd / "one.zip").read_bytes()
            (cwd / "bad.zip").write_bytes(data.replace(b"PK\x01\x02", b"XX\x01\x02", 1))
            (cwd / "short.zip").write_bytes(data[:4])
            (cwd / "split.zip").write_bytes(data[:-18] + b"\x01\x00" + data[-16:])
            plain = run("--entries", "--json", "one.zip")
            info = plain["result"]["files"][0]["zip"]
            check(info["entries"] == ["item"] and "diagnostic" not in info, "默认目录输出")
            opts = ("--entries", "--diagnose", "--json")
            report = run(*opts, "one.zip", "empty.zip", "bad.zip", "short.zip", "split.zip")
            files = report["result"]["files"]
            check([f["zip"]["diagnostic"]["status"] for f in files] ==
                  ["complete", "empty", "invalid", "incomplete", "unsupported"], "目录诊断与输入顺序")
            for patch in ({"status": "other"}, {"limit": 0}):
                broken = deepcopy(report)
                broken["result"]["files"][0]["zip"]["diagnostic"].update(patch)
                reject(broken)
            del files[0]["zip"]["diagnostic"]["reason"]
            reject(report)
            limited = run(*opts, "-", text="PK\x03\x04" + "x" * 65536)
            diagnostic = limited["result"]["files"][0]["zip"]["diagnostic"]
            check(diagnostic["status"] == "limited" and diagnostic["limit"] == 65536, "标准输入前缀限制")
            del diagnostic["limit"]
            reject(limited)
            run("--diagnose", "--json", "one.zip", code=2)
        if tool == "linex":
            (cwd / "partial").mkdir()
            (cwd / "partial" / "ok.txt").write_bytes(b"ok\n")
            (cwd / "partial" / "bad.txt").write_bytes(b"\xff")
            partial = run("--json", "partial", code=1)
            errors = partial["result"]["errors"]
            check(partial["result"]["files"] == 1 and len(errors) == 1, "保留已统计文件和逐项错误")
            for field in ("path", "code", "message"):
                broken = deepcopy(partial)
                del broken["result"]["errors"][0][field]
                reject(broken)
            errors[0]["code"] = ""
            reject(partial)
            text = "\ufeff" + "a" * 65531 + "中\r\n🙂\n"
            stats = run("--json", "--text-metrics", "-", text=text)["result"]
            check(stats["metrics"] == {"bytes": len(text.encode()), "scalars": len(text) - 1, "words": 2}
                  and stats["longest"] == 65532 and stats["lines"] == 2, "跨块 Unicode 及换行统计")
            hist = run("--json", "--histogram", "data")
            check(hist["result"]["histogram"]["0-40"] == 1, "短行统计")
            hits = run("--json", "--longer-than", "1", "data")
            check(hits["result"]["hits"] == [{"path": "data", "line": 1, "length": 2}], "按码点记录命中")
            check(hits["result"]["longest_at"] == hits["result"]["hits"][0], "最长行与超长行命中位置一致")
            check(stats["longest_at"] == {"path": "-", "line": 1, "length": 65532}, "跨块最长行位置")
            hits["result"]["longest_at"]["line"] = 0
            reject(hits)
            blank = run("--json", "-", text="")
            check(blank["result"]["longest_at"] is None, "空文本没有最长行位置")
            blank["result"]["longest_at"] = {"path": "-", "line": 1, "length": 0}
            reject(blank)
        if tool == "encx":
            check(row["result"]["files"][0]["encoding_basis"] == "utf8", "多字节 UTF-8 校验依据")
            plain = b"id,name\n1,Alice\n"
            exported = b"\xef\xbb\xbf" + plain.replace(b"\n", b"\r\n")
            (cwd / "a.csv").write_bytes(plain)
            (cwd / "b.csv").write_bytes(exported)
            (cwd / "empty.csv").write_bytes(b"")
            read = run("--json", "a.csv", "b.csv", "empty.csv")
            files = read["result"]["files"]
            check([(f["encoding_basis"], f["bom"], f["newline"]) for f in files] ==
                  [("ascii", None, "lf"), ("bom", "efbbbf", "crlf"), ("empty", None, "none")],
                  "CSV 的 BOM、换行和判定依据必须分开")
            for bad in (None, "certain"):
                broken = deepcopy(read)
                broken["result"]["files"][0]["encoding_basis"] = bad
                reject(broken)
            files[0].pop("encoding_basis")
            reject(read)
            missing = run("--json", "missing.csv", code=4)
            check(missing["result"]["files"][0]["encoding_basis"] is None, "读取失败无判定依据")
            # 分两步处理新副本。每次预览都须保留原文、修改时间与文件清单。
            current = exported
            for action, filename, options, expected in [
                ("newline", "lines.csv", ("--to", "lf"), b"\xef\xbb\xbf" + plain),
                ("convert", "clean.csv", ("--from", "utf-8-bom", "--to", "utf-8"), plain),
            ]:
                copy = cwd / filename
                copy.write_bytes(current)
                args = (action, "--json", filename, *options, "--backup")
                before = {p.name: p.stat().st_mtime_ns for p in cwd.iterdir()}
                plan = run(*args, "--dry-run")
                check(plan["result"]["dry_run"] and plan["result"]["files"][0]["changed"]
                      and copy.read_bytes() == current and before == {p.name: p.stat().st_mtime_ns for p in cwd.iterdir()},
                      "预览不应写入任何文件")
                run(*args)
                check(copy.read_bytes() == expected and (cwd / (filename + ".bak")).read_bytes() == current,
                      "改写结果与原始备份应逐字节匹配")
                current = copy.read_bytes()
            check((cwd / "a.csv").read_bytes() == plain and (cwd / "b.csv").read_bytes() == exported,
                  "原始 CSV 必须保持不变")
            run("find", "--json", "--not", "utf-8", "data")
            run("convert", "--json", "--from", "utf-8", "--to", "utf-8-bom", "--dry-run", "data")
            run("newline", "--json", "--to", "crlf", "--dry-run", "data")
            (cwd / "data.bak").write_bytes(b"old\n")
            for cmd in [("convert", "--from", "utf-8", "--to", "utf-8-bom"), ("newline", "--to", "crlf")]:
                for mode in [("--dry-run",), ()]:
                    existing = run(*cmd, "--backup", "--json", *mode, "data", code=3)
                    check(existing["result"] is None and existing["error"]["code"] == "backup_conflict"
                          and "data.bak" in existing["error"]["message"], "已有备份不必同时是输入文件")
                    rejected = run(*cmd, "--backup", "--json", *mode, "data", "data.bak", code=3)
                    check(rejected["result"] is None and rejected["error"]["code"] == "backup_conflict",
                          "写入与预演均应识别同批备份冲突")
                    check((cwd / "data").read_bytes() == "中文\n".encode()
                          and (cwd / "data.bak").read_bytes() == b"old\n"
                          and not (cwd / "data.bak.bak").exists(), "冲突不能改动原件或已有备份")
        if tool in ("linex", "headx", "encx"):
            run("--json", "--files0-from", "-", text="data\0")
            run("--json", "--files0-from", "-", text="data", code=3)
        if tool in ("headx", "encx"):
            # 首项真实存在。末项超长时不能泄漏已处理文件的结果。
            (cwd / "too-long").write_bytes(b"data\0" + b"x" * (96 * 1024 + 1) + b"\0")
            error = run("--json", "--files0-from", "too-long", code=3)
            check(error["error"]["code"] == "invalid_path" and error["result"] is None, "清单超限必须整单失败")
        run("--json", "missing", code=4)
    elif tool == "newerx":
        for name, timestamp in (("older", 1600000000), ("newer", 1600000100)):
            (cwd / name).touch()
            os.utime(cwd / name, (timestamp, timestamp))
        if os.name == "posix":
            real = linked_parent(cwd)
            (real / "older").touch()
            os.utime(real / "older", (1600000200, 1600000200))
            linked = run("--json", "jump/../older", "newer")
            check(linked["result"]["newer"] == "first", "应按原始路径比较实际节点")
        plain = run("--json", "newer", "older")
        malformed(plain, "newer", False)
        run("--json", "older", "newer", code=1)
        run("--json", "older", "older", code=1)
        left, right = cwd / "左侧", cwd / "右侧"
        left.mkdir()
        right.mkdir()
        leaf = left / "较新 文件"
        leaf.touch()
        for path, timestamp in ((leaf, 1600000100), (left, 1600000000), (right, 1600000000)):
            os.utime(path, (timestamp, timestamp))
        tree = run("--json", "--recursive", left.name, right.name)
        for key, path in (("first_evidence_path", leaf), ("second_evidence_path", right)):
            check(key not in plain["result"] and Path(tree["result"][key]) == path, key)
            malformed(tree, key, "")
            missing = deepcopy(tree)
            del missing["result"][key]
            reject(missing)
    elif tool == "timex":
        row = run("--json", "--", sys.executable, "-I", "-c", "pass")
        malformed(row, "runs", 0)
        malformed(row, "child_output", "inherit")
        noisy = run("--json", "--", sys.executable, "-I", "-c",
                    "import sys;sys.stdout.buffer.write(b'x');sys.exit(7)", expected_stderr=b"x")
        check(noisy["ok"] and noisy["result"]["child_output"] == "stderr"
              and noisy["result"]["timings"][0]["exit_code"] == 7, "子进程输出不能混入计时报告")
        excluded = run("--json", "--exclude-failures", "--", sys.executable, "-I", "-c", "raise SystemExit(7)")
        stats = excluded["result"]["statistics"]
        check(stats["count"] == 0 and stats["avg_ms"] is None, "无有效样本不能报告平均耗时为零")
        broken = deepcopy(excluded)
        broken["result"]["statistics"]["avg_ms"] = 0
        reject(broken)
        implicit = run("--json", sys.executable, "-I", "-c",
                       "from pathlib import Path; Path('started').touch()", code=2)
        check(implicit["error"]["code"] == "usage_error" and not (cwd / "started").exists(),
              "缺少 -- 不得启动被测程序")
        invalid = run("--json", "--timeout", "0.00001ms", "--", sys.executable, "-I", "-c",
                      "from pathlib import Path; Path('started').touch()", code=3)
        check(invalid["error"]["code"] == "invalid_duration" and not (cwd / "started").exists(),
              "不可表示的时长不能启动被测程序")
        cmd = (sys.executable, "-I", "-c", "import sys;sys.stdout.buffer.write(b'x');sys.stderr.buffer.write(b'y')")
        discard = run("--json", "--discard-child-output", "--", *cmd)
        files = run("--json", "--child-output-dir", ".", "--", *cmd)
        check(discard["result"]["child_output"] == "discard" and files["result"]["child_output"] == "files",
              "计时报告应标明输出去向")
        run("--json", "--child-output-dir", ".", "--", *cmd, code=1)
        check((cwd / "stdout.bin").read_bytes() == b"x" and (cwd / "stderr.bin").read_bytes() == b"y",
              "子进程分流和已有文件保护")
    elif tool == "retryx":
        row = run("--json", "--", sys.executable, "-I", "-c", "pass")
        malformed(row, "attempts_used", -1)
        for rule, program, status, child_code, reason, count, err in (
                (("--fail-on-exit", "0"), "pass", 1, 0, "fail_on_triggered", 1, b""),
                (("--retry-on-stderr", "TEMP"), "import sys;sys.stderr.write('TEMP')",
                 1, 0, "retries_exhausted", 2, b"TEMPTEMP"),
                (("--retry-on-exit", "7"), "raise SystemExit(9)", 9, 9, "not_retryable", 1, b"")):
            failed = run("--json", "--max-attempts", "2", "--delay", "0", *rule, "--",
                         sys.executable, "-I", "-c", program, code=status, expected_stderr=err)
            check(not failed["ok"] and failed["error"]["code"] == reason
                  and failed["result"]["attempts_used"] == count
                  and failed["result"]["final_exit_code"] == child_code, "策略结论与末次子码须独立报告")
            reject({**failed, "error": None})
        child = ("--", sys.executable, "-I", "-c", "from pathlib import Path; Path('started').touch()")
        for option in ("--delay", "--max-delay", "--timeout", "--timeout-total"):
            invalid = run("--json", option + "=", *child, code=3)
            check(invalid["error"]["code"] == "invalid_input" and invalid["result"] is None
                  and not (cwd / "started").exists(), f"{option} 空值必须在启动前失败")
        for code in (2, 130, 143):
            failed = run("--json", "--max-attempts", "1", "--", sys.executable, "-I", "-c",
                         f"raise SystemExit({code})", code=code)
            check(failed["result"]["final_exit_code"] == code and failed["error"]["code"] == "retries_exhausted",
                  "子进程自行退出须透传退出码，不能仅凭数字判作取消")
            reject({**failed, "error": None})
    elif tool == "exitx":
        lookup = run("--json", "127")
        malformed(lookup, "matches", {})
        reject({**lookup, "command": "run"})
        unknown = run("--json", "42")["result"]
        check(unknown["matches"] == [] and unknown["value"]["hex"] == "0x2A", "未知码仍保留位模式")
        windows_status = run("--json", "-1073741819")["result"]
        check(windows_status["value"] == {"signed": -1073741819, "unsigned": 3221225477, "hex": "0xC0000005"}
              and "signal" not in windows_status, "高位 Windows 状态应保留两种数值")
        env = {**os.environ, "LASTEXITCODE": "127"}
        last = run("--json", "last")
        check(last["command"] == "last" and last["result"] == lookup["result"], "按环境值解释相同退出码")
        env["LASTEXITCODE"] = "invalid"
        run("--json", "last", code=3)
        child = (sys.executable, "-I", "-c", "raise SystemExit(143)")
        normal = run("--json", "run", "--", *child)
        check(normal["command"] == "run" and normal["result"]["code"] == 143
              and normal["result"]["argv"] == list(child) and "signal" not in normal["result"],
              "主动退出 143 应保留原码")
        matches = normal["result"]["matches"]
        check(any(m["name"] == "SIGTERM" and "约定" in m["meaning"] for m in matches),
              "数字匹配应说明按约定解释，避免与实际终止信号混淆")
        malformed(normal, "code", "143")
        if sys.platform.startswith("linux"):
            killed = run("--json", "run", "--", sys.executable, "-I", "-c",
                         "import os, signal; os.kill(os.getpid(), signal.SIGTERM)")
            detail = killed["result"]
            check(killed["ok"] and detail["signal"] == {"number": 15, "name": "SIGTERM"}
                  and detail["matches"] == [] and not ({"code", "value", "input"} & detail.keys()),
                  "信号终止不能伪装成普通退出码")
            malformed(killed, "signal", {"number": 0, "name": ""})
            reject({**killed, "result": {**detail, "code": -1}})
    elif tool == "waitx":
        active = run("--once", "--json", "pid", str(os.getpid()), code=1)
        check(not active["result"]["satisfied"] and active["result"]["last_message"] == "alive",
              "当前测试进程尚未结束")
        run("--once", "--json", "--invert", "pid", str(os.getpid()))
        over = "4294967296" if os.name == "nt" else "2147483648"
        for options in ([], ["--invert"]):
            invalid = run("--once", "--json", *options, "pid", over, code=3)
            check(invalid["result"] is None and invalid["error"]["code"] == "invalid_input",
                  "越界 PID 不得生成探测报告")
        if sys.platform == "linux":
            with process_name() as name:
                run("--once", "--json", "name", name)
                run("--once", "--json", "name", name.rstrip(), code=1)
                mark = cwd / "unexpected"
                row = run("--once", "--json", "--invert", "name", name, "--", sys.executable,
                          "-I", "-c", "import pathlib,sys; pathlib.Path(sys.argv[1]).touch()", str(mark), code=1)
                check(not mark.exists() and row["result"]["satisfied"] is False, "不应执行反向等待的子命令")
        (cwd / "data").touch()
        run("--json", "--once", "file", "data")
        empty = run("--json", "--once", "--invert", "file", "data", "--", sys.executable, "-I", "-c",
                    "from pathlib import Path; Path('started').touch()", code=1)
        check(not empty["result"]["satisfied"] and not (cwd / "started").exists(), "空文件仍然存在")
        size = run("--json", "--once", "--non-empty", "file", "data", code=1)
        check(size["result"]["non_empty"] is True, "启用非空判断应记录条件")
        malformed(size, "non_empty", False)
        run("--json", "--once", "--non-empty", "--invert", "file", "data")
        run("--json", "--once", "--non-empty", "--invert", "file", "absent")
        (cwd / "data").write_bytes(b"x")
        run("--json", "--once", "--non-empty", "file", "data")
        run("--json", "--once", "--non-empty", "--invert", "file", "data", code=1)
        row = run("--json", "file", "data", "--interval", "20ms", "--stable-for", "50ms", "--timeout", "3s")
        malformed(row, "stable_for_ms", 0)
        run("--json", "--once", "file", "absent", code=1)
    elif tool == "dnsx":
        single = run("--json", "127.0.0.1")
        check({"requested", "completed", "with_records", "attempts"}.isdisjoint(single["result"]), "单次查询不应伪造轮次")
        reject({**single, "result": {**single["result"], "with_records": 0}})
        malformed(single, "records", False)

        def check_attempts(row, completed, total):
            result = row["result"]
            expected = ["completed"] * completed
            if completed < total:
                expected += ["timeout"] + ["not_started"] * (total - completed - 1)
            check(result["requested"] == total and result["completed"] == completed
                  and [a["status"] for a in result["attempts"]] == expected, "逐轮状态与实际应答不符")
            check(result["with_records"] == sum(a["status"] == "completed" and bool(a["records"])
                                                for a in result["attempts"]), "只统计完成且非空的轮次")
            malformed(row, "with_records", -1)
            bad = deepcopy(row)
            del bad["result"]["with_records"]
            reject(bad)
            malformed(row, "completed", -1)
            malformed(row, "requested", "1")
            for value in ("unknown", None):
                bad = deepcopy(row)
                bad["result"]["attempts"][-1]["status"] = value
                reject(bad)
            bad = deepcopy(row)
            del bad["result"]["attempts"][0]["status"]
            reject(bad)

        def empty_query(rcode, repeat=False):
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as server, ThreadPoolExecutor(max_workers=1) as pool:
                server.bind(("127.0.0.1", 0))
                server.settimeout(5)
                reply = pool.submit(answer_dns, server, rcode, 2 if repeat else 1)
                address = f"127.0.0.1:{server.getsockname()[1]}"
                flags = ("--repeat", "2") if repeat else ()
                row = run("--server", address, "--type", "A", "--json", "--timeout", "2s", *flags, "none.test",
                          code=0 if repeat else 1)
                reply.result()
                return row

        row = empty_query(0)
        check(row["ok"] is False and row["error"]["code"] == "no_records" and row["result"]["records"] == [],
              "完整空应答应为 no_records，记录必须是空数组")
        malformed(row, "records", None)
        for rcode in (0, 3):  # NODATA、NXDOMAIN 在重复查询中都按空集合比较。
            row = empty_query(rcode, repeat=True)
            check_attempts(row, 2, 2)
            result = row["result"]
            check(row["ok"] is True and result["match"] is True and result["records"] == []
                  and [attempt["records"] for attempt in result["attempts"]] == [[], []],
                  "两次空集合应匹配，首轮和每轮记录均应是空数组")
            malformed(row, "records", None)
            row["result"]["attempts"][1]["records"] = None
            reject(row)
        # 首次超时与首次成功后超时。后者还会经过未执行尾段的压缩和展开。
        for count, answered in ((3, 0), (20, 1)):
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as server, ThreadPoolExecutor(max_workers=1) as pool:
                server.bind(("127.0.0.1", 0))
                server.settimeout(5)
                reply = pool.submit(answer_dns, server, 0, answered, with_address=True)
                address = f"127.0.0.1:{server.getsockname()[1]}"
                row = run("--server", address, "--type", "A", "--repeat", str(count),
                          "--json", "--timeout", "500ms", "none.test", code=124)
                reply.result()
            check_attempts(row, answered, count)
            bad = deepcopy(row)
            bad["result"]["attempts"][-1]["records"] = [{"type": "A", "value": "192.0.2.1"}]
            reject(bad)
            first = [{"type": "A", "value": "192.0.2.1"}] if answered else []
            result = row["result"]
            check(row["ok"] is False and row["error"]["code"] == "timeout" and result["match"] is False
                  and result["records"] == first
                  and [a["records"] for a in result["attempts"]] == [first] + [[]] * (count - 1),
                  "超时必须保留首轮记录，将超时和剩余轮次表示为空数组")
            malformed(row, "records", None)
            result["attempts"][-1]["records"] = None
            reject(row)
    elif tool == "urlx":
        secret = "D02Password"
        hidden = run("--json", f"https://user:{secret}@example.org/a?x=1&x=2#f")
        check(hidden["result"]["password"] == "***" and secret not in json.dumps(hidden),
              "分解报告的原始输入和规范化地址也要遮蔽密码")
        hidden["result"]["password"] = secret
        reject(hidden)
        row = run("--json", "https://user@example.com:8443/a?a=1&a=2#result")
        check(len(row["result"]["query"]) == 2, "重复参数")
        malformed(row, "query", "a")
        raw = run("--json", "decode", "%E6")
        valid = run("--json", "decode", "%EF%BF%BD")
        check(raw["result"]["output_utf8"] is False and raw["result"]["output_hex"] == "e6"
              and valid["result"]["output_utf8"] is True and "output_hex" not in valid["result"],
              "区分非 UTF-8 字节和合法的替换字符")
        malformed(raw, "output_hex", "zz")
        malformed(raw, "output_utf8", True)
        malformed(valid, "output_utf8", False)
        del raw["result"]["output_hex"]
        reject(raw)
        encoded = run("--json", "encode", "中文")
        check(encoded["result"]["output"] == "%E4%B8%AD%E6%96%87", "中文编码")
        encoded["result"]["output_utf8"] = True
        reject(encoded)
        run("--json", "decode", "%00", code=3)
    elif tool == "portcheck":
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen()
            address = "127.0.0.1:" + str(listener.getsockname()[1])
            malformed(run("--json", address), "port", 65536)
            batch = run("--json", "-", text=f"{address}\r\n{address}\n", lines=2)
            check(batch["result"]["target"] == address and batch["result"]["reachable"], "同一目标保留重复记录")
            check(batch["result"]["status"] == "open", "TCP 连通应为 open")
            malformed(batch, "status", "timeout")
            missing = deepcopy(batch)
            del missing["result"]["status"]
            reject(missing)
            malformed(batch, "reachable", 1)
            for args, data in [(("bad host:80",), ""), (("bad host", "80"), ""),
                               (("-",), f"{address}\nbad host:80\n")]:
                invalid = run("--json", *args, text=data, code=3)
                check(invalid["error"]["code"] == "invalid_input" and invalid["result"] is None,
                      "坏行只能给出预检失败，不能包含已探测结果")
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as silent:
            silent.bind(("127.0.0.1", 0))
            address = "127.0.0.1:" + str(silent.getsockname()[1])
            failure = run("--json", "--udp", "--timeout", "250ms", address, code=1)
            check(failure["result"]["status"] == "no_reply" and not failure["result"]["reachable"],
                  "空报文发送后未收到应答")
            malformed(failure, "status", "reply")
            malformed(failure, "status", "closed")
    elif tool == "proctree":
        args = ("--pid", str(os.getpid()), "--json")
        lean = run(*args)
        check(lean["result"]["query"]["minimal"] and "dot" not in lean["result"]
              and not lean["result"]["target_truncated"], "默认树省略 DOT，所选根可见")
        malformed(lean, "process_count", -1)
        reject({**lean, "result": {**lean["result"], "dot": "digraph x {}"}})
        full = run(*args, "--full")
        check("dot" in full["result"], "显式完整模式保留 DOT")
        malformed(full, "target_truncated", "yes")
        row = run(*args, "--minimal", "--diagnostics")
        check(row["result"]["query"]["minimal"], "精简视图")
    elif tool == "watchfile":
        row = run()
        check(row["result"]["overflowed"] is False, "正常保存未收到溢出通知")
        malformed(row, "overflowed", "false")
        missing = deepcopy(row)
        del missing["result"]["overflowed"]
        reject(missing)
        malformed(row, "count", -1)
        for patch in ({"diff_cache_limited": False}, {"diff_cache_limited": True, "diff": ""},
                      {"diff_cache_limited": True, "truncated": False}):
            broken = deepcopy(row)
            broken["result"].update(patch)
            reject(broken)
        # 子命令的普通输出不能在本次 JSON 事件前后插入文本。
        row = run("--then", "--", sys.executable, "-I", "-c", "print('child-output')")
        check(row["result"]["then_exit_code"] == 0, "事件应保留真实子命令退出码")
        malformed(row, "then_exit_code", "0")
    else:
        raise AssertionError(f"{tool} 尚无机器输出用例")
    check(positive > 0 and negative > 0, tool)
    print(f"{version} 通过 {positive} 份实际输出，拒绝 {negative} 份损坏或错用的输出")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--schemas", type=Path, default=Path(__file__).resolve().parents[2] / "docs/schemas")
    p.add_argument("--bin", type=Path, required=True)
    tools = ["logx", "runx", "diffline", "jsoncheck", "envx", "kvx", "driftx",
             "recentx", "emptyx", "sizex", "pidofx", "ownx", "whichx",
             "dnsx", "encx", "exitx", "gitrecent", "gitwhy", "hashx", "headx", "linex",
             "newerx", "pathx", "portcheck", "proctree", "retryx", "timex", "urlx", "waitx", "watchfile"]
    p.add_argument("--tool", choices=tools, action="append")
    args = p.parse_args()
    for tool in args.tool or tools:
        exe = (args.bin / (tool + (".exe" if os.name == "nt" else ""))).resolve(strict=True)
        with tempfile.TemporaryDirectory(prefix="xutils-contract-") as tmp:
            contract(tool, exe, args.schemas, Path(tmp))


if __name__ == "__main__":
    main()
