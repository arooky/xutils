"""在临时目录用指定的本地程序验证文件清单管道。每一端分别核对退出码。"""

import argparse
from contextlib import ExitStack
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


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

    def test_byte_order_marks_and_final_record(self):
        # UTF-8 BOM 是路径字符。UTF-16 的两种字节序都应判为非法 UTF-8，不能切换编码。
        (self.cwd / "\ufeffname").write_bytes(b"with-bom")
        (self.cwd / "name").write_bytes(b"plain")
        expected = {"\ufeffname": b"with-bom", "name": b"plain"}
        valid = "\ufeffname\0name".encode()
        for suffix in (b"", b"\0"):
            with self.subTest(terminated=bool(suffix)):
                payload = valid + suffix
                data, _ = self.chain([self.normalize()], (0,), payload=payload)
                self.assertEqual(data, valid + b"\0")
                hashed, _ = self.chain([self.normalize(), self.hash_files], (0, 0), payload=payload)
                self.check_hashes(hashed, expected)
                direct, _ = self.chain([self.hash_files], (0 if suffix else 3,), payload=payload)
                if suffix:
                    self.check_hashes(direct, expected)
                else:
                    self.assertEqual(json.loads(direct)["error"]["code"], "invalid_input")
                    self.assertIsNone(json.loads(direct)["result"])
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

    def git_repository(self):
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
        git("add", "--", ".")
        git("commit", "-qm", "初始化")
        git("rm", "--", "deleted")
        files["README"] = b"after"
        (repo / "README").write_bytes(files["README"])
        git("add", "--", "README")
        git("commit", "-qm", "修改和删除")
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


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, required=True, help="含六个可信可执行文件的目录")
    BIN = parser.parse_args().bin.resolve(strict=True)
    for tool in ("recentx", "emptyx", "sizex", "pathx", "hashx", "gitrecent"):
        print(tool, hashlib.sha256(program(tool).read_bytes()).hexdigest(), flush=True)
    unittest.main(argv=[__file__], verbosity=2)
