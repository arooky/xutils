"""批量备份冲突须在首次写入前发现，成功备份不能放宽访问权限。"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


exe = Path(sys.argv[1]).resolve()
source = b"first\n"
old = b"other\n"


def run(*args, code=0, **options):
    result = subprocess.run([exe, command, "--to", target, *args], cwd=root, input=b"",
                            capture_output=True, timeout=10, **options)
    if result.returncode != code:
        raise AssertionError((args, code, result.returncode, result.stdout, result.stderr))
    return result


def snapshot():
    # 包含未改写的兄弟、目录、链接和本不该出现的临时文件。
    result = {}
    for item in root.rglob("*"):
        info = item.lstat()
        content = os.readlink(item) if item.is_symlink() else (item.read_bytes() if item.is_file() else None)
        result[item.relative_to(root)] = info.st_ino, info.st_mtime_ns, info.st_mode, content
    return result


def conflict(*paths, human=False):
    before = snapshot()
    p = run("--backup", *paths, *([] if human else ["--json"]), code=3)
    if snapshot() != before:
        raise AssertionError(("冲突时发生写入", command, paths))
    if human:
        if p.stdout or "冲突" not in p.stderr.decode("utf-8"):
            raise AssertionError((p.stdout, p.stderr))
    else:
        body = json.loads(p.stdout)
        if (body["ok"] or body["result"] is not None or body["command"] != command
                or body["error"]["code"] != "backup_conflict"):
            raise AssertionError(body)


for command, target, converted in (("convert", "utf-8-bom", b"\xef\xbb\xbf" + source),
                                   ("newline", "crlf", b"first\r\n")):
    with tempfile.TemporaryDirectory(prefix="encx-batch-") as folder:
        root = Path(folder)
        sub = root / "资料"
        sub.mkdir()
        a = sub / "a"
        backup = sub / "a.bak"
        a.write_bytes(source)
        (root / "earlier").write_bytes(old)
        conflict("earlier", "资料/a", "资料/a.bak")  # 不存在的显式输入也不能被前一项创建。
        backup.write_bytes(old)
        conflict("earlier", "资料/a", "资料/a.bak")
        conflict("资料/a.bak", "资料/a", "--dry-run")
        conflict("资料/a.bak", "资料/a", human=True)
        conflict("资料/a", "./资料/a")
        conflict("earlier", "资料/a", "./资料/a", "--dry-run")
        conflict("earlier", "资料/a", "./资料/a")
        conflict("资料/a", str(backup.resolve()))
        conflict(".")
        conflict("资料", "资料/a", "--exclude", "*.bak")
        conflict("资料", "--dry-run", human=True)
        os.link(backup, root / "other")
        conflict("资料/a", "other")
        os.link(a, root / "same")
        conflict("资料/a", "same")
        if os.name == "nt":
            conflict("资料/A", "资料/a.BAK")
        else:
            (root / "link").symlink_to(backup)
            conflict("资料/a", "link")
            (root / "dir").symlink_to(sub, target_is_directory=True)
            conflict("dir/a", "资料/a.bak")
            child = sub / "child"
            child.mkdir()
            (root / "nested").symlink_to(child, target_is_directory=True)
            conflict("nested/../a", "资料/a.bak")
        # 排除已有备份后只改写源文件。替换任一目录项都不能连带改写其它硬链接。
        before = snapshot()
        preview = run("--backup", "资料", "--exclude", "*.bak", "--dry-run", "--json")
        assert json.loads(preview.stdout)["result"]["files"][0]["changed"] and snapshot() == before
        p = run("--backup", "资料", "--exclude", "*.bak", "--json")
        if not json.loads(p.stdout)["ok"] or a.read_bytes() != converted or backup.read_bytes() != source:
            raise AssertionError(p.stdout)
        if (root / "other").read_bytes() != old or (root / "same").read_bytes() != source:
            raise AssertionError("改写了原有硬链接")
        assert set(snapshot()) == set(before), "留下了临时文件或额外备份"
        run("资料/a", "资料/a.bak")
        if backup.read_bytes() != converted or (sub / "a.bak.bak").exists():
            raise AssertionError("未启用备份时不得拒绝两个普通输入")

    if os.name != "nt":
        with tempfile.TemporaryDirectory(prefix="encx-mode-") as folder:
            root = Path(folder)
            a = root / "a"
            backup = root / "a.bak"
            for original, previous, mask, expected in (
                    (0o600, None, 0o022, 0o600), (0o600, 0o644, 0o022, 0o600),
                    (0o644, 0o600, 0o022, 0o600), (0o640, 0o604, 0o000, 0o600),
                    (0o755, None, 0o077, 0o600), (0o640, None, 0o022, 0o640)):
                a.write_bytes(source)
                a.chmod(original)
                backup.unlink(missing_ok=True)
                if previous is not None:
                    backup.write_bytes(old)
                    backup.chmod(previous)
                run("--backup", "a", umask=mask)
                if backup.read_bytes() != source or backup.stat().st_mode & 0o777 != expected:
                    raise AssertionError((original, previous, mask, expected, oct(backup.stat().st_mode)))
                if a.read_bytes() != converted or a.stat().st_mode & 0o777 != original:
                    raise AssertionError("原件内容或权限错误")
