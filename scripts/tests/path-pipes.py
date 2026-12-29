"""在临时目录验证内核管道与 Bash、PowerShell 原生字节管道，检查内容与失败传播。"""

import argparse
from contextlib import ExitStack, chdir
from functools import partial
import hashlib
import json
import os
from pathlib import Path
import runpy
import shlex
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


EXAMPLE = Path(__file__).resolve().parents[1] / "examples/path_list.py"
consume_paths = runpy.run_path(str(EXAMPLE))["consume_paths"]


def program(name):
    path = BIN / (name + (".exe" if os.name == "nt" else ""))
    if not path.is_file():
        raise FileNotFoundError(path)
    return path


class PathPipes(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="xutils-pipes-")
        self.addCleanup(temp.cleanup)
        self.cwd = Path(temp.name)

        self.env = {k: v for k, v in os.environ.items() if not k.upper().startswith("GIT_")}
        self.env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT="0")

    def pipeline(self, source, sink, codes=(0, 0)):
        return self.chain([source, sink], codes)[0]

    def chain(self, commands, codes, *, payload=None):
        """用内核管道逐段连接，诊断独立落盘，分别检查每一段退出状态。"""
        self.assertEqual(len(commands), len(codes))
        with ExitStack() as stack:
            stream = subprocess.DEVNULL
            if payload is not None:
                stream = stack.enter_context(tempfile.TemporaryFile())
                stream.write(payload)
                stream.seek(0)
            processes, errors = [], []
            try:
                for command in commands:
                    error = stack.enter_context(tempfile.TemporaryFile())
                    child = stack.enter_context(subprocess.Popen(
                        [program(command[0]), *command[1:]], cwd=self.cwd, env=self.env,
                        stdin=stream, stdout=subprocess.PIPE, stderr=error,
                    ))
                    processes.append(child)
                    errors.append(error)
                    if len(processes) > 1:
                        stream.close()
                    stream = child.stdout
                data, _ = processes[-1].communicate(timeout=40)
                for child in processes[:-1]:
                    child.wait(timeout=5)
            finally:
                for child in reversed(processes):
                    if child.poll() is None:
                        child.kill()
            for error in errors:
                error.seek(0)
            diagnostics = [error.read() for error in errors]
        self.assertEqual(tuple(p.returncode for p in processes), codes, (commands, diagnostics, data[:500]))
        for code, diagnostic in zip(codes, diagnostics):
            if not code:
                self.assertEqual(diagnostic, b"")
        return data, diagnostics

    @staticmethod
    def normalize():
        # POSIX 反斜杠是文件名的一部分，不能让自动路径风格改为 Windows 目录。
        return ["pathx", "normalize", "--read0", "-0", *(["--as", "unix"] if os.name != "nt" else []), "-"]

    hash_files = ["hashx", "hash", "--files0-from", "-", "--json"]
    size_files = ["sizex", "--read0", "--json", "-"]
    sources = (["recentx", "-0", "."], ["emptyx", "--kind", "file", "-0", "."])

    def check_hashes(self, data, expected):
        envelope = json.loads(data)
        self.assertTrue(envelope["ok"])
        rows = envelope["result"]["files"]
        self.assertEqual(len(rows), len(expected))
        self.assertEqual({item["path"]: item["hash"] for item in rows},
                         {path: hashlib.sha256(body).hexdigest() for path, body in expected.items()})
        self.assertTrue(all(item["ok"] for item in rows))

    def entries(self):
        names = ["中文 目录/零.txt", "a b", "-option", "-"]
        if os.name != "nt":
            names += ["前\n后", "前\t后", "前\\后"]
        files = {}
        for i, name in enumerate(names):
            path = self.cwd / name
            path.parent.mkdir(parents=True, exist_ok=True)
            body = bytes([i]) * (i + 1)
            path.write_bytes(body)
            stamp = 1700000000 + i * 4
            os.utime(path, (stamp, stamp))
            files["./-" if name == "-" else str(Path(name))] = body
        return files

    def test_recent_hash(self):
        files = self.entries()
        data = self.pipeline(["recentx", "-0", "."],
                             ["hashx", "hash", "--files0-from", "-", "--json"])
        result = json.loads(data)
        self.assertTrue(result["ok"])
        rows = result["result"]["files"]
        self.assertEqual([r["path"] for r in rows], list(reversed(files)))
        for row in rows:
            self.assertTrue(row["ok"])
            self.assertEqual(row["hash"], hashlib.sha256(files[row["path"]]).hexdigest())

    def test_recent_sizes(self):
        files = self.entries()
        data = self.pipeline(["recentx", "--top", "3", "--zero", "."],
                             ["sizex", "--read0", "--json", "-"])
        result = json.loads(data)
        self.assertTrue(result["ok"])
        rows = result["result"]["paths"]
        self.assertEqual([(r["path"], r["bytes"]) for r in rows],
                         [(p, len(files[p])) for p in list(reversed(files))[:3]])

    def test_empty_normalize(self):
        names = ["中文 目录/零.txt", "带 空格.txt"]
        if os.name != "nt":
            names.append("第一行\n第二行")
        for name in names:
            path = self.cwd / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.touch()
        (self.cwd / "非空").write_bytes(b"abc")
        (self.cwd / "空目录").mkdir()
        data = self.pipeline(["emptyx", "--kind", "file", "-0", "."],
                             ["pathx", "normalize", "--read0", "-0", "-"])
        expected = b"".join(p.encode("utf-8") + b"\0" for p in sorted(map(str, map(Path, names))))
        self.assertEqual(data, expected)

    def test_empty_dash_hash(self):
        (self.cwd / "-").touch()
        data = self.pipeline(["emptyx", "--kind", "file", "--zero", "."],
                             ["hashx", "hash", "--files0-from", "-", "--json"])
        rows = json.loads(data)["result"]["files"]
        self.assertEqual([(r["path"], r["hash"]) for r in rows],
                         [("./-", hashlib.sha256(b"").hexdigest())])

    def test_no_results(self):
        for source in (["recentx", "-0", "."], ["emptyx", "--kind", "file", "-0", "."]):
            with self.subTest(source=source):
                data = self.pipeline(source, ["sizex", "--read0", "--json", "-"])
                self.assertEqual(json.loads(data)["result"]["paths"], [])
                rejected = self.pipeline(source, ["hashx", "hash", "--files0-from", "-", "--json"], (0, 3))
                error = json.loads(rejected)
                self.assertEqual(error["error"]["code"], "invalid_input")
                self.assertIsNone(error["result"])

    def test_source_failure_not_hidden(self):
        for tool in ("recentx", "emptyx"):
            with self.subTest(tool=tool):
                data = self.pipeline([tool, "-0", "不存在"], ["sizex", "--read0", "--json", "-"], (4, 0))
                self.assertEqual(json.loads(data)["result"]["paths"], [])

    def test_path_record_boundaries(self):
        # 同一批原始字节分别直送六端。截断后的前缀恰好是另一份真实文件的名字。
        special = "中文 空格" if os.name == "nt" else "中文\n空格"
        for name in ("one", "one.bak", "last", special):
            (self.cwd / name).write_text(name, encoding="utf-8")
        readers = [self.normalize(), self.size_files, self.hash_files]
        readers.extend([name, "--files0-from", "-", "--json"] for name in ("linex", "encx", "headx"))
        for reader in readers:
            tool = reader[0]
            for case, raw in (("empty", b""), ("blank", b"\0"), ("middle", b"one\0\0last\0"),
                              ("cut", b"one"), ("valid", special.encode() + b"\0")):
                with self.subTest(tool=tool, case=case):
                    reject = (case in ("blank", "middle")
                              or (case == "empty" and tool == "hashx")
                              or (case == "cut" and tool not in ("pathx", "sizex")))
                    data, errors = self.chain([reader], (3 if reject else 0,), payload=raw)
                    if tool == "pathx":
                        self.assertEqual(bool(errors[0]), reject)
                        expected = {"blank": b"", "middle": b"one\0last\0", "cut": b"one\0"}
                        self.assertEqual(data, expected.get(case, raw))
                        continue
                    doc = json.loads(data)
                    self.assertEqual(doc["ok"], not reject)
                    if reject:
                        self.assertIsNone(doc["result"])
                        code = "invalid_input" if tool in ("sizex", "hashx") else "invalid_path"
                        self.assertEqual(doc["error"]["code"], code)
                        continue
                    field = {"sizex": "paths", "linex": "items"}.get(tool, "files")
                    paths = [item["path"] for item in doc["result"][field]]
                    self.assertEqual(paths, {"empty": [], "cut": ["one"], "valid": [special]}[case])

    def test_three_stage_paths_and_literal_dash(self):
        files = self.entries()
        # 让两个生产者都包含所有路径，另设一个非空文件核对筛选。
        empty = {name: b"" for name in files}
        for name in empty:
            (self.cwd / name).write_bytes(b"")
        (self.cwd / "nonempty").write_bytes("非空".encode())
        for source in self.sources:
            with self.subTest(tool=source[0]):
                data, _ = self.chain([source, self.normalize(), self.hash_files], (0, 0, 0))
                expected = empty if source[0] == "emptyx" else {**empty, "nonempty": "非空".encode()}
                self.check_hashes(data, expected)

    def test_three_stage_empty_list(self):
        for source in self.sources:
            with self.subTest(tool=source[0]):
                data, _ = self.chain([source, self.normalize(), self.hash_files], (0, 0, 3))
                result = json.loads(data)
                self.assertEqual(result["error"]["code"], "invalid_input")
                self.assertIsNone(result["result"])

    @unittest.skipIf(os.name == "nt", "Unix 文件名可含非 UTF-8 字节")
    def test_non_utf8_is_not_a_replacement_character(self):
        name = b"bad-\xff"
        with open(os.path.join(os.fsencode(self.cwd), name), "wb"):
            pass
        (self.cwd / "bad-�").touch()
        (self.cwd / "ok").touch()
        for source in self.sources:
            with self.subTest(tool=source[0]):
                raw, _ = self.chain([source], (0,))
                self.assertCountEqual(raw.split(b"\0"), [name, "bad-�".encode(), b"ok", b""])
                direct = json.loads(self.pipeline(source, self.hash_files, (0, 3)))
                self.assertEqual(direct["error"]["code"], "invalid_input")
                self.assertIsNone(direct["result"])
                data, errors = self.chain([source, self.normalize(), self.hash_files], (0, 3, 0))
                self.assertIn(b"UTF-8", errors[1])
                self.check_hashes(data, {"ok": b"", "bad-�": b""})

    def test_size_manifest_name_identity(self):
        # 不能用 JSON 显示的名字判断实际打开了哪个文件，用不同大小作对照。
        (self.cwd / "x�.txt").write_bytes(b"abc")
        valid = "x�.txt\0".encode()
        raw = b"x\xff.txt\0"
        data, _ = self.chain([self.size_files], (0,), payload=valid)
        self.assertEqual(json.loads(data)["result"]["paths"][0]["bytes"], 3)
        if os.name == "nt":
            data, _ = self.chain([self.size_files], (3,), payload=valid + raw)
            doc = json.loads(data)
            self.assertEqual(doc["error"]["code"], "invalid_input")
            self.assertIsNone(doc["result"])
        else:
            (self.cwd / os.fsdecode(raw[:-1])).write_bytes(b"12345")
            data, _ = self.chain([self.size_files], (0,), payload=valid + raw)
            self.assertEqual([item["bytes"] for item in json.loads(data)["result"]["paths"]], [3, 5])

    def test_byte_order_marks_and_final_record(self):
        # UTF-8 BOM 是路径字符。UTF-16 的两种字节序都应判为非法 UTF-8，不能切换编码。
        (self.cwd / "\ufeffname").write_bytes(b"with-bom")
        (self.cwd / "name").write_bytes(b"plain")
        expected = {"\ufeffname": b"with-bom", "name": b"plain"}
        valid = "\ufeffname\0name".encode()
        for suffix in (b"", b"\0"):
            with self.subTest(terminated=bool(suffix)):
                payload = valid + suffix
                direct, _ = self.chain([self.hash_files], (0 if suffix else 3,), payload=payload)
                if suffix:
                    self.check_hashes(direct, expected)
                    hashed, _ = self.chain([self.normalize(), self.hash_files], (0, 0), payload=payload)
                    self.check_hashes(hashed, expected)
                else:
                    self.assertEqual(json.loads(direct)["error"]["code"], "invalid_input")
                    self.assertIsNone(json.loads(direct)["result"])
                # 反例：原始清单的末尾 NUL 丢失后，规范化的输出与完好清单完全相同。
                data, _ = self.chain([self.normalize()], (0,), payload=payload)
                self.assertEqual(data, valid + b"\0")
        for marker in (b"\xff\xfe", b"\xfe\xff", b"\xff\xfe\0\0", b"\0\0\xfe\xff"):
            with self.subTest(marker=marker):
                raw = marker + b"\0" + valid + b"\0"
                normalized, errors = self.chain([self.normalize()], (3,), payload=raw)
                self.assertEqual(normalized, valid + b"\0")
                self.assertIn(b"UTF-8", errors[0])
                data, _ = self.chain([self.hash_files], (3,), payload=raw)
                self.assertIsNone(json.loads(data)["result"])
        # 连续 NUL 表示空记录。Pathx 跳过失败项后继续，Hashx 和 Sizex 拒绝整份。
        raw = b"name\0\0" + "\ufeffname\0".encode()
        data, errors = self.chain([self.normalize(), self.hash_files], (3, 0), payload=raw)
        self.assertTrue(errors[0])
        self.check_hashes(data, expected)
        for sink in (self.hash_files, self.size_files):
            rejected, _ = self.chain([sink], (3,), payload=raw)
            self.assertIsNone(json.loads(rejected)["result"])

    def test_convert_drive_lists(self):
        # 两个方向都只比较字节，不访问示例盘符或依赖 WSL 挂载。
        windows = "C:\\资料\\样本 abc.txt.bak\0D:\\第二项\0".encode()
        wsl = "/mnt/c/资料/样本 abc.txt.bak\0/mnt/d/第二项\0".encode()
        for target, raw, expected in (("wsl", windows, wsl), ("windows", wsl, windows)):
            with self.subTest(target=target):
                command = ["pathx", "convert", "--to", target, "--read0", "-0", "-"]
                converted, _ = self.chain([command], (0,), payload=raw)
                self.assertEqual(converted, expected)

    def test_convert_truncated_path(self):
        # 用另一端的分隔符表示同一临时目录中的相对路径，两端均实读文件。
        folder = Path("资料")
        (self.cwd / folder).mkdir()
        name = folder / "样本 abc.txt"
        backup = folder / "样本 abc.txt.bak"
        (self.cwd / name).write_bytes(b"ab")
        (self.cwd / backup).write_bytes(b"new file\n")
        target = "windows" if os.name == "nt" else "wsl"
        raw = ("资料/样本 abc.txt.bak\0" if os.name == "nt" else "资料\\样本 abc.txt.bak\0").encode()
        cut = raw[:-len(b".bak\0")]
        rejected, _ = self.chain([self.hash_files], (3,), payload=cut)
        self.assertEqual(json.loads(rejected)["error"]["code"], "invalid_input")
        convert = ["pathx", "convert", "--to", target, "--read0", "-0", "-"]
        for sink in (self.hash_files, self.size_files):
            with self.subTest(sink=sink[0]), chdir(self.cwd):
                # 无保护时转换会给截断的文件名补 NUL，两端均成功读取错误文件。
                wrong, _ = self.chain([convert, sink], (0, 0), payload=cut)
                consumer = [program(sink[0]), *sink[1:]]
                source = subprocess.CompletedProcess(["recentx"], 0, stdout=raw)
                good = consume_paths(source, program("pathx"), target, consumer)
                if sink == self.hash_files:
                    self.check_hashes(wrong, {str(name): b"ab"})
                    self.check_hashes(good, {str(backup): b"new file\n"})
                else:
                    for data, path, size in ((wrong, name, 2), (good, backup, 9)):
                        rows = json.loads(data)["result"]["paths"]
                        self.assertEqual([(r["path"], r["bytes"]) for r in rows], [(str(path), size)])
                with patch("subprocess.run") as run:
                    with self.assertRaises(ValueError):
                        consume_paths(subprocess.CompletedProcess(["recentx"], 0, cut),
                                      program("pathx"), target, consumer)
                    run.assert_not_called()

    def test_check_before_conversion(self):
        consumer = [program("hashx"), *self.hash_files[1:]]
        raw = b"C:\\a\0"
        with patch("subprocess.run") as run:
            for payload in (None, "", b"\0", b"\0" + raw, raw + b"\0" + raw, raw + b"\xff\0", raw[:-1]):
                with self.subTest(payload=payload), self.assertRaises(ValueError):
                    consume_paths(subprocess.CompletedProcess(["recentx"], 0, payload),
                                  program("pathx"), "wsl", consumer)
            empty = subprocess.CompletedProcess(["recentx"], 0, b"")
            self.assertIsNone(consume_paths(empty, program("pathx"), "wsl", consumer))
            # 即使已有完整前缀或没有输出，失败的扫描也不能按成功或零目标处理。
            for payload in (raw, b""):
                with self.subTest(failed=payload):
                    with self.assertRaises(subprocess.CalledProcessError) as caught:
                        consume_paths(subprocess.CompletedProcess(["recentx"], 23, payload),
                                      program("pathx"), "wsl", consumer)
                    self.assertEqual(caught.exception.returncode, 23)
            run.assert_not_called()

    def test_failed_conversion_discards_partial_list(self):
        # 合法 NUL 清单中的第二条无盘符可还原。转换仍输出其余两条，不能交给下游。
        source = subprocess.CompletedProcess(["recentx"], 0, b"dir/a\0/home/b\0dir/c\0")
        consumer = [program("hashx"), *self.hash_files[1:]]
        with chdir(self.cwd), patch("subprocess.run", wraps=partial(subprocess.run, stderr=subprocess.PIPE)) as run:
            with self.assertRaises(subprocess.CalledProcessError) as caught:
                consume_paths(source, program("pathx"), "windows", consumer)
            run.assert_called_once()
        self.assertEqual(caught.exception.returncode, 3)
        self.assertEqual(caught.exception.stdout, b"dir\\a\0dir\\c\0")

        # 模拟转换报告成功却只留下两条完整记录，仍不能启动消费端。
        fewer = subprocess.CompletedProcess(["pathx"], 0, caught.exception.stdout)
        with patch("subprocess.run", return_value=fewer) as run:
            with self.assertRaises(ValueError):
                consume_paths(source, program("pathx"), "windows", consumer)
            run.assert_called_once()

    def test_consumer_failure_is_reported(self):
        source = subprocess.CompletedProcess(["recentx"], 0, b"missing\0")
        consumer = [program("hashx"), *self.hash_files[1:]]
        with chdir(self.cwd), self.assertRaises(subprocess.CalledProcessError) as caught:
            consume_paths(source, program("pathx"), "windows", consumer)
        self.assertEqual(caught.exception.returncode, 4)
        self.assertEqual(caught.exception.cmd, consumer)

    def git_repository(self, net=False):
        outer = self.cwd
        repo = outer / "中文 仓库"
        repo.mkdir()
        for name in ("template", "hooks", "home"):
            (outer / name).mkdir()
        self.env.update(GIT_TEMPLATE_DIR=str(outer / "template"), HOME=str(outer / "home"),
                        XDG_CONFIG_HOME=str(outer / "home"), USERPROFILE=str(outer / "home"))

        def git(*args):
            child = subprocess.run(["git", "-C", str(repo), "-c", f"core.hooksPath={outer / 'hooks'}",
                                    "-c", "user.name=测试", "-c", "user.email=test@example.invalid",
                                    "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", *args],
                                   env=self.env, stdin=subprocess.DEVNULL, capture_output=True, timeout=20)
            self.assertEqual(child.returncode, 0, child.stderr)

        git("init", "-q", "-b", "master")
        files = {"-": b"dash", "src/中文 文件": b"content", "README": b"before"}
        if os.name != "nt":
            files["src/换行\n及\\反斜杠"] = b"special"
        (repo / "src").mkdir()
        for name, body in files.items():
            (repo / name).write_bytes(body)
        (repo / "deleted").write_bytes(b"gone")
        if net:
            (repo / "reverted").write_bytes(b"original")
        git("add", "--", ".")
        git("commit", "-qm", "初始化")
        git("rm", "--", "deleted")
        files["README"] = b"after"
        (repo / "README").write_bytes(files["README"])
        if net:
            (repo / "reverted").write_bytes(b"temporary")
            git("add", "--", "reverted")
        git("add", "--", "README")
        git("commit", "-qm", "修改和删除")
        if net:
            (repo / "reverted").write_bytes(b"original")
            files[" 中文 空白"] = b"leading"
            if os.name != "nt":
                files[" 前\r\n后 "] = b"line breaks"
            for name in list(files):
                if name != "README":
                    files[name] += b" updated"
                    (repo / name).write_bytes(files[name])
            git("add", "--", ".")
            git("commit", "-qm", "还原并修改其它文件")
        (repo / "untracked").write_bytes(b"other")
        return repo, files

    def test_gitrecent_root_outside_and_subdirectory(self):
        repo, files = self.git_repository()
        for cwd, prefix in ((self.cwd, repo.name + "/"), (repo, ""), (repo / "src", "../")):
            with self.subTest(cwd=cwd):
                self.cwd = cwd
                source = ["gitrecent", "--files-only", "--existing", "-0"]
                if cwd == repo.parent:
                    source.append(str(repo / "src"))
                expected = {("./-" if not prefix and p == "-" else prefix + p): b for p, b in files.items()}
                self.check_hashes(self.pipeline(source, self.hash_files), expected)
                result = json.loads(self.pipeline(source, self.size_files))
                self.assertTrue(result["ok"])
                paths = result["result"]["paths"]
                self.assertEqual(len(paths), len(expected))
                self.assertEqual({p["path"]: p["bytes"] for p in paths}, {p: len(b) for p, b in expected.items()})

    def test_gitrecent_deleted_and_empty(self):
        repo, files = self.git_repository()
        self.cwd = repo
        source = ["gitrecent", "--files-only", "--zero"]
        report = json.loads(self.pipeline(source, self.hash_files, (0, 4)))
        self.assertFalse(report["ok"])
        rows = report["result"]["files"]
        self.assertEqual(len(rows), len(files) + 1)
        self.assertEqual([(r["path"], r["error"]["code"]) for r in rows if not r["ok"]],
                         [("deleted", "not_found")])
        self.assertEqual({r["path"]: r["hash"] for r in rows if r["ok"]},
                         {("./-" if p == "-" else p): hashlib.sha256(b).hexdigest() for p, b in files.items()})
        report = json.loads(self.pipeline(source, self.size_files, (0, 4)))
        self.assertIsNone(report["result"])
        self.assertEqual(report["error"]["code"], "not_found")
        source += ["--range", "HEAD..HEAD"]
        self.assertEqual(json.loads(self.pipeline(source, self.size_files))["result"]["paths"], [])
        self.assertIsNone(json.loads(self.pipeline(source, self.hash_files, (0, 3)))["result"])

    @unittest.skipIf(os.name == "nt" or os.geteuid() == 0, "仅非 root 的 Unix 用户可验证目录权限")
    def test_gitrecent_unreadable_metadata(self):
        repo, _ = self.git_repository()
        self.cwd = repo
        locked = repo / "src"
        locked.chmod(0)
        try:
            source = ["gitrecent", "--files-only", "--existing", "-0"]
            data, diagnostics = self.chain([source, self.size_files], (5, 0))
            self.assertIn(b"permission denied", diagnostics[0])
            self.assertEqual(json.loads(data)["result"]["paths"], [])
        finally:
            locked.chmod(0o700)

    @unittest.skipIf(os.name == "nt" or os.geteuid() == 0, "仅非 root 的 Unix 用户可验证目录权限")
    def test_partial_scan_does_not_hide_upstream_failure(self):
        locked = self.cwd / "locked"
        locked.mkdir()
        (locked / "missing").touch()
        (self.cwd / "visible").touch()
        locked.chmod(0)
        try:
            for source in self.sources:
                with self.subTest(tool=source[0]):
                    data, diagnostics = self.chain([source, self.normalize(), self.hash_files], (1, 0, 0))
                    self.assertTrue(diagnostics[0])
                    self.check_hashes(data, {"visible": b""})
        finally:
            locked.chmod(0o700)

    def test_shell_paths(self):
        for shell in ("bash", "pwsh"):
            with self.subTest(shell=shell):
                self.shell_paths(shell, ("linex", "encx", "headx", "sizex"))

    def shell_paths(self, shell, consumers):
        """真实原生管道，不经过 shell 的字符串变量、逐行解析或对象格式化。"""
        outer = self.cwd
        with tempfile.TemporaryDirectory(prefix="shell-", dir=outer) as scratch:
            self.cwd = Path(scratch)
            try:
                repo, files = self.git_repository(net=True)
                self.cwd = repo
                self.check_script(shell, consumers, files)
            finally:
                self.cwd = outer

    def check_script(self, shell, consumers, files):
        parent = self.cwd.parent
        pwsh = shell == "pwsh"
        lines = (["#requires -Version 7.4", "$ErrorActionPreference = 'Stop'",
                  "$PSNativeCommandUseErrorActionPreference = $false", "$PSVersionTable.PSVersion.ToString()"]
                 if pwsh else ["set -uo pipefail", 'echo "$BASH_VERSION"'])
        # 仅把固定的测试命令和可执行文件路径送进脚本。路径清单内容不参与命令拼接。
        def command(argv):
            words = [Path(argv[0]).as_posix(), *argv[1:]]
            if pwsh:
                return "& " + " ".join("'" + word.replace("'", "''") + "'" for word in words)
            return shlex.join(words)

        net = command([program("gitrecent"), "--files-only", "--net", "--range", "HEAD~2..HEAD",
                       "--existing", "-0"])
        recent = command([program("recentx"), "--zero", "src"])
        emit = parent / "emit.py"
        emit.write_text("import sys, pathlib\n"
                        "sys.stdout.buffer.write(pathlib.Path(sys.argv[1]).read_bytes())\n"
                        "sys.stdout.buffer.flush()\n"
                        "sys.exit(int(sys.argv[2]))\n", encoding="utf-8")
        producer = command([sys.executable, "-I", "-S", "../emit.py"])
        literal = {"-": files["-"], " 中文 空白": files[" 中文 空白"]}
        if os.name != "nt":
            literal[" 前\r\n后 "] = files[" 前\r\n后 "]
        raw = b"".join(name.encode()+b"\0" for name in literal)
        for label, body in (("literal", raw), ("empty", b""), ("cut", raw[:-1]), ("blank", raw+b"\0")):
            (parent / label).write_bytes(body)

        def capture(source, dest, expected):
            lines.append(f"{source} > ../{dest}")
            if pwsh:
                lines.append(f"if ($LASTEXITCODE -ne {expected}) {{ throw '{dest} 退出码异常' }}")
            else:
                lines.append(f"[[ $? == {expected} ]] || exit 51")

        # 原生直连在 PowerShell 中只有末端 LASTEXITCODE，另验同一上游的原始字节与状态。
        capture(net, "net.bin", 0)
        capture(recent, "recent.bin", 0)
        # 模拟完整前缀已经写出后才失败。两种 shell 均先保存到私有文件，失败则禁止启动消费者。
        for label, source, code in (("failed", producer+" ../literal 23", 23),
                                    ("usage", command([program("gitrecent"), "--files-only", "--net", "-0"]), 2)):
            lines.append(f"{source} > ../{label}.bin")
            consumer = command([program("linex"), "--files0-from", f"../{label}.bin", "--json"])
            if pwsh:
                lines.extend(["$upstream = $LASTEXITCODE",
                              f"if ($upstream -eq 0) {{ {consumer} > ../unexpected }}",
                              f"if ($upstream -ne {code}) {{ throw '上游错误被隐藏' }}"])
            else:
                lines.extend(["upstream=$?",
                              f"if (( upstream == 0 )); then {consumer} > ../unexpected; fi",
                              f"(( upstream == {code} )) || exit 52"])

        inputs = [("net", net), ("recent", recent), ("partial", producer+" ../literal 23")] + [
            (label, f"{producer} ../{label} 0") for label in ("literal", "empty", "cut", "blank")]
        checks = []
        for tool in consumers:
            args = self.size_files[1:] if tool == "sizex" else ["--files0-from", "-", "--json"]
            target = command([program(tool), *args])
            for label, source in inputs:
                code = 3 if label == "blank" or (label == "cut" and tool != "sizex") else 0
                out = f"{label}-{tool}.json"
                lines.append(f"{source} | {target} > ../{out}")
                if pwsh:
                    lines.append(f"if ($LASTEXITCODE -ne {code}) {{ throw '{out} 退出码异常' }}")
                else:
                    upstream = 23 if label == "partial" else 0
                    lines.extend(['status=("${PIPESTATUS[@]}")',
                                  f'[[ "${{status[*]}}" == "{upstream} {code}" ]] || {{ echo "{out}: ${{status[*]}}" >&2; exit 53; }}'])
                checks.append((label, tool, code, parent / out))

        script = parent / ("test.ps1" if pwsh else "test.bash")
        script.write_bytes(("\n".join(lines)+"\n").encode())
        argv = ([PWSH, "-NoProfile", "-NonInteractive", "-File", script] if pwsh else
                [BASH, "--noprofile", "--norc", "../test.bash"])
        env = {k: v for k, v in self.env.items() if k.upper() not in ("BASH_ENV", "ENV", "SHELLOPTS", "BASHOPTS")}
        env.update(POWERSHELL_TELEMETRY_OPTOUT="1", MSYS2_ARG_CONV_EXCL="*")

        def snapshot():
            return {p.relative_to(self.cwd): p.read_bytes() for p in self.cwd.rglob("*")
                    if p.is_file() and ".git" not in p.relative_to(self.cwd).parts}

        before = snapshot()
        result = subprocess.run(argv, cwd=self.cwd, env=env, capture_output=True, stdin=subprocess.DEVNULL, timeout=55)
        self.assertEqual(result.returncode, 0, (argv, result.stdout, result.stderr))
        print(shell, result.stdout.decode().strip(), len(checks), "条管道", flush=True)
        self.assertEqual(before, snapshot())
        self.assertFalse((parent / "unexpected").exists())
        self.assertEqual((parent / "failed.bin").read_bytes(), raw)
        self.assertEqual((parent / "usage.bin").read_bytes(), b"")
        git_files = {"./-" if p == "-" else p: b for p, b in files.items()}
        recent_files = {str(Path(p)): b for p, b in files.items() if p.startswith("src/")}
        expected = dict(net=git_files, recent=recent_files, literal=literal, empty={}, cut=literal, partial=literal)
        for name in ("net", "recent"):
            self.assertCountEqual((parent / (name+".bin")).read_bytes().split(b"\0"),
                                  [p.encode() for p in expected[name]]+[b""])
        for label, tool, code, output in checks:
            with self.subTest(shell=shell, source=label, sink=tool):
                doc = json.loads(output.read_bytes())
                self.assertEqual(doc["tool"], tool)
                self.assertEqual(doc["ok"], code == 0)
                if code:
                    self.assertIsNone(doc["result"])
                    self.assertEqual(doc["error"]["code"], "invalid_input" if tool == "sizex" else "invalid_path")
                    continue
                data = doc["result"]
                want = expected[label]
                if tool == "linex":
                    self.assertEqual(data["files"], len(want))
                    self.assertEqual(data["lines"], len(want))
                    self.assertCountEqual([r["path"] for r in data["items"]], list(want))
                else:
                    rows = data["paths" if tool == "sizex" else "files"]
                    field = "bytes" if tool == "sizex" else "size"
                    self.assertCountEqual([(r["path"], r[field]) for r in rows],
                                          [(p, len(b)) for p, b in want.items()])


def bash_default():
    if os.name == "nt":
        # Windows 自带的 bash.exe 可能是 WSL 启动器。Git Bash 才能直接运行当前目录的 Windows 程序。
        core = subprocess.check_output(["git", "--exec-path"], timeout=10).decode().strip()
        return str(Path(core).parents[2]/"bin"/"bash.exe")
    return "bash"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, required=True, help="含九个可信可执行文件的目录")
    parser.add_argument("--bash", help="Bash 程序，Windows 默认使用 Git Bash")
    parser.add_argument("--pwsh", default="pwsh", help="PowerShell 7.4 及以上程序")
    args = parser.parse_args()
    BIN = args.bin.resolve(strict=True)
    BASH, PWSH = args.bash or bash_default(), args.pwsh
    for tool in ("recentx", "emptyx", "sizex", "pathx", "hashx", "gitrecent", "linex", "encx", "headx"):
        print(tool, hashlib.sha256(program(tool).read_bytes()).hexdigest(), flush=True)
    unittest.main(argv=[__file__], verbosity=2)
