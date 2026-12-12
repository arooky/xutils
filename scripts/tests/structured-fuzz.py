#!/usr/bin/env python3
"""固定种子的 CLI 输入变异。只在临时目录建无远端仓库，失败只报告复现参数和断言名。"""

import argparse
import json
import os
import random
import subprocess
import tempfile
import time
from collections import Counter
from pathlib import Path


def require(condition, field):
    if not condition:
        raise ValueError(field)


def pointer(name):
    return "/" + name.replace("~", "~0").replace("/", "~1")


class Cases:
    def __init__(self, binaries, root, seed):
        self.deadline = time.monotonic() + 85
        self.binaries = binaries.resolve()
        self.root = root
        self.repo = root / "repo"
        self.repo.mkdir()
        home = root / "home"
        home.mkdir()
        self.env = {key: value for key, value in os.environ.items()
                    if not key.upper().startswith(("GIT_", "XUTILS_FUZZ_"))}
        self.env.update(HOME=str(home), USERPROFILE=str(home), XDG_CONFIG_HOME=str(home),
                        GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull,
                        GIT_TERMINAL_PROMPT="0", GIT_AUTHOR_NAME="fuzz", GIT_COMMITTER_NAME="fuzz",
                        GIT_AUTHOR_EMAIL="fuzz@example.invalid", GIT_COMMITTER_EMAIL="fuzz@example.invalid",
                        GIT_AUTHOR_DATE="2024-01-01T00:00:00Z", GIT_COMMITTER_DATE="2024-01-01T00:00:00Z")
        self.rng = random.Random(seed)
        self.marker = "SENSITIVE_%016x" % self.rng.getrandbits(64)
        self.calls = 0
        self.phase = "初始化"

    def run(self, tool, args, code=0, data="", env=None):
        self.phase = tool + " " + args[0]
        executable = "git"
        if tool != "git":
            name = tool + (".exe" if os.name == "nt" else "")
            executable = self.binaries / name
            if not executable.is_file():
                executable = self.binaries / tool / name
            require(executable.is_file(), "未找到本平台程序")
            self.calls += 1
        left = self.deadline - time.monotonic()
        require(left > 0, "超过 85 秒总预算")
        p = subprocess.run([executable, *args], cwd=self.repo if tool.startswith("git") else self.root,
                           env=env or self.env, input=data.encode(), capture_output=True, timeout=min(10, left))
        require(self.marker.encode() not in p.stdout + p.stderr, "输出泄漏合成值")
        require(p.returncode == code, f"退出码 {p.returncode}，预期 {code}")
        return p.stdout.decode("utf-8")

    def check(self, tool, args, code=0, error=None, **kwargs):
        doc = json.loads(self.run(tool, args, code, **kwargs))
        require(doc["tool"] == tool and doc["ok"] is (code == 0), "工具名或成功状态")
        require(doc["error"] is None if code == 0 else doc["error"]["code"] == error, "错误类别")
        if code >= 3:
            require(doc["result"] is None, "错误时不应保留部分结果")
        return doc["result"]

    def git_paths(self, i):
        if i == 0:
            self.run("git", ["init", "--quiet", "--template="])
        chars = ["甲", "😀", " é", ".x", "-n", "#", "%", " + "]
        if os.name != "nt":
            chars.extend(["\n", "\t", '"'])
        name = f"-目录 {i}/" + "".join(self.rng.sample(chars, 4)) + ".txt"
        file = self.repo / name
        file.parent.mkdir()
        file.write_bytes((self.marker + "\n").encode())
        # 同一提交里放一个同名前缀的干扰文件，检测过滤是否真正生效。
        file.with_suffix(".log").write_bytes(b"other\n")
        self.run("git", ["add", "--all"])
        self.run("git", ["commit", "-qm", f"path {i}"])
        oid = self.run("git", ["rev-parse", "HEAD"]).strip()
        recent = self.check("gitrecent", ["--json", "--", name])
        require(recent["paths"] == [name] and recent["files"] == [{"path": name, "commits": 1}],
                "路径过滤及聚合")
        require(len(recent["commits"]) == 1 and recent["commits"][0]["sha"] == oid
                and recent["commits"][0]["files"] == [name], "提交归属")
        listing = self.run("gitrecent", ["--files-only", "-0", "--", name])
        require(listing == name + "\0", "NUL 分隔清单的路径字节")
        if "\n" in name:
            require(not self.run("gitrecent", ["--files-only", "--", name], 3), "换行路径不得部分写出")
        why = self.check("gitwhy", ["--line", "1", "--show-files", "--json", "--", name])
        require(why["files"] == [name[:-4] + ".log", name], "关联提交的完整路径列表")
        require(why["path"] == name and why["sha"] == oid and why["line"] == 1, "按行归属")
        self.check("gitwhy", ["--json", "--", name + ".absent"], 4, "no_history")

    def pointers(self, i):
        # 从原始键直接编码 Pointer，预期来自构造时的节点位置，不依赖工具的求值。
        name = "".join(self.rng.sample(["/", "~", "名", "😀", " ", "0", "~1", ":", "~0"], 6))
        base = pointer(name)
        index = self.rng.randrange(1, 6)
        items = [None] * index + [self.marker]
        document = json.dumps({name: items}, ensure_ascii=False)
        rows = [(base, "array", "array", None), (base + "/0", None, "null", None),
                (f"{base}/{index}", "string", "string", None)]
        if i % 3:
            rows.extend([(base + "/00", None, None, "not_found"),
                         (base + "/0", "number", "null", "type_mismatch")])
        self.rng.shuffle(rows)
        rows.append(self.rng.choice(rows))
        args = ["--json"]
        expected = []
        for path, want, actual, error in rows:
            args.extend(["--assert", (want + ":" if want else "") + path])
            expected.append(dict(pointer=path, expected_type=want, actual_type=actual,
                                 passed=error is None, error_code=error))
        result = self.check("jsoncheck", args + ["-"], int(bool(i % 3)), "assertion_failed", data=document)
        require(result["assertions"] == expected, "断言顺序、类型和重复项")
        duplicate = document[:-1] + ", " + json.dumps(name) + ":false}"
        bad = self.check("jsoncheck", ["--json", "--assert", base + "/0", "-"], 1,
                         "assertion_failed", data=duplicate)
        require(bad["assertions"] == [dict(pointer=base + "/0", expected_type=None, actual_type=None,
                                            passed=False, error_code="ambiguous_pointer")], "重复键歧义")
        self.check("jsoncheck", ["--json", "--assert", base + self.rng.choice(["~", "~2", "~A"]), "-"],
                   3, "invalid_pointer", data=document)
        (self.root / "before").write_bytes(document.encode())
        items[index] = index
        items.append(False)
        (self.root / "after").write_bytes(json.dumps({name: items}).encode())
        diff = self.check("jsoncheck", ["diff", "before", "after", "--structure", "--pointer", base, "--json"],
                          1, "structure_mismatch")
        require(diff == dict(pointer=base, equal=False, changes=[
            dict(pointer=f"{base}/{index}", kind="type_changed", before_type="string", after_type="number"),
            dict(pointer=f"{base}/{index+1}", kind="added", before_type=None, after_type="boolean")
        ]), "结构变化位置及类型")

    def config(self, i):
        keys = [f"K{x}_{i}" for x in self.rng.sample(range(100), 7)]
        template = keys[:5]
        entries = [(key, self.marker) for key in template]
        entries[0] = keys[0], str(self.rng.randint(10, 9999))
        if i % 3:
            template.append(self.rng.choice(template))
            entries.pop(self.rng.randrange(2, 5))
            entries[0] = keys[0], self.marker
            entries[1] = keys[1], ""
            entries.extend([(keys[5], self.marker), (keys[6], self.marker), self.rng.choice(entries)])
        self.rng.shuffle(template)
        self.rng.shuffle(entries)
        separator = self.rng.choice(["\r\n", "\n"])
        target = self.root / "actual.env"
        (self.root / "example.env").write_bytes(separator.join(k + "=" + self.marker for k in template).encode())
        contents = separator.join(f'export {key}="{value}"' for key, value in entries)
        target.write_bytes(contents.encode())
        left = Counter(template)
        right = Counter(k for k, _ in entries)
        values = dict(entries)
        expected = dict(missing=[k for k in left if k not in right],
                        duplicates=[dict(key=k, template_count=left[k], actual_count=right[k])
                                    for k in dict.fromkeys([*left, *right]) if max(left[k], right[k]) > 1],
                        empty=[k for k in left if values.get(k) == ""], extra=[k for k in right if k not in left],
                        type_mismatches=[] if values[keys[0]].isdigit() else [dict(key=keys[0], expected_type="integer")])
        expected["valid"] = not any(expected.values())
        args = ["check", "--template", "example.env", "actual.env", "--type", keys[0] + ":integer",
                "--non-empty", "--reject-extra", "--json"]
        result = self.check("kvx", args, int(not expected["valid"]), "check_failed")
        require(result == expected, "模板缺失、重复、空值、额外键、类型及顺序")
        target.write_bytes((contents + separator + self.marker + " broken").encode())
        self.check("kvx", args, 3, "invalid_line")

    def snapshots(self, i):
        if i == 0:
            initial = self.check("driftx", ["snapshot", "--scope", "env", "--env-state-only", "--dry-run",
                                             "--json", "unused.json"])["snapshot"]
            self.host = {k: initial[k] for k in ("os", "arch")}
        key = f"XUTILS_FUZZ_{self.rng.getrandbits(32):08X}"
        states = ["nonempty", "unset", "empty"]
        old = states[i % 3]
        new = old if i % 4 == 0 else self.rng.choice([s for s in states if s != old])
        env = self.env.copy()
        if new != "unset":
            env[key] = self.marker if new == "nonempty" else ""
        env[key + "_EXTRA"] = self.marker
        record = dict(name=key, state=old)
        baseline = dict(schema="driftx.snapshot.v2", path=[], tools=[], env=[], capture_scope=["env"],
                        env_states=[record], **self.host)
        path = self.root / "states.json"
        path.write_bytes(json.dumps(baseline).encode())
        args = ["check", "--use-snapshot-scope", "--json", path.name]
        result = self.check("driftx", args, int(old != new), "not_identical", env=env)
        diff = result["diff"]
        changes = [] if old == new else [dict(name=key, change="changed", left=old, right=new)]
        require(result["use_snapshot_scope"] is True and result["probe_version"] is False
                and result["scope"] == diff["scope"] == ["env"] and diff["tools"] == [], "快照范围与工具隔离")
        require(diff["identical"] is (old == new) and diff["env"] == changes
                and diff["env_comparison"] == "state_only", "环境状态比较与名单隔离")
        # 直接修改 JSON 文本，保留正常字典无法表达的重复成员和转义别名。
        field = self.rng.choice(["name", "state"])
        alias = "\\u%04x" % ord(field[0]) + field[1:]
        bad = [f'"{alias}": "{record[field]}"', f'"{field.upper()}": "{record[field]}"',
               f'"value": "{self.marker}"'][i % 3]
        text = json.dumps(baseline).replace('{"name":', "{" + bad + ', "name":', 1)
        path.write_bytes(text.encode())
        self.check("driftx", args, 3, "invalid_snapshot", env=env)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, required=True, help="本平台优化程序目录")
    parser.add_argument("--seed", type=int, default=20261213, help="随机种子")
    parser.add_argument("--iterations", type=int, default=8, help="每类变异轮数")
    args = parser.parse_args()
    if args.iterations < 1:
        parser.error("轮数须为正整数")
    start = time.monotonic()
    with tempfile.TemporaryDirectory(prefix="xutils-fuzz-") as td:
        cases = Cases(args.bin, Path(td), args.seed)
        for i in range(args.iterations):
            try:
                cases.git_paths(i)
                cases.pointers(i)
                cases.config(i)
                cases.snapshots(i)
            except (OSError, subprocess.TimeoutExpired, ValueError, KeyError, TypeError, IndexError) as exc:
                detail = str(exc) if type(exc) is ValueError else type(exc).__name__
                raise SystemExit(f"失败 --seed {args.seed} --iterations {i+1}，{cases.phase}，{detail}") from None
    print(f"结构变异通过，种子 {args.seed}，{args.iterations} 轮，{cases.calls} 次程序调用，"
          f"耗时 {time.monotonic()-start:.2f} 秒")


if __name__ == "__main__":
    main()
